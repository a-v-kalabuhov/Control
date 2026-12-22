using Wintime.Control.Core.Entities;

namespace Wintime.Control.Tests.Unit.DemoTools;

internal static class DemoTestData
{
    /// <summary>График демо: 08:00–20:00 и 20:00–08:00 по Москве (UTC+3, без перехода на летнее время).</summary>
    public static IReadOnlyList<Shift> Shifts() =>
    [
        new Shift { StartMinutes = 480, DurationMinutes = 720, BreakStartMinutes = 840, BreakDurationMinutes = 30, TimeZoneId = "Europe/Moscow" },
        new Shift { StartMinutes = 1200, DurationMinutes = 720, BreakStartMinutes = 120, BreakDurationMinutes = 30, TimeZoneId = "Europe/Moscow" }
    ];

    /// <summary>08:00 МСК 5 декабря 2026 — начало истории в тестах.</summary>
    public static readonly DateTime HistoryStart = Utc(2026, 12, 5, 5, 0);

    public static DateTime Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);
}
