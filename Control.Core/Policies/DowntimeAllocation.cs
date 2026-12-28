namespace Control.Core.Policies;

/// <summary>Запись журнала простоев с настоящими границами; <paramref name="End"/> — null, пока простой идёт.</summary>
public sealed record DowntimeRecord(Guid Id, DateTime Start, DateTime? End, bool HasReason);

/// <summary>Отрезок времени, доставшийся записи <paramref name="Id"/>.</summary>
public readonly record struct DowntimeSegment(Guid Id, DateTime Start, DateTime End);

/// <summary>Делит время окна между записями одного ТПА: каждый момент достаётся одной записи.</summary>
public static class DowntimeAllocation
{
    /// <summary>
    /// Засчитанные секунды записей внутри [fromUtc, toUtc); записей без единой секунды в словаре нет.
    /// Победитель — по <see cref="DowntimePriority"/>, при равенстве — с большим Id. Округление — смещением от начала
    /// окна, поэтому сумма по записям равна длине их объединения, округлённой так же (точно — при целых секундах).
    /// </summary>
    public static IReadOnlyDictionary<Guid, long> CountedSeconds(
        IReadOnlyCollection<DowntimeRecord> records, DateTime fromUtc, DateTime toUtc)
    {
        var result = new Dictionary<Guid, long>();
        foreach (var segment in Segments(records, fromUtc, toUtc))
        {
            var seconds = Offset(segment.End, fromUtc) - Offset(segment.Start, fromUtc);
            if (seconds > 0)
                result[segment.Id] = result.GetValueOrDefault(segment.Id) + seconds;
        }
        return result;
    }

    /// <summary>Целые секунды от начала окна — общее округление всех расчётов отчёта.</summary>
    internal static long Offset(DateTime at, DateTime fromUtc) => (long)Math.Floor((at - fromUtc).TotalSeconds);

    /// <summary>Непересекающиеся отрезки окна [fromUtc, toUtc) по порядку, каждый — у записи-победителя.</summary>
    public static IReadOnlyList<DowntimeSegment> Segments(
        IReadOnlyCollection<DowntimeRecord> records, DateTime fromUtc, DateTime toUtc)
    {
        var bounds = new List<(DateTime At, bool IsStart, (DowntimePriority Priority, Guid Id) Key)>(records.Count * 2);
        foreach (var record in records)
        {
            var start = record.Start > fromUtc ? record.Start : fromUtc;
            var end = record.End is { } e && e < toUtc ? e : toUtc;
            if (end <= start)
                continue;

            var key = (new DowntimePriority(record.HasReason, record.Start), record.Id);
            bounds.Add((start, true, key));
            bounds.Add((end, false, key));
        }
        bounds.Sort((a, b) => a.At.CompareTo(b.At));

        var result = new List<DowntimeSegment>();
        var active = new SortedSet<(DowntimePriority Priority, Guid Id)>();
        var previous = fromUtc;
        foreach (var (at, isStart, key) in bounds)
        {
            if (at > previous && active.Count > 0)
                result.Add(new DowntimeSegment(active.Max.Id, previous, at));
            previous = at;

            if (isStart)
                active.Add(key);
            else
                active.Remove(key);
        }
        return result;
    }
}
