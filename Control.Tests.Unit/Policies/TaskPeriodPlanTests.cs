using FluentAssertions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class TaskPeriodPlanTests
{
    private static readonly DateTime S = new(2026, 10, 13, 8, 0, 0, DateTimeKind.Utc);
    private static DateTime H(double hours) => S.AddHours(hours);

    // Эталон 60 с, 2 гнезда → 120 шт/ч
    private static int Plan(Interval? release, int plan, DateTime from, DateTime to) =>
        TaskPeriodPlan.Calculate(release, plan, cavities: 2, fullCycleSeconds: 60, from, to);

    [Fact]
    public void TaskInsidePeriod_FullNormCappedByPlan()
    {
        Plan(new Interval(H(1), H(3)), 1000, H(0), H(24)).Should().Be(240);
        Plan(new Interval(H(1), H(3)), 100, H(0), H(24)).Should().Be(100);
    }

    [Fact]
    public void ThreeDayTask_SumOfDaysEqualsTotalNorm()
    {
        var release = new Interval(H(3), H(51)); // 48 ч → 5760 шт по норме
        var d1 = Plan(release, 100_000, H(-8), H(16));
        var d2 = Plan(release, 100_000, H(16), H(40));
        var d3 = Plan(release, 100_000, H(40), H(64));
        d2.Should().Be(2880);
        (d1 + d2 + d3).Should().Be(5760);
    }

    [Fact]
    public void SumOfDaysNeverExceedsPlan_TailGoesToDayWhereNormReachedPlan()
    {
        var release = new Interval(H(0), H(48));
        var d1 = Plan(release, 3000, H(0), H(24));  // норма 2880
        var d2 = Plan(release, 3000, H(24), H(48)); // остаток 120
        d1.Should().Be(2880);
        d2.Should().Be(120);
    }

    [Fact]
    public void PartialShot_RoundsDown()
    {
        // 90 с выпуска при эталоне 60 с → 1 смыкание × 2 гнезда
        Plan(new Interval(S, S.AddSeconds(90)), 1000, H(-1), H(1)).Should().Be(2);
    }

    [Fact]
    public void PeriodBeforeRelease_Zero()
    {
        Plan(new Interval(H(10), H(20)), 1000, H(0), H(5)).Should().Be(0);
    }

    [Fact]
    public void NoRelease_Zero()
    {
        Plan(null, 1000, H(0), H(24)).Should().Be(0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-5)]
    public void NoCycleNorm_Zero(int? cycle)
    {
        TaskPeriodPlan.Calculate(new Interval(H(0), H(5)), 1000, 2, cycle, H(0), H(24)).Should().Be(0);
    }

    [Fact]
    public void NoCavities_Zero()
    {
        TaskPeriodPlan.Calculate(new Interval(H(0), H(5)), 1000, 0, 60, H(0), H(24)).Should().Be(0);
    }

    [Fact]
    public void HugeValues_DoNotOverflow()
    {
        TaskPeriodPlan.Calculate(new Interval(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc)),
            int.MaxValue, int.MaxValue, 1, H(0), H(24)).Should().BeInRange(0, int.MaxValue);
    }

    [Fact]
    public void CumulativeQuantity_GrowsByShotsAndStopsAtPlanAndReleaseEnd()
    {
        var r = new Interval(S, S.AddMinutes(10));
        int N(int plan, double minutes) => TaskPeriodPlan.CumulativeQuantity(r, plan, 4, 60, S.AddMinutes(minutes));
        N(10, -1).Should().Be(0);
        N(10, 1).Should().Be(4);
        N(10, 3).Should().Be(10);        // 12 шт по нормативу, план 10
        N(1000, 60).Should().Be(40);     // выпуск закончился через 10 минут
    }

    [Fact]
    public void CalculateAmount_SumOfPartsEqualsWhole_ForQuantityAndMass()
    {
        // N: 4 → 8 → 10; W = N×98 + ⌈N/4⌉×8
        var r = new Interval(S, H(1));
        TaskPlanAmount A(double from, double to) => TaskPeriodPlan.CalculateAmount(
            r, 10, 4, 60, 98m, 8m, S.AddMinutes(from), S.AddMinutes(to));
        var parts = new[] { A(0, 1), A(1, 2), A(2, 3), A(3, 60) };
        parts.Select(p => p.Quantity).Should().Equal(4, 4, 2, 0);
        A(0, 60).Should().Be(new TaskPlanAmount(10, 1004m));
        parts.Sum(p => p.MassGrams).Should().Be(1004m);
    }

    [Fact]
    public void CalculateAmount_NoRelease_Zero() =>
        TaskPeriodPlan.CalculateAmount(null, 10, 4, 60, 98m, 8m, S, H(1)).Should().Be(new TaskPlanAmount(0, 0m));
}
