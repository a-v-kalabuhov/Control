namespace Wintime.Control.DemoTools.Time;

/// <summary>Изменяемое время прогона утилиты (singleton). Его читает DemoClock в каждом DI-scope.</summary>
public sealed class DemoTime
{
    private DateTime _utcNow = DateTime.UtcNow;

    public DateTime UtcNow
    {
        get => _utcNow;
        set => _utcNow = value.Kind == DateTimeKind.Utc
            ? value
            : throw new ArgumentException("Время прогона должно быть в UTC", nameof(value));
    }
}
