using Shouldly;
using Terminal.Hosting;
using Xunit;

namespace Terminal.UnitTests;

public sealed class DeadLetterReportTests
{
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero));

    [Fact]
    public void A_flood_logs_its_first_message_then_one_summary_per_window()
    {
        var report = new DeadLetterReport(clock);

        report.ShouldLog("unknown instrument a").ShouldBeTrue();
        for (var i = 0; i < 4000; i++)
        {
            report.ShouldLog("unknown instrument b").ShouldBeFalse();
            report.TakeSummary(closing: false).ShouldBeNull();
        }

        clock.Advance(DeadLetterReport.Window);
        report.ShouldLog("unknown instrument c").ShouldBeFalse();
        report.TakeSummary(closing: false).ShouldBe((4001L, "unknown instrument c"));
        report.TakeSummary(closing: false).ShouldBeNull();
    }

    [Fact]
    public void A_quiet_window_logs_the_next_dead_letter_as_it_happens()
    {
        var report = new DeadLetterReport(clock);
        report.ShouldLog("first").ShouldBeTrue();

        clock.Advance(DeadLetterReport.Window);

        report.ShouldLog("second").ShouldBeTrue();
        report.TakeSummary(closing: false).ShouldBeNull();
    }

    [Fact]
    public void Closing_reports_what_is_left_without_waiting_for_the_window()
    {
        var report = new DeadLetterReport(clock);
        report.ShouldLog("first").ShouldBeTrue();
        report.ShouldLog("second").ShouldBeFalse();

        report.TakeSummary(closing: true).ShouldBe((1L, "second"));
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }
}
