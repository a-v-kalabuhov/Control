namespace Control.Core.Policies;

/// <summary>
/// MUN-09: серия выпуска в наладке — успешные циклы подряд без долгих пауз. Длительность серии —
/// от начала первого её цикла до конца последнего, по циклам, а не по текущему времени.
/// </summary>
public static class SetupOutputSeries
{
    private const int MinPauseLimitSeconds = 120;

    /// <summary>
    /// Конец цикла, на котором длительность серии впервые достигла <paramref name="threshold"/>;
    /// <c>null</c> — не достигла.
    /// </summary>
    /// <param name="successfulCycles">Успешные закрытые циклы этой наладки, порядок любой.</param>
    public static DateTime? ReachedAt(IEnumerable<(DateTime Start, DateTime End)> successfulCycles,
        int? plannedFullCycleSeconds, int idleThresholdSeconds, TimeSpan threshold)
    {
        // Пауза строго больше границы прерывает серию.
        var pauseLimit = TimeSpan.FromSeconds(plannedFullCycleSeconds is int planned
            ? Math.Max(3 * planned, MinPauseLimitSeconds)
            : idleThresholdSeconds);

        DateTime seriesStart = default;
        DateTime? previousEnd = null;
        foreach (var (start, end) in successfulCycles.OrderBy(c => c.Start))
        {
            if (previousEnd is not DateTime prevEnd || start - prevEnd > pauseLimit)
                seriesStart = start;
            if (end - seriesStart >= threshold)
                return end;
            previousEnd = end;
        }

        return null;
    }
}
