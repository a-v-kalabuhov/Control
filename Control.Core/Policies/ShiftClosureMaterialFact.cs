using Control.Core.Entities;

namespace Control.Core.Policies;

/// <summary>Выпуск строки закрытого рапорта и его масса: фактическая и по норме.</summary>
public sealed record ClosedShiftOutput(
    long Quantity,
    int AutomaticQuantity,
    bool ShowManualMark,
    decimal FactGrams,
    decimal NormGrams,
    long SetupScrapParts = 0);

/// <summary>
/// BL-21: наладочные циклы смены, не покрытые выпуском строки рапорта.
/// </summary>
/// <param name="Parts">Бракованные наладочные детали.</param>
/// <param name="Cycles">Успешные наладочные смыкания.</param>
/// <param name="Good">Годные наладочные детали — уже входят в выпуск строки.</param>
public sealed record SetupScrap(long Parts, int Cycles, long Good);

/// <summary>Факт расхода по строке закрытого сменного рапорта (BL-57).</summary>
public static class ShiftClosureMaterialFact
{
    /// <summary>
    /// Если введено хотя бы одно ручное поле, выпуск — годные + брак (пустое = 0), иначе автоматический.
    /// Факт считается по фактическому весу детали из рапорта, норма — по весу задания, литник — из задания.
    /// Наладочный брак и литники наладочных смыканий сверх уже посчитанных по годным добавляются к обеим массам.
    /// </summary>
    public static ClosedShiftOutput Calculate(ShiftClosureEntry entry,
        decimal taskPartWeightGrams, decimal taskRunnerWeightGrams, SetupScrap? scrap = null)
    {
        var good = entry.ManualGoodQuantity;
        var defect = entry.ManualDefectQuantity;
        var isManual = good.HasValue || defect.HasValue;
        var quantity = isManual
            ? (long)(good ?? 0) + (defect ?? 0)
            : entry.AutomaticOutputQuantity;

        // Пометка не нужна только когда введены оба поля и сумма совпала с автоматическим выпуском.
        var showManualMark = isManual
            && (!good.HasValue || !defect.HasValue || quantity != entry.AutomaticOutputQuantity);

        // При выпуске вес в закрытом рапорте обязателен (ShiftClosureValidator);
        // вес задания — лишь запасной вариант, чтобы масса не пропала из отчёта.
        var actualPartWeight = entry.ActualPartWeightGrams ?? taskPartWeightGrams;

        var scrapParts = scrap?.Parts ?? 0;
        var scrapRunners = 0m;
        if (scrap is not null && entry.Cavities > 0)
            scrapRunners = Math.Max(0m, scrap.Cycles - Math.Ceiling(scrap.Good / (decimal)entry.Cavities))
                           * taskRunnerWeightGrams;

        return new ClosedShiftOutput(
            quantity,
            entry.AutomaticOutputQuantity,
            showManualMark,
            MaterialMass.ForQuantity(quantity, entry.Cavities, actualPartWeight, taskRunnerWeightGrams)
                + scrapParts * actualPartWeight + scrapRunners,
            MaterialMass.ForQuantity(quantity, entry.Cavities, taskPartWeightGrams, taskRunnerWeightGrams)
                + scrapParts * taskPartWeightGrams + scrapRunners,
            scrapParts);
    }
}
