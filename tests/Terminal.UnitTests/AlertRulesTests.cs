using Shouldly;
using Terminal.Modules.Alerts.Data;
using Terminal.Modules.Alerts.Engine;
using Xunit;

namespace Terminal.UnitTests;

public sealed class AlertRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    private static readonly decimal[] Thresholds = [90m, 100m, 110m, 120m];

    private static AlertState Alert(
        string condition = AlertConditions.CrossesAbove,
        decimal threshold = 100m,
        string state = AlertStates.Armed,
        string rearm = RearmModes.Once,
        string? lastSide = PriceSides.Below,
        DateTimeOffset? lastTriggeredAt = null,
        int cooldown = 60) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "synthetic", condition, threshold, state, cooldown, rearm, lastSide, lastTriggeredAt);

    private static AlertState Apply(AlertState alert, CrossingOutcome outcome, DateTimeOffset at) =>
        alert with { LastSide = outcome.Side, State = outcome.State, LastTriggeredAt = outcome.Triggered ? at : alert.LastTriggeredAt };

    [Fact]
    public void The_first_price_only_records_the_side()
    {
        var outcome = CrossingRules.Evaluate(Alert(lastSide: null), 120m, T0);
        outcome.ShouldBe(new CrossingOutcome(false, PriceSides.Above, AlertStates.Armed));
    }

    [Theory]
    [InlineData(AlertConditions.CrossesAbove, 99.99, 100, true)]
    [InlineData(AlertConditions.CrossesAbove, 99.99, 99.98, false)]
    [InlineData(AlertConditions.CrossesBelow, 100.5, 99.5, true)]
    [InlineData(AlertConditions.CrossesBelow, 99.5, 100.5, false)]
    public void Only_a_crossing_in_the_condition_direction_triggers(string condition, double before, double after, bool triggers)
    {
        var alert = Alert(condition: condition, lastSide: CrossingRules.SideOf((decimal)before, 100m));
        CrossingRules.Evaluate(alert, (decimal)after, T0).Triggered.ShouldBe(triggers);
    }

    [Fact]
    public void A_once_alert_does_not_trigger_on_the_second_crossing()
    {
        var alert = Alert();
        var first = CrossingRules.Evaluate(alert, 101m, T0);
        first.Triggered.ShouldBeTrue();
        alert = Apply(alert, first, T0);
        alert = Apply(alert, CrossingRules.Evaluate(alert, 99m, T0.AddHours(1)), T0.AddHours(1));
        CrossingRules.Evaluate(alert, 101m, T0.AddHours(2)).Triggered.ShouldBeFalse();
        alert.State.ShouldBe(AlertStates.Triggered);
    }

    [Fact]
    public void An_auto_alert_waits_for_the_cooldown_and_a_crossing_back()
    {
        var alert = Alert(rearm: RearmModes.Auto, cooldown: 60);
        alert = Apply(alert, CrossingRules.Evaluate(alert, 101m, T0), T0);

        // Back below and up again inside the cooldown: no trigger.
        alert = Apply(alert, CrossingRules.Evaluate(alert, 99m, T0.AddSeconds(10)), T0.AddSeconds(10));
        var early = CrossingRules.Evaluate(alert, 101m, T0.AddSeconds(20));
        early.Triggered.ShouldBeFalse();
        alert = Apply(alert, early, T0.AddSeconds(20));

        // Cooldown over, but the price has not been back on the other side since: still no trigger.
        CrossingRules.Evaluate(alert, 102m, T0.AddSeconds(90)).Changes(alert).ShouldBeFalse();

        var back = CrossingRules.Evaluate(alert, 99m, T0.AddSeconds(90));
        back.State.ShouldBe(AlertStates.Armed);
        alert = Apply(alert, back, T0.AddSeconds(90));
        CrossingRules.Evaluate(alert, 101m, T0.AddSeconds(95)).Triggered.ShouldBeTrue();
    }

    [Fact]
    public void A_disabled_alert_never_changes()
    {
        var alert = Alert(state: AlertStates.Disabled);
        CrossingRules.Evaluate(alert, 150m, T0).Changes(alert).ShouldBeFalse();
    }

    [Fact]
    public void The_book_returns_only_thresholds_between_the_previous_and_the_new_price()
    {
        var book = new AlertBook();
        var instrument = Guid.NewGuid();
        var alerts = Thresholds
            .Select(t => Alert(threshold: t) with { InstrumentId = instrument, LastSide = PriceSides.Below })
            .ToList();
        book.Reset(alerts);
        var candidates = new List<AlertState>();

        book.Candidates(instrument, 95m, candidates);
        candidates.Count.ShouldBe(4, "the first price after a load checks every alert");
        book.RecordPrice(instrument, 95m);

        book.Candidates(instrument, 110m, candidates);
        candidates.Select(a => a.Threshold).ShouldBe([100m, 110m]);
        book.RecordPrice(instrument, 110m);

        book.Candidates(instrument, 110m, candidates);
        candidates.ShouldBeEmpty();
    }

    [Fact]
    public void The_book_always_returns_alerts_that_have_not_seen_a_price_and_drops_disabled_ones()
    {
        var book = new AlertBook();
        var instrument = Guid.NewGuid();
        var seen = Alert(threshold: 500m) with { InstrumentId = instrument };
        book.Reset([seen]);
        book.RecordPrice(instrument, 10m);
        var fresh = Alert(threshold: 400m, lastSide: null) with { InstrumentId = instrument };
        book.Upsert(fresh);
        var candidates = new List<AlertState>();

        book.Candidates(instrument, 11m, candidates);
        candidates.ShouldBe([fresh]);

        book.Upsert(fresh with { State = AlertStates.Disabled });
        book.Candidates(instrument, 12m, candidates);
        candidates.ShouldBeEmpty();
        book.Count.ShouldBe(1);
    }

    [Fact]
    public void A_new_alert_with_a_side_is_checked_by_the_next_price_even_outside_the_moved_range()
    {
        // Created at 99 (below 100); the engine had already seen 101 before it loaded the alert, then 102 arrives.
        var book = new AlertBook();
        var instrument = Guid.NewGuid();
        book.Reset([]);
        book.Upsert(Alert(threshold: 500m) with { InstrumentId = instrument });
        book.RecordPrice(instrument, 101m);
        var created = Alert(threshold: 100m, lastSide: PriceSides.Below) with { InstrumentId = instrument };
        book.Upsert(created);
        var candidates = new List<AlertState>();

        book.Candidates(instrument, 102m, candidates);
        candidates.ShouldBe([created]);
        CrossingRules.Evaluate(created, 102m, T0).Triggered.ShouldBeTrue();
        book.RecordPrice(instrument, 102m);

        book.Candidates(instrument, 103m, candidates);
        candidates.ShouldBeEmpty("once checked, the alert waits in the sorted list for a price that crosses it");
    }
}
