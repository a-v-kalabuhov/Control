namespace Control.Core.Policies;

/// <summary>Отбор времени простоев одного ТПА по литейщикам.</summary>
public static class DowntimeOperatorFilter
{
    /// <summary>
    /// Время внутри [fromUtc, toUtc), когда на ТПА работал хотя бы один из выбранных литейщиков, а при
    /// <paramref name="withoutOperator"/> — ещё и время, когда не был назначен никто. Интервалы не пересекаются
    /// и идут по порядку, поэтому при двух выбранных литейщиках общее время берётся один раз.
    /// </summary>
    public static IReadOnlyList<(DateTime Start, DateTime End)> Intervals(
        IEnumerable<OperatorAssignmentPeriod> assignments, IReadOnlySet<string> operatorIds, bool withoutOperator,
        DateTime fromUtc, DateTime toUtc)
    {
        var work = assignments
            .Select(a => (a.OperatorId, Work: OperatorWorkIntervalPolicy.Resolve(
                a.AssignedAt, a.UnassignedAt, a.ShiftStartUtc, a.ShiftEndUtc)))
            .Where(x => !x.Work.IsEmpty)
            .Select(x => (x.OperatorId, Start: Max(x.Work.WorkStart, fromUtc), End: Min(x.Work.WorkEnd, toUtc)))
            .Where(x => x.End > x.Start)
            .ToList();

        var selected = work.Where(x => operatorIds.Contains(x.OperatorId)).Select(x => (x.Start, x.End));
        return withoutOperator
            ? Merge(selected.Concat(Gaps(Merge(work.Select(x => (x.Start, x.End))), fromUtc, toUtc)))
            : Merge(selected);
    }

    /// <summary>
    /// Секунды каждой записи внутри <paramref name="intervals"/>; записей без единой секунды в словаре нет.
    /// Округление — смещением от начала окна, как в <see cref="DowntimeAllocation"/>. Оба списка — по порядку.
    /// </summary>
    public static IReadOnlyDictionary<Guid, long> CountedSeconds(
        IReadOnlyList<DowntimeSegment> segments, IReadOnlyList<(DateTime Start, DateTime End)> intervals, DateTime fromUtc)
    {
        var result = new Dictionary<Guid, long>();
        for (int s = 0, i = 0; s < segments.Count && i < intervals.Count;)
        {
            var start = Max(segments[s].Start, intervals[i].Start);
            var end = Min(segments[s].End, intervals[i].End);
            if (end > start)
            {
                var seconds = DowntimeAllocation.Offset(end, fromUtc) - DowntimeAllocation.Offset(start, fromUtc);
                if (seconds > 0)
                    result[segments[s].Id] = result.GetValueOrDefault(segments[s].Id) + seconds;
            }

            if (segments[s].End < intervals[i].End) s++;
            else i++;
        }
        return result;
    }

    private static List<(DateTime Start, DateTime End)> Merge(IEnumerable<(DateTime Start, DateTime End)> intervals)
    {
        var result = new List<(DateTime Start, DateTime End)>();
        foreach (var (start, end) in intervals.OrderBy(x => x.Start))
        {
            if (result.Count > 0 && start <= result[^1].End)
                result[^1] = (result[^1].Start, Max(result[^1].End, end));
            else
                result.Add((start, end));
        }
        return result;
    }

    private static IEnumerable<(DateTime Start, DateTime End)> Gaps(
        List<(DateTime Start, DateTime End)> merged, DateTime fromUtc, DateTime toUtc)
    {
        var previous = fromUtc;
        foreach (var (start, end) in merged)
        {
            if (start > previous)
                yield return (previous, start);
            previous = end;
        }
        if (toUtc > previous)
            yield return (previous, toUtc);
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}
