using Control.Core.Entities;

namespace Control.Core.Policies;

public sealed record ShiftCycleMetrics(int OutputQuantity, double? AverageFullCycleSeconds);

/// <summary>Выпуск и средний полный цикл по успешным закрытым циклам задания.</summary>
public static class ShiftClosureCycleMetrics
{
    public static ShiftCycleMetrics Calculate(IEnumerable<ImmCycle> cycles, Guid taskId,
        DateTime shiftStartUtc, DateTime factEndUtc)
    {
        var selected = SuccessfulClosedCycles(cycles, taskId)
            .Where(c => c.EndTime!.Value >= shiftStartUtc && c.EndTime.Value < factEndUtc)
            .ToList();

        // BL-21: наладочные циклы дают выпуск (годные), но не входят в средний цикл.
        return new ShiftCycleMetrics(
            selected.Sum(CycleOutput.Quantity),
            selected.Where(c => c.SetupGoodQuantity == null).Average(c => (double?)c.DurationSeconds));
    }

    public static int PreviousOutput(IEnumerable<ImmCycle> cycles, Guid taskId, DateTime shiftStartUtc) =>
        SuccessfulClosedCycles(cycles, taskId)
            .Where(c => c.EndTime!.Value < shiftStartUtc)
            .Sum(CycleOutput.Quantity);

    private static IEnumerable<ImmCycle> SuccessfulClosedCycles(IEnumerable<ImmCycle> cycles, Guid taskId) =>
        cycles.Where(c => c.TaskId == taskId && c.IsSuccessful && c.EndTime != null);
}
