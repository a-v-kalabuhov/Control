using FluentAssertions;
using Control.Core.Policies;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Unit.Policies;

public class OrderCoverageTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Due = Now.AddDays(2);

    private static OrderTaskInput Task(TaskStatus status, int plan, int good, double endInHours) =>
        new(Guid.NewGuid(), status, plan, good, Now.AddHours(endInHours));

    [Fact]
    public void Finished_tasks_count_good_and_unfinished_count_plan()
    {
        var r = OrderCoverage.Calculate(1000, Due, new[]
        {
            Task(TaskStatus.Planned, 200, 0, 24),
            Task(TaskStatus.Completed, 300, 280, -10),
            Task(TaskStatus.InProgress, 400, 150, 5)
        }, Now);

        r.GoodQuantity.Should().Be(430);
        r.CoveredQuantity.Should().Be(880);
        r.ShortageQuantity.Should().Be(120);
        r.LateSeconds.Should().BeNull();
        r.Tasks.Select(t => t.PlanPercent).Should().Equal(30, 40, 20);
        r.Tasks.Select(t => t.FactPercent).Should().Equal(28, null, null);
        r.Tasks.Select(t => t.TotalPercent).Should().Equal(28, 68, 88);
    }

    [Fact]
    public void Order_without_tasks_lacks_everything()
    {
        var r = OrderCoverage.Calculate(1000, Due, Array.Empty<OrderTaskInput>(), Now);

        r.ShortageQuantity.Should().Be(1000);
        r.LateSeconds.Should().BeNull();
        r.Tasks.Should().BeEmpty();
    }

    [Fact]
    public void Excess_is_not_a_negative_shortage() =>
        OrderCoverage.Calculate(100, Due, new[] { Task(TaskStatus.Planned, 150, 0, 1) }, Now)
            .ShortageQuantity.Should().Be(0);

    [Fact]
    public void Ending_exactly_at_due_is_in_time_and_later_is_late()
    {
        var r = OrderCoverage.Calculate(100, Due,
            new[] { Task(TaskStatus.Planned, 50, 0, 48), Task(TaskStatus.Planned, 50, 0, 50) }, Now);

        r.Tasks.Select(t => t.LateSeconds).Should().Equal(null, 7200);
        r.LateSeconds.Should().Be(7200);
    }

    [Fact]
    public void Unfinished_task_planned_in_the_past_is_late_once_due_has_passed()
    {
        var task = Task(TaskStatus.Planned, 100, 0, -30);

        var r = OrderCoverage.Calculate(100, Now.AddHours(-1), new[] { task }, Now);

        r.LateSeconds.Should().Be(3600);
        r.Tasks.Single().EndAt.Should().Be(task.EndAt);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(10, true)]
    public void Closed_after_due_is_late_only_with_good_output(int good, bool late)
    {
        var r = OrderCoverage.Calculate(100, Now.AddHours(-5), new[] { Task(TaskStatus.Closed, 100, good, -1) }, Now);

        (r.LateSeconds != null).Should().Be(late);
    }

    [Fact]
    public void Forecast_is_end_of_task_that_completes_the_quantity()
    {
        var r = OrderCoverage.Calculate(100, Due, new[]
        {
            Task(TaskStatus.Planned, 40, 0, 90),                 // сверх количества заказа
            Task(TaskStatus.InProgress, 30, 5, 10),
            Task(TaskStatus.Completed, 30, 30, -5),
            Task(TaskStatus.Planned, 40, 0, 60)
        }, Now);

        r.ForecastAt.Should().Be(Now.AddHours(60));
    }

    [Fact]
    public void No_forecast_when_tasks_are_short_or_unknown_or_everything_is_done()
    {
        DateTime? Forecast(params OrderTaskInput[] tasks) => OrderCoverage.Calculate(100, Due, tasks, Now).ForecastAt;

        Forecast().Should().BeNull();
        Forecast(Task(TaskStatus.Planned, 99, 0, 5)).Should().BeNull();
        Forecast(Task(TaskStatus.Planned, 100, 0, 5) with { EndKnown = false }).Should().BeNull();
        Forecast(Task(TaskStatus.Completed, 100, 100, -5), Task(TaskStatus.Planned, 50, 0, 5)).Should().BeNull();
    }

    [Fact]
    public void Overdue_planned_task_needs_its_whole_duration_from_now()
    {
        var plan = new BoardPlan(Now.AddHours(-20), Now.AddHours(-19), Now.AddHours(-17), Now.AddHours(-16));
        OrderCoverage.NotBefore(TaskStatus.Planned, plan, Now).Should().Be(Now.AddHours(4));
        OrderCoverage.NotBefore(TaskStatus.InProgress, plan, Now).Should().BeNull();
        OrderCoverage.NotBefore(TaskStatus.Planned, plan, Now.AddHours(-30)).Should().BeNull();

        var task = Task(TaskStatus.Planned, 100, 0, -16) with { NotBefore = Now.AddHours(4) };
        var r = OrderCoverage.Calculate(100, Now.AddHours(3), new[] { task }, Now);

        r.ForecastAt.Should().Be(Now.AddHours(4));
        r.LateSeconds.Should().Be(3600);
        r.Tasks.Single().EndAt.Should().Be(task.EndAt);
    }

    [Fact]
    public void Task_end_is_fact_then_forecast_then_plan_with_buffer()
    {
        var plan = new BoardPlan(Now, Now.AddHours(1), Now.AddHours(3), Now.AddHours(4));
        BoardTiming Timing(DateTime? forecastEnd) => new(plan, new BoardFact(null, null, null, forecastEnd), null, null, null);

        OrderCoverage.TaskEnd(Timing(Now.AddHours(5)), Now.AddHours(2)).Should().Be(Now.AddHours(2));
        OrderCoverage.TaskEnd(Timing(Now.AddHours(5)), null).Should().Be(Now.AddHours(5));
        OrderCoverage.TaskEnd(Timing(null), null).Should().Be(Now.AddHours(4));
    }
}
