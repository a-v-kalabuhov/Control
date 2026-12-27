using Control.Core.Entities;

namespace Control.Core.Policies;

/// <summary>Выпуск строки закрытого рапорта и его масса: фактическая и по норме.</summary>
public sealed record ClosedShiftOutput(
    long Quantity,
    int AutomaticQuantity,
    bool ShowManualMark,
    decimal FactGrams,
    decimal NormGrams);

/// <summary>Факт расхода по строке закрытого сменного рапорта (BL-57).</summary>
public static class ShiftClosureMaterialFact
{
    /// <summary>
    /// Если введено хотя бы одно ручное поле, выпуск — годные + брак (пустое = 0), иначе автоматический.
    /// Факт считается по фактическому весу детали из рапорта, норма — по весу задания, литник — из задания.
    /// </summary>
    public static ClosedShiftOutput Calculate(ShiftClosureEntry entry,
        decimal taskPartWeightGrams, decimal taskRunnerWeightGrams)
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

        return new ClosedShiftOutput(
            quantity,
            entry.AutomaticOutputQuantity,
            showManualMark,
            MaterialMass.ForQuantity(quantity, entry.Cavities, actualPartWeight, taskRunnerWeightGrams),
            MaterialMass.ForQuantity(quantity, entry.Cavities, taskPartWeightGrams, taskRunnerWeightGrams));
    }
}
