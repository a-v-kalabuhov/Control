using Control.Core.Entities;
using Control.Core.Exceptions;

namespace Control.Core.Policies;

/// <summary>BL-21: расчёты по наладочным циклам задания.</summary>
public static class SetupRun
{
    /// <summary>
    /// Наладочный брак задания по успешным закрытым наладочным циклам. Циклы текущей незавершённой
    /// наладки (<c>EndTime &gt;= currentSetupStartedAt</c>) ещё не оценены и не входят.
    /// </summary>
    public static int DefectQuantity(IEnumerable<ImmCycle> cycles, DateTime? currentSetupStartedAt) =>
        cycles
            .Where(c => c.SetupGoodQuantity != null && c.IsSuccessful && c.EndTime != null)
            .Where(c => currentSetupStartedAt == null || c.EndTime < currentSetupStartedAt)
            .Sum(c => CycleOutput.Parts(c) - c.SetupGoodQuantity!.Value);

    /// <summary>
    /// Распределить годные одной наладки: успешные циклы заполняются с последних по <c>EndTime</c>,
    /// остальные получают 0.
    /// </summary>
    /// <param name="run">
    /// Только закрытые циклы этой наладки: открытый (<c>EndTime = null</c>) получил бы годные раньше, чем отлит.
    /// </param>
    public static void DistributeGood(IReadOnlyCollection<ImmCycle> run, int good)
    {
        var successful = run.Where(c => c.IsSuccessful).ToList();
        var parts = successful.Sum(CycleOutput.Parts);
        if (good < 0 || good > parts)
            throw new DomainException($"Годных деталей должно быть от 0 до {parts}");

        foreach (var cycle in run)
            cycle.SetupGoodQuantity = 0;

        foreach (var cycle in successful.OrderByDescending(c => c.EndTime))
        {
            var quantity = Math.Min(good, CycleOutput.Parts(cycle));
            cycle.SetupGoodQuantity = quantity;
            good -= quantity;
        }
    }
}
