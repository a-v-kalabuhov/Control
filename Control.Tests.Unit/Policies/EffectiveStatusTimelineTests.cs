using FluentAssertions;
using Control.Core.Constants;
using Control.Core.Enums;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class EffectiveStatusTimelineTests
{
    private static readonly DateTime T0 = new(2026, 6, 24, 8, 0, 0, DateTimeKind.Utc);
    private static DateTime M(int min) => T0.AddMinutes(min);

    [Fact]
    public void Build_SetupThenProduction_NoGap()
    {
        // Наладка 0–30 (auto), затем работа 30–60 (auto). Простоев нет.
        var raw = new[] { new RawSegment(ImmStatus.Auto, M(0), M(60)) };
        var tasks = new[]
        {
            new TaskInterval(ActiveTaskStatus.Setup,      M(0),  M(30)),
            new TaskInterval(ActiveTaskStatus.InProgress, M(30), M(60)),
        };
        var result = EffectiveStatusTimeline.Build(raw, tasks, System.Array.Empty<Interval>(), M(0), M(60));

        result.Should().HaveCount(2);
        result[0].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Setup, M(0), M(30)));
        result[1].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(30), M(60)));
    }

    [Fact]
    public void Build_NonAutoBeforeDowntime_IsProduction_CoveredByEvent_IsDowntime()
    {
        // Работа всё время InProgress. Сырой: auto 0–20, idle 20–60.
        // Простой зафиксирован Event только 40–60 (порог пройден к 40-й минуте).
        var raw = new[]
        {
            new RawSegment(ImmStatus.Auto, M(0),  M(20)),
            new RawSegment(ImmStatus.Idle, M(20), M(60)),
        };
        var tasks = new[] { new TaskInterval(ActiveTaskStatus.InProgress, M(0), M(60)) };
        var downtimes = new[] { new Interval(M(40), M(60)) };

        var result = EffectiveStatusTimeline.Build(raw, tasks, downtimes, M(0), M(60));

        result.Should().HaveCount(2);
        result[0].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(0), M(40)));
        result[1].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Downtime, M(40), M(60)));
    }

    [Fact]
    public void Build_DowntimeStartedBeforeAlarm_CoversAutoPart()
    {
        // Прерванный цикл (ADR-0042): коннектор держал Auto до таймаута на 35-й минуте,
        // простой записан с начала цикла — с 20-й.
        var raw = new[]
        {
            new RawSegment(ImmStatus.Auto,  M(0),  M(35)),
            new RawSegment(ImmStatus.Alarm, M(35), M(60)),
        };
        var tasks = new[] { new TaskInterval(ActiveTaskStatus.InProgress, M(0), M(60)) };

        var result = EffectiveStatusTimeline.Build(raw, tasks, [new Interval(M(20), M(60))], M(0), M(60));

        result.Should().Equal(
            new EffectiveSegment(EffectiveStatus.Production, M(0), M(20)),
            new EffectiveSegment(EffectiveStatus.Downtime, M(20), M(60)));
    }

    [Fact]
    public void Build_ClampsToWindow_AndMergesAdjacentEqual()
    {
        // Сырой статус выходит за окно; два смежных auto-InProgress сегмента должны слиться.
        var raw = new[]
        {
            new RawSegment(ImmStatus.Auto, M(-30), M(20)),
            new RawSegment(ImmStatus.Auto, M(20),  M(90)),
        };
        var tasks = new[] { new TaskInterval(ActiveTaskStatus.InProgress, M(-30), M(90)) };

        var result = EffectiveStatusTimeline.Build(raw, tasks, System.Array.Empty<Interval>(), M(0), M(60));

        result.Should().ContainSingle();
        result[0].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(0), M(60)));
    }

    [Fact]
    public void Build_NoTaskOffline_GivesOffline()
    {
        var raw = new[] { new RawSegment(ImmStatus.Offline, M(0), M(60)) };
        var result = EffectiveStatusTimeline.Build(
            raw, System.Array.Empty<TaskInterval>(), System.Array.Empty<Interval>(), M(0), M(60));

        result.Should().ContainSingle();
        result[0].EffectiveStatus.Should().Be(EffectiveStatus.Offline);
    }

    [Fact]
    public void Build_OfflineDuringTaskWithoutDowntimeEvent_IsOffline()
    {
        // Сбой сервера (ПЗП, 14→15.10): связь пропала при задании InProgress, API лежал —
        // воркер не завёл Event простоя. Период без данных не должен стать «Работой».
        var raw = new[]
        {
            new RawSegment(ImmStatus.Auto,    M(0),  M(10)),
            new RawSegment(ImmStatus.Offline, M(10), M(50)),
            new RawSegment(ImmStatus.Auto,    M(50), M(60)),
        };
        var tasks = new[] { new TaskInterval(ActiveTaskStatus.InProgress, M(0), M(60)) };

        var result = EffectiveStatusTimeline.Build(raw, tasks, System.Array.Empty<Interval>(), M(0), M(60));

        result.Should().HaveCount(3);
        result[0].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(0),  M(10)));
        result[1].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Offline,    M(10), M(50)));
        result[2].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(50), M(60)));
    }

    [Fact]
    public void Build_GapAsNoData_GapIsNoData_EvenWithOpenTask()
    {
        // Сырой: auto 0–20, дыра 20–40, auto 40–60. Задание InProgress всё время.
        var raw = new[]
        {
            new RawSegment(ImmStatus.Auto, M(0),  M(20)),
            new RawSegment(ImmStatus.Auto, M(40), M(60)),
        };
        var tasks = new[] { new TaskInterval(ActiveTaskStatus.InProgress, M(0), M(60)) };

        var result = EffectiveStatusTimeline.Build(
            raw, tasks, System.Array.Empty<Interval>(), M(0), M(60), gapAsNoData: true);

        result.Should().HaveCount(3);
        result[0].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(0),  M(20)));
        result[1].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.NoData,     M(20), M(40)));
        result[2].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(40), M(60)));
    }

    [Fact]
    public void Build_GapWithoutFlag_KeepsLegacyOfflineBehaviour()
    {
        // Без флага дыра в истории по-прежнему трактуется как Offline (дашборд не меняется).
        var result = EffectiveStatusTimeline.Build(
            System.Array.Empty<RawSegment>(), System.Array.Empty<TaskInterval>(),
            System.Array.Empty<Interval>(), M(0), M(60));

        result.Should().ContainSingle();
        result[0].EffectiveStatus.Should().Be(EffectiveStatus.Offline);
    }

    [Fact]
    public void Build_GapAsNoData_ExplicitOfflineStaysOffline()
    {
        var raw = new[] { new RawSegment(ImmStatus.Offline, M(0), M(60)) };

        var result = EffectiveStatusTimeline.Build(
            raw, System.Array.Empty<TaskInterval>(), System.Array.Empty<Interval>(), M(0), M(60), gapAsNoData: true);

        result.Should().ContainSingle();
        result[0].EffectiveStatus.Should().Be(EffectiveStatus.Offline);
    }

    [Fact]
    public void Build_OfflineInsideOpenDowntime_IsOffline()
    {
        // ПЗП 19→20.10: ТПА стоял (простой открыт), потом пропала связь. Простой в журнале
        // продолжается, но период без связи — «Нет связи», а не «Простой» (ADR-0021).
        var raw = new[]
        {
            new RawSegment(ImmStatus.Idle,    M(0),  M(20)),
            new RawSegment(ImmStatus.Offline, M(20), M(50)),
            new RawSegment(ImmStatus.Auto,    M(50), M(60)),
        };
        var tasks = new[] { new TaskInterval(ActiveTaskStatus.InProgress, M(0), M(60)) };
        var downtimes = new[] { new Interval(M(0), M(50)) };

        var result = EffectiveStatusTimeline.Build(raw, tasks, downtimes, M(0), M(60));

        result.Should().HaveCount(3);
        result[0].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Downtime,   M(0),  M(20)));
        result[1].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Offline,    M(20), M(50)));
        result[2].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Production, M(50), M(60)));
    }

    [Fact]
    public void Build_OfflineDuringSetup_IsOffline()
    {
        var raw = new[]
        {
            new RawSegment(ImmStatus.Manual,  M(0),  M(30)),
            new RawSegment(ImmStatus.Offline, M(30), M(60)),
        };
        var tasks = new[] { new TaskInterval(ActiveTaskStatus.Setup, M(0), M(60)) };

        var result = EffectiveStatusTimeline.Build(raw, tasks, System.Array.Empty<Interval>(), M(0), M(60));

        result.Should().HaveCount(2);
        result[0].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Setup,   M(0),  M(30)));
        result[1].Should().BeEquivalentTo(new EffectiveSegment(EffectiveStatus.Offline, M(30), M(60)));
    }
}
