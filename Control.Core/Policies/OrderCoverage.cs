using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Core.Policies;

/// <summary>
/// <c>EndAt</c> — окончание на диаграмме. <c>NotBefore</c> — раньше чего незавершённое не закончится (<c>null</c> — «сейчас»).
/// <c>EndKnown</c> = false — выпуск не посчитать (нет эталона цикла), прогноз заказа по такому заданию невозможен.
/// </summary>
public sealed record OrderTaskInput(Guid TaskId, TaskStatus Status, int PlanQuantity, int GoodQuantity, DateTime EndAt,
                                    DateTime? NotBefore = null, bool EndKnown = true);

/// <summary><c>LateSeconds</c> — выход за срок заказа; <c>null</c> — в срок.</summary>
public sealed record OrderTaskCoverage(Guid TaskId, DateTime EndAt, double PlanPercent, double? FactPercent,
                                       double TotalPercent, long? LateSeconds);

/// <summary><c>ForecastAt</c> — прогноз выполнения заказа; <c>null</c> — недоступен или прогнозировать нечего.</summary>
public sealed record OrderCoverageResult(int GoodQuantity, int CoveredQuantity, int ShortageQuantity, long? LateSeconds,
                                         DateTime? ForecastAt,
                                         IReadOnlyList<OrderTaskCoverage> Tasks);

/// <summary>
/// Покрытие заказа заданиями и выход за срок (PZP-07e). Чистая функция, не хранится. Завершённое задание даёт
/// факт (выпуск − брак), незавершённое — план. Прогноз заказа — окончание задания, на котором покрытие достигает
/// количества; влияние задержки одного задания на следующие, стоящие по плану, не учитывается.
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
            var end = ExpectedEnd(t, nowUtc);
            // Закрытое без годных ничего в заказ не дало — и опоздать не могло
            var late = end > dueAtUtc && (!finished || t.GoodQuantity > 0);
            items.Add(new OrderTaskCoverage(t.TaskId, t.EndAt, Percent(t.PlanQuantity),
                finished ? Percent(t.GoodQuantity) : null, Percent(covered),
                late ? (long)(end - dueAtUtc).TotalSeconds : null));
        }

        return new OrderCoverageResult(tasks.Sum(t => t.GoodQuantity), (int)Math.Min(covered, int.MaxValue),
            (int)Math.Max(orderQuantity - covered, 0), items.Max(i => i.LateSeconds),
            Forecast(orderQuantity, tasks, nowUtc), items);

        double Percent(long quantity) => orderQuantity > 0 ? quantity * 100.0 / orderQuantity : 0;
    }

    /// <summary>
    /// Раньше чего не закончится неначатое <c>Planned</c>, чьё плановое начало прошло: «сейчас» + вся его плановая
    /// длительность. Прочим хватает «сейчас»: у начатых и просроченных выданных есть свой прогноз.
    /// </summary>
    public static DateTime? NotBefore(TaskStatus status, BoardPlan plan, DateTime nowUtc) =>
        status == TaskStatus.Planned && nowUtc > plan.SetupStart
            ? TaskOccupancy.Add(nowUtc, (plan.BufferEnd ?? plan.SetupEnd) - plan.SetupStart)
            : null;

    // Заказ выполнен, когда набрано его количество: задания сверх него дату не отодвигают.
    // Набрано уже завершёнными — прогнозировать нечего.
    private static DateTime? Forecast(int orderQuantity, IEnumerable<OrderTaskInput> tasks, DateTime nowUtc)
    {
        var covered = 0L;
        foreach (var t in tasks.OrderBy(t => !IsFinished(t.Status)).ThenBy(t => ExpectedEnd(t, nowUtc)))
        {
            var finished = IsFinished(t.Status);
            if (!finished && !t.EndKnown)
                return null;
            covered += finished ? t.GoodQuantity : t.PlanQuantity;
            if (covered >= orderQuantity)
                return finished ? null : ExpectedEnd(t, nowUtc);
        }
        return null;
    }

    // Незавершённое не закончится раньше «сейчас», даже если его план уже прошёл
    private static DateTime ExpectedEnd(OrderTaskInput t, DateTime nowUtc)
    {
        var notBefore = t.NotBefore ?? nowUtc;
        return !IsFinished(t.Status) && notBefore > t.EndAt ? notBefore : t.EndAt;
    }

    /// <summary>Окончание задания: факт завершённого; иначе прогноз; без прогноза — план с буфером.</summary>
    public static DateTime TaskEnd(BoardTiming timing, DateTime? finishedAt) =>
        finishedAt ?? timing.Fact.ForecastEnd ?? timing.Plan.BufferEnd ?? timing.Plan.SetupEnd;

    private static bool IsFinished(TaskStatus status) => status is TaskStatus.Completed or TaskStatus.Closed;
}
