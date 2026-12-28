using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Core.Policies;

public sealed record OrderTaskInput(Guid TaskId, TaskStatus Status, int PlanQuantity, int GoodQuantity, DateTime EndAt);

/// <summary><c>LateSeconds</c> — выход за срок заказа; <c>null</c> — в срок.</summary>
public sealed record OrderTaskCoverage(Guid TaskId, DateTime EndAt, double PlanPercent, double? FactPercent,
                                       double TotalPercent, long? LateSeconds);

public sealed record OrderCoverageResult(int GoodQuantity, int CoveredQuantity, int ShortageQuantity, long? LateSeconds,
                                         IReadOnlyList<OrderTaskCoverage> Tasks);

/// <summary>
/// Покрытие заказа заданиями и выход за срок (PZP-07e). Чистая функция, не хранится. Завершённое задание даёт
/// факт (выпуск − брак), незавершённое — план. Дату выполнения всего заказа не прогнозирует.
/// </summary>
public static class OrderCoverage
{
    public static OrderCoverageResult Calculate(int orderQuantity, DateTime dueAtUtc,
                                                IReadOnlyCollection<OrderTaskInput> tasks, DateTime nowUtc)
    {
        var covered = 0L;
        var items = new List<OrderTaskCoverage>(tasks.Count);
        foreach (var t in tasks.OrderBy(t => t.EndAt).ThenBy(t => t.TaskId))
        {
            var finished = IsFinished(t.Status);
            covered += finished ? t.GoodQuantity : t.PlanQuantity;
            // Незавершённое не закончится раньше «сейчас», даже если его план уже прошёл
            var end = !finished && nowUtc > t.EndAt ? nowUtc : t.EndAt;
            // Закрытое без годных ничего в заказ не дало — и опоздать не могло
            var late = end > dueAtUtc && (!finished || t.GoodQuantity > 0);
            items.Add(new OrderTaskCoverage(t.TaskId, t.EndAt, Percent(t.PlanQuantity),
                finished ? Percent(t.GoodQuantity) : null, Percent(covered),
                late ? (long)(end - dueAtUtc).TotalSeconds : null));
        }

        return new OrderCoverageResult(tasks.Sum(t => t.GoodQuantity), (int)Math.Min(covered, int.MaxValue),
            (int)Math.Max(orderQuantity - covered, 0), items.Max(i => i.LateSeconds), items);

        double Percent(long quantity) => orderQuantity > 0 ? quantity * 100.0 / orderQuantity : 0;
    }

    /// <summary>Окончание задания: факт завершённого; иначе прогноз; без прогноза — план с буфером.</summary>
    public static DateTime TaskEnd(BoardTiming timing, DateTime? finishedAt) =>
        finishedAt ?? timing.Fact.ForecastEnd ?? timing.Plan.BufferEnd ?? timing.Plan.SetupEnd;

    private static bool IsFinished(TaskStatus status) => status is TaskStatus.Completed or TaskStatus.Closed;
}
