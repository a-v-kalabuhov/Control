namespace Control.Core.Policies;

/// <summary>Ресурс, за который спорят два задания; <c>ImmAndMold</c> — общие и ТПА, и ПФ.</summary>
public enum ConflictResource { Imm, Mold, ImmAndMold }

/// <summary>
/// Вид конфликта: <c>Plan</c> — пересекаются только плановые отрезки (ошибка планировщика);
/// <c>Deviation</c> — в паре есть факт или прогноз (выполнение ушло от плана).
/// </summary>
public enum ConflictKind { Plan, Deviation }

/// <summary>
/// Задание для детектора: ресурсы и отрезки занятости (<see cref="TaskOccupancy"/>). <c>Queued</c> — просроченное
/// задание, прогноз которого — место в <see cref="OverdueQueue"/>.
/// </summary>
public sealed record ConflictTaskInput(Guid TaskId, Guid ImmId, Guid MoldId, IReadOnlyList<OccupancySegment> Segments,
                                       bool Queued = false);

/// <summary>Пара заданий в конфликте (на пару — одна запись); <c>OverlapSeconds</c> — суммарная длина пересечения.</summary>
public sealed record PlanConflict(Guid TaskId, Guid OtherTaskId, ConflictResource Resource, ConflictKind Kind,
                                  DateTime OverlapStart, DateTime OverlapEnd, long OverlapSeconds);

/// <summary>
/// Конфликты плана (PZP-07b, ADR-0040): пары заданий на одном ТПА или с одной ПФ, у которых суммарное пересечение
/// отрезков строго больше порога. Чистая функция, не хранится, ничего не блокирует. Сравнение — внутри групп
/// по ТПА и по ПФ (группы малы: задания одного станка/формы). План, вытесненный очередью просроченных, даёт один
/// конфликт с ней на ресурс — с первым мешающим заданием, иначе число пар росло бы с длиной очереди (BL-69, ADR-0040).
/// Пара, спорящая и за ТПА, и за ПФ, — один конфликт <see cref="ConflictResource.ImmAndMold"/>.
/// </summary>
public static class PlanConflictDetector
{
    public static IReadOnlyList<PlanConflict> Detect(IReadOnlyCollection<ConflictTaskInput> tasks, TimeSpan threshold)
    {
        var ordered = tasks
            .Where(t => t.Segments.Count > 0)
            .OrderBy(t => t.Segments.Min(s => s.Start))
            .ThenBy(t => t.TaskId)
            .ToList();

        var result = new List<PlanConflict>();
        foreach (var group in ordered.GroupBy(t => t.ImmId))
            result.AddRange(FirstQueuedPerPlan(Compare(group.ToList(), ConflictResource.Imm, threshold)));
        foreach (var group in ordered.GroupBy(t => t.MoldId))
            result.AddRange(FirstQueuedPerPlan(Compare(group.ToList(), ConflictResource.Mold, threshold)));

        // Порядок сторон в обеих группах один (ordered), пересечение зависит только от отрезков пары — записи совпадают
        return result
            .GroupBy(c => (c.TaskId, c.OtherTaskId))
            .Select(g => g.Count() == 1 ? g.First() : g.First() with { Resource = ConflictResource.ImmAndMold })
            .OrderBy(c => c.Kind)
            .ThenBy(c => c.OverlapStart)
            .ThenBy(c => c.TaskId)
            .ThenBy(c => c.OtherTaskId)
            .ToList();
    }

    // DisplacedPlan — план, вытесненный очередью; null — пара не «очередь × план», отбор её не касается.
    private sealed record Pair(PlanConflict Conflict, Guid? DisplacedPlan);

    private static IEnumerable<PlanConflict> FirstQueuedPerPlan(List<Pair> pairs) =>
        pairs.Where(p => p.DisplacedPlan is null).Select(p => p.Conflict)
            .Concat(pairs.Where(p => p.DisplacedPlan is not null)
                .GroupBy(p => p.DisplacedPlan)
                .Select(g => g.MinBy(p => p.Conflict.OverlapStart)!.Conflict));

    private static List<Pair> Compare(List<ConflictTaskInput> group, ConflictResource resource, TimeSpan threshold)
    {
        var result = new List<Pair>();
        for (var i = 0; i < group.Count; i++)
        for (var j = i + 1; j < group.Count; j++)
        {
            var a = group[i];
            var b = group[j];
            var total = TimeSpan.Zero;
            DateTime? first = null, last = null;

            foreach (var sa in a.Segments)
            foreach (var sb in b.Segments)
            {
                var start = sa.Start > sb.Start ? sa.Start : sb.Start;
                var end = sa.End < sb.End ? sa.End : sb.End;
                if (end <= start)
                    continue;
                total += end - start;
                if (first is null || start < first) first = start;
                if (last is null || end > last) last = end;
            }

            if (total <= threshold || first is null || last is null)
                continue;

            var kind = PlanOnly(a) && PlanOnly(b) ? ConflictKind.Plan : ConflictKind.Deviation;
            Guid? displacedPlan = a.Queued && PlanOnly(b) ? b.TaskId : b.Queued && PlanOnly(a) ? a.TaskId : null;
            result.Add(new Pair(new PlanConflict(a.TaskId, b.TaskId, resource, kind, first.Value, last.Value,
                                                 (long)Math.Ceiling(total.TotalSeconds)), displacedPlan));
        }

        return result;
    }

    private static bool PlanOnly(ConflictTaskInput task) => task.Segments.All(s => s.Kind == OccupancyKind.Plan);
}
