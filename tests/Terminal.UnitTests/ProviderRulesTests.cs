using System.Text.Json;
using Confluent.Kafka;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Providers.Alpaca;
using Terminal.MarketWorker.Providers.Apinoktam;
using Terminal.Modules.MarketRead.Providers;
using Xunit;

namespace Terminal.UnitTests;

public sealed class ProviderRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 2, 14, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_backfill_command_carries_its_page_cap_and_one_sent_before_caps_existed_still_reads()
    {
        var command = new OpsCommand
        {
            CommandId = Guid.NewGuid(),
            Kind = OpsCommandKind.AlpacaBackfill,
            Scope = "live",
            RequestedAt = T0,
            Backfill = new BackfillRequest(["AAPL"], BarIntervals.OneDay, T0.AddYears(-2), T0, MaxPages: 1),
        };

        var json = JsonSerializer.Serialize(command, OpsJsonContext.Default.OpsCommand);
        JsonSerializer.Deserialize(json, OpsJsonContext.Default.OpsCommand)!.Backfill!.MaxPages.ShouldBe(1);

        var older = json.Replace(",\"maxPages\":1", "", StringComparison.Ordinal);
        older.ShouldNotContain("maxPages");
        JsonSerializer.Deserialize(older, OpsJsonContext.Default.OpsCommand)!.Backfill!.MaxPages.ShouldBeNull();
    }

    [Fact]
    public void A_user_backfill_is_refused_when_its_estimate_would_pass_the_users_share_or_everyones()
    {
        var limits = new UserBackfillOptions { PerUserPerDay = 20, AllUsersPerDay = 100 };

        UserBackfillQuota.Refusal(limits, new QuotaUse(18, 50), 2).ShouldBeNull();
        UserBackfillQuota.Refusal(limits, new QuotaUse(19, 50), 2).ShouldBe("user_quota", "19 spent plus 2 is past 20, though 19 is below it");
        UserBackfillQuota.Refusal(limits, new QuotaUse(0, 99), 2).ShouldBe("shared_quota");
        UserBackfillQuota.Refusal(limits, new QuotaUse(0, 98), 2).ShouldBeNull();
    }

    [Fact]
    public void A_users_reservation_is_given_back_only_when_the_command_provably_never_reached_kafka()
    {
        static ProduceException<string, byte[]> Failed(PersistenceStatus status) =>
            new(new Error(ErrorCode.Local_MsgTimedOut), new DeliveryResult<string, byte[]> { Status = status });

        OpsCommandPublisher.NeverSent(Failed(PersistenceStatus.NotPersisted)).ShouldBeTrue();
        OpsCommandPublisher.NeverSent(Failed(PersistenceStatus.PossiblyPersisted)).ShouldBeFalse();
        OpsCommandPublisher.NeverSent(new OperationCanceledException()).ShouldBeFalse();
        OpsCommandPublisher.NeverSent(new KafkaException(ErrorCode.Local_Transport)).ShouldBeFalse();
    }

    [Fact]
    public void Uncovered_hull_skips_covered_edges_and_is_null_when_all_is_covered()
    {
        var to = T0.AddHours(10);
        BackfillRanges.UncoveredHull([], T0, to).ShouldBe((T0, to));
        BackfillRanges.UncoveredHull([(T0, T0.AddHours(2)), (T0.AddHours(2), T0.AddHours(4))], T0, to).ShouldBe((T0.AddHours(4), to));
        BackfillRanges.UncoveredHull([(T0.AddHours(8), to.AddDays(1))], T0, to).ShouldBe((T0, T0.AddHours(8)));
        BackfillRanges.UncoveredHull([(T0.AddHours(3), T0.AddHours(4))], T0, to).ShouldBe((T0, to));
        BackfillRanges.UncoveredHull([(T0.AddDays(-1), T0.AddHours(5)), (T0.AddHours(5), to)], T0, to).ShouldBeNull();
    }

    [Fact]
    public void Uncovered_lists_every_open_gap_and_skips_a_covered_stretch_in_the_middle()
    {
        var to = T0.AddHours(10);
        BackfillRanges.Uncovered([(T0.AddHours(3), T0.AddHours(4)), (T0.AddHours(3), T0.AddHours(5))], T0, to)
            .ShouldBe([(T0, T0.AddHours(3)), (T0.AddHours(5), to)]);
        BackfillRanges.Uncovered([(T0.AddDays(-1), to.AddDays(1))], T0, to).ShouldBeEmpty();
    }

    [Fact]
    public void A_backfill_asks_each_symbol_only_for_its_own_gaps_when_that_saves_pages()
    {
        // Thirty symbols over five days are far above one page; ten of them miss only the last day.
        var to = T0.AddDays(5);
        var lastDay = (to.AddDays(-1), to);
        var missing = Enumerable.Range(0, 20).Select(i => ($"F{i:00}", (IReadOnlyList<(DateTimeOffset, DateTimeOffset)>)[(T0, to)]));
        var recent = Enumerable.Range(0, 10).Select(i => ($"R{i:00}", (IReadOnlyList<(DateTimeOffset, DateTimeOffset)>)[lastDay]));

        var plan = BackfillRanges.Plan(BarIntervals.OneMinute, missing.Concat(recent));

        plan.Count.ShouldBe(2);
        plan[0].ShouldSatisfyAllConditions(
            part => (part.From, part.To).ShouldBe((T0, to)),
            part => part.Symbols.ShouldAllBe(symbol => symbol.StartsWith('F')));
        plan[1].ShouldSatisfyAllConditions(
            part => (part.From, part.To).ShouldBe(lastDay),
            part => part.Symbols.ShouldAllBe(symbol => symbol.StartsWith('R')));
    }

    [Fact]
    public void A_small_backfill_stays_one_request_when_two_would_cost_more_pages()
    {
        var to = T0.AddDays(5);
        IReadOnlyList<(DateTimeOffset, DateTimeOffset)> all = [(T0, to)];
        IReadOnlyList<(DateTimeOffset, DateTimeOffset)> edges = [(T0, T0.AddHours(1)), (to.AddHours(-1), to)];

        var plan = BackfillRanges.Plan(BarIntervals.OneMinute, [("MSFT", edges), ("AAPL", all)]);

        plan.ShouldHaveSingleItem().ShouldBe(new BackfillPart(T0, to, ["AAPL", "MSFT"]), new PartComparer());
    }

    private sealed class PartComparer : IEqualityComparer<BackfillPart>
    {
        public bool Equals(BackfillPart? x, BackfillPart? y) =>
            x is not null && y is not null && x.From == y.From && x.To == y.To && x.Symbols.SequenceEqual(y.Symbols);

        public int GetHashCode(BackfillPart obj) => HashCode.Combine(obj.From, obj.To);
    }

    [Fact]
    public void Minute_history_covers_five_weekdays_and_daily_history_two_years()
    {
        var us = MarketCalendar.For(Markets.Us, alwaysOpen: false);
        var monday = new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.Zero);
        var (from, to) = BackfillRanges.Default(BarIntervals.FiveMinutes, monday, us);
        from.ShouldBe(us.SessionOpen(new DateOnly(2026, 11, 24)));
        to.ShouldBe(monday);
        BackfillRanges.Default(BarIntervals.OneDay, monday, us).From.ShouldBe(monday.AddYears(-2));
        BackfillRanges.SourceInterval(BarIntervals.OneHour).ShouldBe(BarIntervals.OneMinute);
        BackfillRanges.EstimateRequests(BarIntervals.OneMinute, from, to).ShouldBe(1);
    }

    [Fact]
    public void Reconnect_waits_at_least_30_s_after_406_and_never_more_than_five_minutes()
    {
        ReconnectBackoff.Next(1, ReconnectBackoff.AfterConnectionLimit, 0).ShouldBe(TimeSpan.FromSeconds(30));
        ReconnectBackoff.Next(1, ReconnectBackoff.AfterConnectionLimit, 1).ShouldBe(TimeSpan.FromSeconds(36));
        ReconnectBackoff.Next(2, ReconnectBackoff.AfterConnectionLimit, 0).ShouldBe(TimeSpan.FromSeconds(60));
        ReconnectBackoff.Next(1, ReconnectBackoff.Initial, 0.5).ShouldBe(TimeSpan.FromSeconds(1.1));
        ReconnectBackoff.Next(40, ReconnectBackoff.AfterConnectionLimit, 1).ShouldBe(ReconnectBackoff.Max);
    }

    [Fact]
    public void Subscriptions_keep_the_limit_and_report_the_rest_as_limited()
    {
        var demanded = Enumerable.Range(1, 31).Select(i => $"S{i:00}").ToList();
        var first = StreamSubscriptions.Plan(new HashSet<string>(), demanded, 30);
        first.Add.Count.ShouldBe(30);
        first.Limited.ShouldBe(["S31"]);

        var current = first.Add.ToHashSet();
        var next = StreamSubscriptions.Plan(current, demanded.Where(s => s != "S05"), 30);
        next.Remove.ShouldBe(["S05"]);
        next.Add.ShouldBe(["S31"]);
        StreamSubscriptions.Plan(current, demanded.Take(30), 30).Add.ShouldBeEmpty();
    }

    [Fact]
    public void The_recorded_apinoktam_sample_parses_without_a_data_time()
    {
        var body = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "apinoktam-bist.json"));
        var (snapshot, error) = ApinoktamPayload.Parse(body);
        error.ShouldBeNull();
        snapshot!.Quotes.Count.ShouldBe(2);
        snapshot.Rejected.ShouldBeEmpty();
        var thy = snapshot.Quotes.Single(q => q.Symbol == "THYAO");
        thy.Last.ShouldBe(314m);
        thy.ChangePct.ShouldBe(1.37m);
        thy.ExchangeTime.ShouldBeNull();
        thy.Bid.ShouldBeNull();
    }

    [Fact]
    public void An_apinoktam_payload_that_breaks_the_schema_is_rejected_with_a_reason()
    {
        ApinoktamPayload.Parse("not json"u8.ToArray()).Error.ShouldStartWith("invalid JSON");
        ApinoktamPayload.Parse("""{"items":[]}"""u8.ToArray()).Error.ShouldBe("expected an object with a data array");
        var (snapshot, _) = ApinoktamPayload.Parse("""{"data":[{"sembol":"THYAO","fiyat":-1},{"fiyat":5},{"symbol":"GARAN","last":1}]}"""u8.ToArray());
        snapshot!.Quotes.ShouldBeEmpty();
        snapshot.Rejected.Select(r => r.Error).ShouldBe(["fiyat missing or not positive", "sembol missing or invalid", "sembol missing or invalid"]);
    }

    [Fact]
    public void Stream_frames_parse_trades_quotes_bars_and_errors_with_nanosecond_times()
    {
        var frame = """
            [{"T":"t","S":"AAPL","i":96921,"x":"V","p":126.55,"s":1,"t":"2021-02-22T15:51:44.208123456Z","z":"C"},
             {"T":"q","S":"AAPL","bx":"U","bp":126.5,"bs":2,"ax":"Q","ap":126.6,"as":4,"t":"2021-02-22T15:51:45.335689322Z"},
             {"T":"b","S":"AAPL","o":1.5,"h":2,"l":1,"c":1.75,"v":300,"t":"2021-02-22T15:51:00Z","n":12,"vw":1.6},
             {"T":"error","code":406,"msg":"connection limit exceeded"}]
            """u8.ToArray();
        var messages = AlpacaStreamProtocol.Parse(frame);
        var trade = messages[0].ShouldBeOfType<StreamTrade>();
        trade.TradeId.ShouldBe("96921");
        trade.Time.ShouldBe(new DateTimeOffset(2021, 2, 22, 15, 51, 44, TimeSpan.Zero).AddTicks(2_081_234));
        messages[1].ShouldBeOfType<StreamQuote>().AskSize.ShouldBe(4);
        messages[2].ShouldBeOfType<StreamBar>().Volume.ShouldBe(300);
        messages[3].ShouldBeOfType<StreamControl>().Code.ShouldBe(AlpacaStreamProtocol.ConnectionLimitExceeded);
    }
}
