namespace Control.Core.Policies;

/// <summary>Масса материала на выпуск: детали и литник на каждое смыкание.</summary>
public static class MaterialMass
{
    /// <summary><c>quantity × деталь + ⌈quantity / cavities⌉ × литник</c>, граммы.</summary>
    public static decimal ForQuantity(long quantity, int cavities,
        decimal partWeightGrams, decimal runnerWeightGrams)
    {
        if (quantity <= 0 || cavities <= 0)
            return 0;

        var shots = Math.Ceiling(quantity / (decimal)cavities);
        return quantity * partWeightGrams + shots * runnerWeightGrams;
    }
}
