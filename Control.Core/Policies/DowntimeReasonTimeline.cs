using Control.Core.Constants;

namespace Control.Core.Policies;

/// <summary>Запись журнала простоев, обрезанная по окну; <paramref name="Reason"/> — null, если причина не указана.</summary>
public record DowntimeInterval(DateTime Start, DateTime End, string? Reason) : Interval(Start, End);

/// <summary>Сегмент хронологии с причиной; причина бывает только у <see cref="EffectiveStatus.Downtime"/>.</summary>
public record ReasonedSegment(string EffectiveStatus, DateTime Start, DateTime End, string? Reason);

/// <summary>
/// Причины простоя поверх готовой хронологии <see cref="EffectiveStatusTimeline"/>. Отдельный шаг, а не часть
/// Build: остальным потребителям хронологии нужен цельный простой, без деления по причинам.
/// </summary>
public static class DowntimeReasonTimeline
{
    /// <summary>
    /// Делит сегменты «Простой» там, где меняется причина. Записи журнала могут пересекаться:
    /// победитель выбирается по <see cref="DowntimePriority"/>.
    /// </summary>
    public static IReadOnlyList<ReasonedSegment> Split(
        IReadOnlyList<EffectiveSegment> segments, IReadOnlyList<DowntimeInterval> downtimes)
    {
        var result = new List<ReasonedSegment>(segments.Count);
        foreach (var segment in segments)
        {
            if (segment.EffectiveStatus != EffectiveStatus.Downtime)
            {
                result.Add(new ReasonedSegment(segment.EffectiveStatus, segment.Start, segment.End, null));
                continue;
            }

            var bounds = downtimes
                .SelectMany(d => new[] { d.Start, d.End })
                .Where(t => t > segment.Start && t < segment.End)
                .Append(segment.Start).Append(segment.End)
                .Distinct().Order().ToList();

            var first = result.Count;
            for (var i = 0; i < bounds.Count - 1; i++)
            {
                var (start, end) = (bounds[i], bounds[i + 1]);
                var winner = downtimes
                    .Where(d => d.Start <= start && end <= d.End)
                    .MaxBy(d => new DowntimePriority(!string.IsNullOrWhiteSpace(d.Reason), d.Start));
                var reason = string.IsNullOrWhiteSpace(winner?.Reason) ? null : winner.Reason;

                if (result.Count > first && result[^1].Reason == reason)
                    result[^1] = result[^1] with { End = end };
                else
                    result.Add(new ReasonedSegment(segment.EffectiveStatus, start, end, reason));
            }
        }
        return result;
    }

    /// <summary>
    /// Секунды простоя по причинам внутри [from, to), по убыванию. Округление — от начала периода,
    /// поэтому сумма равна часам состояния «Простой» и длительностям строк таблицы статусов.
    /// </summary>
    public static IReadOnlyList<(string? Reason, int Seconds)> SumByReason(
        IReadOnlyList<ReasonedSegment> segments, DateTime from, DateTime to)
    {
        int Offset(DateTime t) => (int)Math.Floor(((t < from ? from : t > to ? to : t) - from).TotalSeconds);

        return segments
            .Where(s => s.EffectiveStatus == EffectiveStatus.Downtime && s.End > from && s.Start < to)
            .GroupBy(s => s.Reason)
            .Select(g => (Reason: g.Key, Seconds: g.Sum(s => Offset(s.End) - Offset(s.Start))))
            .OrderByDescending(x => x.Seconds)
            .ToList();
    }
}
