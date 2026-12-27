using FluentAssertions;
using Control.Core.Constants;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class DowntimeReasonTimelineTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
    private static DateTime M(int min) => T0.AddMinutes(min);
    private static EffectiveSegment Down(int from, int to) => new(EffectiveStatus.Downtime, M(from), M(to));

    [Fact]
    public void Split_OnlyDowntimeSegmentsGetReason()
    {
        // Простой в журнале начат ещё в наладке: у наладки причины нет.
        var segments = new[]
        {
            new EffectiveSegment(EffectiveStatus.Setup, M(0), M(10)),
            Down(10, 30),
            new EffectiveSegment(EffectiveStatus.Production, M(30), M(60)),
        };

        var result = DowntimeReasonTimeline.Split(segments, [new DowntimeInterval(M(5), M(30), "Нет сырья")]);

        result.Should().Equal(
            new ReasonedSegment(EffectiveStatus.Setup, M(0), M(10), null),
            new ReasonedSegment(EffectiveStatus.Downtime, M(10), M(30), "Нет сырья"),
            new ReasonedSegment(EffectiveStatus.Production, M(30), M(60), null));
    }

    [Fact]
    public void Split_AdjacentDowntimes_SplitByReason_SameReasonMerged()
    {
        var result = DowntimeReasonTimeline.Split([Down(0, 60)],
        [
            new DowntimeInterval(M(0), M(20), "Нет сырья"),
            new DowntimeInterval(M(20), M(30), "Нет сырья"),
            new DowntimeInterval(M(30), M(60), null),
        ]);

        result.Should().Equal(
            new ReasonedSegment(EffectiveStatus.Downtime, M(0), M(30), "Нет сырья"),
            new ReasonedSegment(EffectiveStatus.Downtime, M(30), M(60), null));
    }

    [Fact]
    public void Split_Overlap_RecordWithReasonWins()
    {
        // Авто-простой 0–60 без причины, наладчик начал ручной 20–40.
        var result = DowntimeReasonTimeline.Split([Down(0, 60)],
        [
            new DowntimeInterval(M(0), M(60), null),
            new DowntimeInterval(M(20), M(40), "Поломка"),
        ]);

        result.Should().Equal(
            new ReasonedSegment(EffectiveStatus.Downtime, M(0), M(20), null),
            new ReasonedSegment(EffectiveStatus.Downtime, M(20), M(40), "Поломка"),
            new ReasonedSegment(EffectiveStatus.Downtime, M(40), M(60), null));
    }

    [Fact]
    public void Split_Overlap_BothWithReason_LatestStartedWins()
    {
        var result = DowntimeReasonTimeline.Split([Down(0, 60)],
        [
            new DowntimeInterval(M(30), M(60), "Поломка"),
            new DowntimeInterval(M(0), M(60), "Нет сырья"),
        ]);

        result.Select(s => s.Reason).Should().Equal("Нет сырья", "Поломка");
    }

    [Fact]
    public void SumByReason_ClipsToPeriod_MatchesWholeSecondsOfRows_LongestFirst()
    {
        var segments = new[]
        {
            new ReasonedSegment(EffectiveStatus.Downtime, M(-30), M(10), null),
            new ReasonedSegment(EffectiveStatus.Production, M(10), M(20), null),
            new ReasonedSegment(EffectiveStatus.Downtime, M(20).AddMilliseconds(600), M(40), "Нет сырья"),
            new ReasonedSegment(EffectiveStatus.Downtime, M(50), M(90), null),
        };

        var result = DowntimeReasonTimeline.SumByReason(segments, M(0), M(60));

        // null: 0–10 и 50–60; «Нет сырья»: 20:00.6–40:00 — 1200 с, округление от начала периода.
        result.Should().Equal((null, 1200), ("Нет сырья", 1200));
    }
}
