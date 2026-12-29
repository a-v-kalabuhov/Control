using FluentAssertions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class PlanReachedMomentTests
{
    private static readonly DateTime T0 = new(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc);

    private static DateTime T(int n) => T0.AddMinutes(n);

    [Fact]
    public void Returns_cycle_that_crossed_the_plan() =>
        PlanReachedMoment.Resolve(10, 12, [(T(3), 4), (T(2), 4), (T(1), 4)]).Should().Be(T(3));

    [Fact]
    public void Walks_back_past_overproduction() =>
        PlanReachedMoment.Resolve(10, 16, [(T(4), 4), (T(3), 4), (T(2), 4), (T(1), 4)]).Should().Be(T(3));

    [Fact]
    public void Exact_plan_is_reached_by_last_cycle() =>
        PlanReachedMoment.Resolve(10, 10, [(T(2), 5), (T(1), 5)]).Should().Be(T(2));

    [Fact]
    public void Empty_returns_null() =>
        PlanReachedMoment.Resolve(10, 12, []).Should().BeNull();

    [Fact]
    public void Not_enough_cycles_returns_null() =>
        PlanReachedMoment.Resolve(10, 20, [(T(2), 4), (T(1), 4)]).Should().BeNull();

    [Fact]
    public void Output_below_plan_returns_null() =>
        PlanReachedMoment.Resolve(10, 8, [(T(2), 4), (T(1), 4)]).Should().BeNull();
}
