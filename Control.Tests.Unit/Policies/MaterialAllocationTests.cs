using Control.Core.Enums;
using Control.Core.Policies;
using FluentAssertions;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class MaterialAllocationTests
{
    private static readonly Guid P1 = Guid.NewGuid();
    private static readonly Guid P2 = Guid.NewGuid();
    private static readonly Guid K = Guid.NewGuid();

    private static RecipeRow Plastic(Guid id, decimal percent) => new(id, MaterialType.Plastic, true, percent);
    private static RecipeRow Colorant(Guid id, decimal percent) => new(id, MaterialType.Colorant, true, percent);

    private static void Verify(RecipeRow[] recipe, RecipeIssue issue, params MaterialShare[] expected)
    {
        MaterialAllocation.Allocate(1000m, recipe).Should().BeEquivalentTo(expected);
        MaterialAllocation.Check(recipe).Should().Be(issue);
    }

    [Fact]
    public void Sum100_ColorantOnTop() =>
        Verify(new[] { Plastic(P1, 70), Plastic(P2, 30), Colorant(K, 2) }, RecipeIssue.None,
            new MaterialShare(P1, 700), new MaterialShare(P2, 300), new MaterialShare(K, 20));

    [Fact]
    public void Below100_RestIsUnspecified() =>
        Verify(new[] { Plastic(P1, 60), Colorant(K, 2) }, RecipeIssue.PlasticSumBelow100,
            new MaterialShare(P1, 600), new MaterialShare(null, 400), new MaterialShare(K, 20));

    [Fact]
    public void ZeroPlastic_AllUnspecified() =>
        Verify(new[] { Colorant(K, 2) }, RecipeIssue.PlasticSumBelow100,
            new MaterialShare(null, 1000), new MaterialShare(K, 20));

    [Fact]
    public void Above100_PlasticsScaledDown() =>
        Verify(new[] { Plastic(P1, 100), Plastic(P2, 25), Colorant(K, 2) }, RecipeIssue.PlasticSumAbove100,
            new MaterialShare(P1, 800), new MaterialShare(P2, 200), new MaterialShare(K, 20));

    [Fact]
    public void NoRecipe_AllUnspecified() =>
        Verify(Array.Empty<RecipeRow>(), RecipeIssue.NoRecipe, new MaterialShare(null, 1000));

    [Fact]
    public void ZeroMass_KeepsMaterials() =>
        MaterialAllocation.Allocate(0m, new[] { Plastic(P1, 100) })
            .Should().BeEquivalentTo(new[] { new MaterialShare(P1, 0) });
}
