namespace Control.Core.Policies;

/// <summary>Запись журнала простоев с настоящими границами; <paramref name="End"/> — null, пока простой идёт.</summary>
public sealed record DowntimeRecord(Guid Id, DateTime Start, DateTime? End, bool HasReason);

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

        long Offset(DateTime t) => (long)Math.Floor((t - fromUtc).TotalSeconds);

        var result = new Dictionary<Guid, long>();
        var active = new SortedSet<(DowntimePriority Priority, Guid Id)>();
        var previous = fromUtc;
        foreach (var (at, isStart, key) in bounds)
        {
            if (at > previous && active.Count > 0)
            {
                var seconds = Offset(at) - Offset(previous);
                if (seconds > 0)
                    result[active.Max.Id] = result.GetValueOrDefault(active.Max.Id) + seconds;
            }
            previous = at;

            if (isStart)
                active.Add(key);
            else
                active.Remove(key);
        }
        return result;
    }
}
