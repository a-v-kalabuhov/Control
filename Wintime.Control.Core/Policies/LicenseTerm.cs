namespace Wintime.Control.Core.Policies;

/// <summary>
/// Формула срока (CONN-04, 8.2) — общая для settings, preview и warning. Порог — фиксированные
/// 14×24 ч без tzdb; daysRemaining = ceil(остаток в сутках). Только для действующей лицензии.
/// </summary>
public static class LicenseTerm
{
    public static readonly TimeSpan ExpiringSoonThreshold = TimeSpan.FromDays(14);

    public static (bool ExpiringSoon, int DaysRemaining) Compute(DateTimeOffset exp, DateTimeOffset now)
    {
        var remaining = exp - now;
        if (remaining <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(now), "Срок истёк: формула только для now < exp.");
        return (remaining <= ExpiringSoonThreshold, (int)Math.Ceiling(remaining.TotalDays));
    }
}