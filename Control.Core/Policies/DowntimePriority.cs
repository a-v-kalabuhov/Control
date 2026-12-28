namespace Control.Core.Policies;

/// <summary>
/// Кто из пересекающихся записей журнала простоев получает момент времени; больше — важнее:
/// запись с причиной важнее записи без причины, среди равных — начатая позже (по настоящему началу).
/// Правило общее для <see cref="DowntimeReasonTimeline"/> и <see cref="DowntimeAllocation"/>.
/// </summary>
public readonly record struct DowntimePriority(bool HasReason, DateTime Start) : IComparable<DowntimePriority>
{
    public int CompareTo(DowntimePriority other)
    {
        var byReason = HasReason.CompareTo(other.HasReason);
        return byReason != 0 ? byReason : Start.CompareTo(other.Start);
    }
}
