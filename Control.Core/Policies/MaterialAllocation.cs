using Control.Core.Enums;

namespace Control.Core.Policies;

/// <summary>Чего не хватает рецепту, чтобы разложить массу без оговорок.</summary>
public enum RecipeIssue { None, NoRecipe, PlasticSumBelow100, PlasticSumAbove100 }

/// <summary>Доля массы на материал; <c>MaterialId == null</c> — «Материал не указан».</summary>
public sealed record MaterialShare(Guid? MaterialId, decimal Grams);

/// <summary>Раскладка массы по копии рецепта задания (BL-57).</summary>
public static class MaterialAllocation
{
    /// <summary>
    /// Пластики делят массу: остаток до 100 % идёт в «Материал не указан», сумма больше 100 %
    /// пропорционально уменьшается. Краситель считается сверх массы. Доли — в порядке строк рецепта,
    /// «Материал не указан» — последним.
    /// </summary>
    public static IReadOnlyList<MaterialShare> Allocate(decimal massGrams, IReadOnlyList<RecipeRow> recipe)
    {
        var plasticSum = RecipeRules.PlasticSum(recipe);
        var plasticBase = Math.Max(plasticSum, 100m);

        var shares = recipe
            .Select(r => new MaterialShare(r.MaterialId,
                massGrams * r.Percent / (r.MaterialType == MaterialType.Plastic ? plasticBase : 100m)))
            .ToList();

        if (plasticSum < 100m)
            shares.Add(new MaterialShare(null, massGrams * (100m - plasticSum) / 100m));

        return shares;
    }

    public static RecipeIssue Check(IReadOnlyList<RecipeRow> recipe)
    {
        if (recipe.Count == 0)
            return RecipeIssue.NoRecipe;

        return RecipeRules.PlasticSum(recipe) switch
        {
            < 100m => RecipeIssue.PlasticSumBelow100,
            > 100m => RecipeIssue.PlasticSumAbove100,
            _ => RecipeIssue.None
        };
    }
}
