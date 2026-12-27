using FluentAssertions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class MaterialMassTests
{
    [Fact]
    public void ForQuantity_PartsPlusRunnerPerShot()
    {
        MaterialMass.ForQuantity(10_000, 4, 98m, 8m).Should().Be(1_000_000m);
    }

    [Fact]
    public void ForQuantity_IncompleteShot_RoundsUp()
    {
        MaterialMass.ForQuantity(5, 4, 10m, 3m).Should().Be(56m);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(-1, 4)]
    [InlineData(5, 0)]
    [InlineData(5, -1)]
    public void ForQuantity_NothingToCount_Zero(long quantity, int cavities)
    {
        MaterialMass.ForQuantity(quantity, cavities, 98m, 8m).Should().Be(0m);
    }
}
