using FluentAssertions;
using Control.Core.Policies;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Unit.Policies;

/// <summary>Оставшийся выпуск задания для потребности в сырье (BL-54).</summary>
public class FutureReleaseTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

    // Наладка 30 мин, 100 шт, 4 гнезда, цикл 60 с → 25 смыканий, 25 минут.
    private static FutureReleaseTask Task(TaskStatus status, DateTime plannedStart, DateTime? setupStarted = null,
        int actual = 0, int cavities = 4, int? cycle = 60) =>
        new(status, plannedStart, setupStarted, 30, 100, actual, cavities, cycle);

    private static OccupancySegment Queued(DateTime start) =>
        new(OccupancyKind.Forecast, start, start.AddHours(1));

    [Theory]
    [InlineData(TaskStatus.Planned)]
    [InlineData(TaskStatus.Issued)]
    public void NotStarted_ReleaseFollowsPlannedSetup(TaskStatus status)
    {
        var release = FutureRelease.Resolve(Task(status, Now.AddHours(5)), null, null, Now)!;

        release.StartUtc.Should().Be(Now.AddHours(5.5));
        release.Quantity.Should().Be(100);
        release.CycleSeconds.Should().Be(60);
    }

    [Fact]
    public void OverdueIssued_FollowsQueue()
    {
        var release = FutureRelease.Resolve(Task(TaskStatus.Issued, Now.AddDays(-2)), Queued(Now.AddHours(3)), null, Now)!;

        release.StartUtc.Should().Be(Now.AddHours(3.5));
    }

    [Fact]
    public void OverduePlanned_StartsNow_NotInThePast()
    {
        var release = FutureRelease.Resolve(Task(TaskStatus.Planned, Now.AddDays(-2)), null, null, Now)!;

        release.StartUtc.Should().Be(Now.AddMinutes(30));
    }

    [Theory]
    [InlineData(-10, 20)]  // в нормативе: от начала наладки
    [InlineData(-60, 10)]  // сверх норматива: через ExpectedDelay
    public void Setup_SameStagesAsOccupancy(int setupStartedMinutes, int expectedStartMinutes)
    {
        var release = FutureRelease.Resolve(
            Task(TaskStatus.Setup, Now.AddHours(-1), Now.AddMinutes(setupStartedMinutes)), null, null, Now)!;

        release.StartUtc.Should().Be(Now.AddMinutes(expectedStartMinutes));
    }

    [Fact]
    public void InProgress_RemainderAtActualRate()
    {
        // 120 шт/ч при 4 гнёздах — цикл 120 с вместо эталонных 60.
        var release = FutureRelease.Resolve(Task(TaskStatus.InProgress, Now.AddDays(-1), actual: 40), null,
            new ReleaseForecastResult(120m, Now.AddMinutes(30)), Now)!;

        release.StartUtc.Should().Be(Now);
        release.Quantity.Should().Be(60);
        release.CycleSeconds.Should().Be(120);
        release.Amount(1, 0, Now, Now.AddMinutes(10)).Quantity.Should().Be(20);
    }

    [Theory]
    [InlineData(TaskStatus.InProgress, 100)]
    [InlineData(TaskStatus.InProgress, 130)]
    [InlineData(TaskStatus.Completed, 0)]
    [InlineData(TaskStatus.Closed, 0)]
    public void NothingLeft_Null(TaskStatus status, int actual) =>
        FutureRelease.Resolve(Task(status, Now.AddDays(-1), actual: actual), null, null, Now).Should().BeNull();

    [Fact]
    public void Amount_AdjacentIntervalsSumToWhole()
    {
        var release = new FutureRelease(Now, 98, 4, 7.3);
        var bounds = new[] { 0, 1, 2.5, 3, 60 }.Select(m => Now.AddMinutes(m)).ToList();

        var parts = bounds.Zip(bounds.Skip(1), (from, to) => release.Amount(98.5m, 8m, from, to)).ToList();

        parts.Sum(p => p.Quantity).Should().Be(98);
        // 25 смыканий: последнее неполное тоже расходует литник.
        parts.Sum(p => p.MassGrams).Should().Be(98 * 98.5m + 25 * 8m);
    }

    [Fact]
    public void Amount_ShotEndingAtBoundary_BelongsToEarlierInterval()
    {
        var release = new FutureRelease(Now, 100, 4, 60);

        release.Amount(1, 0, Now, Now.AddMinutes(10)).Quantity.Should().Be(40);
        release.Amount(1, 0, Now.AddMinutes(10), Now.AddMinutes(20)).Quantity.Should().Be(40);
        release.Amount(1, 0, Now.AddHours(-1), Now).Quantity.Should().Be(0);
    }

    [Theory]
    [InlineData(4, null, 100 * 10 + 25 * 5)]
    [InlineData(0, 60, 100 * 10)]
    public void UnknownRate_WholeMassAtStart(int cavities, int? cycle, int expectedGrams)
    {
        var release = FutureRelease.Resolve(
            Task(TaskStatus.Planned, Now, cavities: cavities, cycle: cycle), null, null, Now)!;

        release.CycleSeconds.Should().BeNull();
        release.Amount(10, 5, release.StartUtc, release.StartUtc.AddMinutes(1)).MassGrams.Should().Be(expectedGrams);
    }
}
