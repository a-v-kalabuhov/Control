namespace Control.Core.Policies;

/// <summary>Количество и масса материала по нормативному плану за период.</summary>
public sealed record TaskPlanAmount(int Quantity, decimal MassGrams);

/// <summary>
/// Нормативный план задания за период (ARCH-03, ADR-0016): сколько штук должно было выйти
/// за время выпуска внутри <c>[from, to)</c> по эталону полного цикла.
/// <c>N(t) = min(P, ⌊(min(t, E) − S) / C⌋ × K)</c> — накопленный норматив к моменту t;
/// план за период = <c>N(to) − N(from)</c>. Поэтому сумма по дням равна плану
/// задания (не больше P), а простои внутри выпуска не вычитаются — это потери, видимые как
/// разрыв план/факт. Гнёзда K — рабочая копия <c>ShiftTask.Cavities</c> (прогноз, как в TaskPlanCalculator).
/// </summary>
public static class TaskPeriodPlan
{
    /// <summary>Накопленный норматив <c>N(t)</c>, не больше плана задания.</summary>
    /// <param name="release">Окно выпуска (<see cref="TaskActivityWindow.Release"/>); <c>null</c> → 0.</param>
    public static int CumulativeQuantity(Interval? release, int planQuantity, int cavities,
                                         int? fullCycleSeconds, DateTime atUtc)
    {
        if (release is null || fullCycleSeconds is not > 0 || cavities <= 0 || planQuantity <= 0)
            return 0;

        var until = atUtc < release.End ? atUtc : release.End;
        if (until <= release.Start)
            return 0;

        long cap = planQuantity;
        long shots = (long)((until - release.Start).TotalSeconds / fullCycleSeconds.Value);
        // shots × K с насыщением до плана: переполнения быть не должно
        return (int)(shots >= (cap + cavities - 1) / cavities ? cap : Math.Min(cap, shots * cavities));
    }

    /// <param name="release">Окно выпуска (<see cref="TaskActivityWindow.Release"/>); <c>null</c> → 0.</param>
    public static int Calculate(Interval? release, int planQuantity, int cavities, int? fullCycleSeconds,
                                DateTime fromUtc, DateTime toUtc) =>
        CumulativeQuantity(release, planQuantity, cavities, fullCycleSeconds, toUtc)
        - CumulativeQuantity(release, planQuantity, cavities, fullCycleSeconds, fromUtc);

    /// <summary>
    /// План за период в штуках и граммах. Обе величины — разности накопленных значений,
    /// поэтому сумма по соседним периодам равна значению за весь период.
    /// </summary>
    public static TaskPlanAmount CalculateAmount(Interval? release, int planQuantity, int cavities,
        int? fullCycleSeconds, decimal partWeightGrams, decimal runnerWeightGrams,
        DateTime fromUtc, DateTime toUtc)
    {
        var from = CumulativeQuantity(release, planQuantity, cavities, fullCycleSeconds, fromUtc);
        var to = CumulativeQuantity(release, planQuantity, cavities, fullCycleSeconds, toUtc);
        var mass = MaterialMass.ForQuantity(to, cavities, partWeightGrams, runnerWeightGrams)
                   - MaterialMass.ForQuantity(from, cavities, partWeightGrams, runnerWeightGrams);
        return new TaskPlanAmount(to - from, mass);
    }
}
