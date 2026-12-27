namespace Control.Core.DTOs.ProductType;

/// <summary>Тело <c>PUT /api/producttypes/{id}/products/{productId}/recipe</c> (BL-36).</summary>
public class SetProductRecipeRequestDto
{
    public List<RecipeIngredientInputDto>? Ingredients { get; set; }
    /// <summary>Вес литника изделия, г; null — не менять (BL-55).</summary>
    public decimal? RunnerWeightGrams { get; set; }
}

public class RecipeIngredientInputDto
{
    public Guid MaterialId { get; set; }
    public decimal Percent { get; set; }
}
