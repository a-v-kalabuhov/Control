using FluentAssertions;
using Control.Core.Entities;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class CycleOutputTests
{
    private static ImmCycle Cycle(int cavities, int? setupGood = null, int? moldCavities = null) => new()
    {
        Cavities = cavities,
        SetupGoodQuantity = setupGood,
        Mold = moldCavities is { } m ? new Mold { Cavities = m } : null
    };

    [Theory]
    [InlineData(4, null, 4)]
    [InlineData(4, 3, 3)]
    [InlineData(4, 0, 0)]
    public void Quantity_uses_setup_good_over_cavities(int cavities, int? setupGood, int expected)
    {
        CycleOutput.Quantity(Cycle(cavities, setupGood)).Should().Be(expected);
    }

    [Fact]
    public void Parts_falls_back_to_mold_cavities_when_snapshot_is_zero()
    {
        var cycle = Cycle(0, moldCavities: 2);

        CycleOutput.Parts(cycle).Should().Be(2);
        CycleOutput.Quantity(cycle).Should().Be(2);
    }

    [Fact]
    public void Parts_is_zero_without_snapshot_and_mold()
    {
        CycleOutput.Parts(Cycle(0)).Should().Be(0);
    }

    [Theory]
    [InlineData(4, null, 2)]
    [InlineData(4, 3, 2)]
    [InlineData(4, 0, 2)]
    [InlineData(0, null, 2)]
    public void QuantityQuery_matches_Quantity(int cavities, int? setupGood, int moldCavities)
    {
        var cycle = Cycle(cavities, setupGood, moldCavities);

        CycleOutput.QuantityQuery.Compile()(cycle).Should().Be(CycleOutput.Quantity(cycle));
    }

    [Theory]
    [InlineData(true, true, 4, null, true)]
    [InlineData(true, true, 4, 3, true)]
    [InlineData(true, false, 4, null, false)]
    [InlineData(false, true, 4, null, false)]
    [InlineData(true, true, 4, 0, false)]
    [InlineData(true, true, 0, null, false)]
    public void CountedQuery_takes_successful_closed_cycles_with_output(
        bool successful, bool closed, int cavities, int? setupGood, bool expected)
    {
        var cycle = Cycle(cavities, setupGood);
        cycle.IsSuccessful = successful;
        cycle.EndTime = closed ? DateTime.UtcNow : null;

        CycleOutput.CountedQuery.Compile()(cycle).Should().Be(expected);
    }
}
