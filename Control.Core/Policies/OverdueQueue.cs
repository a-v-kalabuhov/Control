namespace Control.Core.Policies;

/// <summary>Просроченное выданное задание, ожидающее начала наладки.</summary>
public sealed record QueuedTask(Guid TaskId, Guid ImmId, Guid MoldId, DateTime PlannedStartUtc, TaskPlan Plan);

/// <summary>ТПА и ПФ заняты идущим заданием (наладка/выпуск) до прогнозного конца, UTC.</summary>
public sealed record RunningOccupancy(Guid ImmId, Guid MoldId, DateTime UntilUtc);

/// <summary>
/// Прогноз просроченных <c>Issued</c> очередью (BL-69, ADR-0040): на одном ТПА и с одной ПФ они выполняются по
/// одному. Порядок — плановое начало, затем Id; строгий: задание, ждущее ПФ, на своём ТПА никто не обгоняет.
/// Начало = max(сейчас + <see cref="TaskOccupancy.ExpectedDelay"/>, освобождение ТПА, освобождение ПФ), длина —
/// наладка + выпуск без буфера. Ещё не наступившие планы очередь не задерживают: наезд на них — конфликт.
/// Считать только по всем незавершённым заданиям цеха, иначе места в очереди неверны. Чистая функция, не хранится.
/// </summary>
public static class OverdueQueue
{
    public static IReadOnlyDictionary<Guid, OccupancySegment> Build(IReadOnlyCollection<QueuedTask> overdue,
        IReadOnlyCollection<RunningOccupancy> running, DateTime nowUtc)
    {
        var immFree = running.GroupBy(r => r.ImmId).ToDictionary(g => g.Key, g => g.Max(r => r.UntilUtc));
        var moldFree = running.GroupBy(r => r.MoldId).ToDictionary(g => g.Key, g => g.Max(r => r.UntilUtc));
        var earliest = TaskOccupancy.Add(nowUtc, TaskOccupancy.ExpectedDelay);

        var result = new Dictionary<Guid, OccupancySegment>(overdue.Count);
        foreach (var task in overdue.OrderBy(t => t.PlannedStartUtc).ThenBy(t => t.TaskId))
        {
            var start = earliest;
            if (immFree.TryGetValue(task.ImmId, out var imm) && imm > start) start = imm;
            if (moldFree.TryGetValue(task.MoldId, out var mold) && mold > start) start = mold;

            var end = TaskOccupancy.Add(TaskOccupancy.Add(start, TaskOccupancy.Span(task.Plan.SetupSeconds)),
                                        TaskOccupancy.Span(task.Plan.ReleaseSeconds ?? 0));
            immFree[task.ImmId] = end;
            moldFree[task.MoldId] = end;
            if (end > start)
                result[task.TaskId] = new OccupancySegment(OccupancyKind.Forecast, start, end);
        }

        return result;
    }
}
