using Control.Core.Enums;
using Control.Infrastructure.DemoTelemetry;
using FluentAssertions;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Unit.DemoTelemetry;

public class DemoCyclePlanTests
{
    private static readonly DateTime T0 = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);

    private static DemoTaskSnapshot TaskWith(int? full, int? injection = null)
        => new(Guid.NewGuid(), EntityTaskStatus.InProgress, WorkMode.Auto, 1000, 0, 4, full, injection);

    private static DemoCyclePlan Create(int? injectionNorm)
        => DemoCyclePlan.Create(7, TaskWith(100, injectionNorm), T0, TimeSpan.FromSeconds(100), new Random(1));

    [Theory]
    [InlineData(20, 24)]    // эталон помещается: 4 + 20
    [InlineData(56, 60)]    // ровно до 60 %
    [InlineData(57, 40)]    // не помещается → до 40 %
    [InlineData(null, 40)]
    public void Injection_end_follows_norm_or_falls_back(int? norm, int expectedEndSecond)
        => Create(norm).InjectionEndUtc.Should().Be(T0.AddSeconds(expectedEndSecond));

    [Theory]
    [InlineData(0, DemoPhase.Closing)]
    [InlineData(4, DemoPhase.InjectionStart)]
    [InlineData(24, DemoPhase.InjectionEnd)]
    [InlineData(60, DemoPhase.Cooling)]
    [InlineData(92, DemoPhase.Opening)]
    [InlineData(100, DemoPhase.Opened)]
    public void Phase_changes_at_seed_fractions(int second, DemoPhase expected)
        => Create(20).PhaseAt(T0.AddSeconds(second)).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-5)]
    public void Missing_norm_gives_60_seconds(int? full)
        => DemoCyclePlan.NominalDuration(TaskWith(full)).Should().Be(TimeSpan.FromSeconds(60));

    [Fact]
    public void Random_duration_stays_within_3_percent()
    {
        var random = new Random(1);
        var task = TaskWith(100);

        var samples = Enumerable.Range(0, 1000)
            .Select(_ => DemoCyclePlan.RandomDuration(task, random).TotalSeconds)
            .ToList();

        samples.Should().OnlyContain(s => s >= 97 && s <= 103);
        samples.Should().Contain(s => s < 98).And.Contain(s => s > 102);
    }

    [Fact]
    public void Cushion_and_times_are_rounded()
    {
        var task = TaskWith(100);
        var plan = DemoCyclePlan.Create(7, task, T0.AddTicks(1234), TimeSpan.FromSeconds(33.3337), new Random(1));

        plan.Number.Should().Be(7);
        plan.TaskId.Should().Be(task.Id);
        plan.Cavities.Should().Be(4);
        plan.Cushion.Should().BeInRange(800m, 1100m);
        decimal.Round(plan.Cushion, 1).Should().Be(plan.Cushion);
        new[]
        {
            plan.StartUtc, plan.InjectionStartUtc, plan.InjectionEndUtc,
            plan.CoolingUtc, plan.OpeningUtc, plan.EndUtc
        }.Should().OnlyContain(t => t.Ticks % TimeSpan.TicksPerMillisecond == 0 && t.Kind == DateTimeKind.Utc);
    }
}
