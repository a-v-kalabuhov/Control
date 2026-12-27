using System.Globalization;
using Control.Core.DTOs.Planning;
using Control.Core.DTOs.Report;

namespace Control.Infrastructure.Reports;

/// <summary>Общие подписи выгрузок потребности в сырье. Время смен — по часам завода, как в сменном рапорте.</summary>
internal static class MaterialDemandText
{
    public const string Footnote =
        "Потребность по плану заданий, без складских остатков и без запаса на брак и наладку";

    public static string Title(MaterialDemandDto demand) => string.Create(CultureInfo.InvariantCulture,
        $"Потребность в сырье: {demand.DateFrom:dd.MM.yyyy} – {demand.DateTo:dd.MM.yyyy}");

    public static string GeneratedAt(MaterialDemandDto demand)
    {
        var zone = demand.Columns.FirstOrDefault()?.TimeZoneId ?? FactoryCalendar.DefaultTimeZoneId;
        return string.Create(CultureInfo.InvariantCulture, $"Сформировано: {Local(demand.Now, zone):dd.MM.yyyy HH:mm}");
    }

    public static string Time(MaterialDemandColumnDto column) => string.Create(CultureInfo.InvariantCulture,
        $"{Local(column.StartAt, column.TimeZoneId):HH:mm}–{Local(column.EndAt, column.TimeZoneId):HH:mm}");

    /// <summary>Пометка идущей смены: потребность посчитана с момента формирования, а не с начала смены.
    /// Пробел неразрывный: пометка переносится целиком.</summary>
    public static string Since(MaterialDemandDto demand, MaterialDemandColumnDto column) => string.Create(
        CultureInfo.InvariantCulture, $"(с\u00a0{Local(demand.Now, column.TimeZoneId):HH:mm})");

    public static string Shift(MaterialDemandColumnDto column) =>
        column.ShiftNumber is { } number ? $"Смена {number}" : "Сутки";

    public static string Date(DateOnly date) => date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    public static string GroupTotal(string type) =>
        type == MaterialGroupTypes.Colorant ? "Итого: Красители" : "Итого: Пластики";

    public static string Warning(string kind) => kind switch
    {
        MaterialDemandWarningKinds.UnknownCycle =>
            "Не задан цикл или число гнёзд: вся потребность отнесена к началу выпуска",
        MaterialDemandWarningKinds.OverdueNotIssued =>
            "Плановое начало прошло, задание не выдано: потребность посчитана от текущего момента",
        _ => MaterialConsumptionExcel.RecipeWarningText(kind)
    };

    private static DateTime Local(DateTime utc, string zoneId) =>
        TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(zoneId));
}
