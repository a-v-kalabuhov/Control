using Control.Core.DTOs.ShiftClosures;

namespace Control.DemoTools.Planning;

/// <summary>
/// Ручные поля сменного рапорта «как телеметрия»: вес и тарная единица — из задания, места — по
/// автоматическому выпуску; брак — от <c>defectOf</c> (задание, выпуск смены), годные — остальной
/// автоматический выпуск. При обязательном ручном вводе (сырой Offline при литейщиках) заполняется и цикл —
/// средний автоматический (или эталон задания).
/// </summary>
public static class ManualEntryMapper
{
    public static IReadOnlyList<ShiftClosureManualEntryInput> Map(
        IEnumerable<ShiftClosureEntryDto> entries, Func<Guid, int, int> defectOf)
    {
        var result = new List<ShiftClosureManualEntryInput>();
        foreach (var entry in entries)
        {
            var fallback = entry.HasOperators && entry.IsManualFallbackRequired;
            var hasOutput = entry.AutomaticOutputQuantity > 0;
            if (!fallback && !hasOutput)
                continue;

            var defect = defectOf(entry.TaskId, entry.AutomaticOutputQuantity);
            var good = entry.AutomaticOutputQuantity - defect;
            int? cycle = null;
            if (fallback)
            {
                cycle = entry.AutomaticAverageFullCycleSeconds is { } average
                    ? Math.Max(1, (int)Math.Round(average, MidpointRounding.AwayFromZero))
                    : entry.PlannedFullCycleSeconds ?? 1;
            }

            decimal? weight = null, places = null;
            int? packaging = null;
            if (hasOutput)
            {
                weight = entry.NormPartWeightGrams;
                if (entry.TaskPackagingUnit is > 0 and var unit)
                {
                    packaging = unit;
                    places = Math.Round((decimal)entry.AutomaticOutputQuantity / unit, 2, MidpointRounding.AwayFromZero);
                }
            }

            result.Add(new ShiftClosureManualEntryInput(
                entry.TaskId, weight, cycle, packaging, places, good, defect));
        }
        return result;
    }
}
