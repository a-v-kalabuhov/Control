using FluentAssertions;
using Wintime.Control.Core.DTOs.ShiftClosures;
using Wintime.Control.DemoTools.Planning;

namespace Wintime.Control.Tests.Unit.DemoTools;

public class ManualEntryMapperTests
{
    private static ShiftClosureEntryDto Entry(
        int automatic, bool hasOperators = true, bool fallback = false,
        double? average = null, int? planned = 30, int? packaging = 500, decimal weight = 3.2m) => new()
    {
        TaskId = Guid.NewGuid(),
        AutomaticOutputQuantity = automatic,
        HasOperators = hasOperators,
        IsManualFallbackRequired = fallback,
        AutomaticAverageFullCycleSeconds = average,
        PlannedFullCycleSeconds = planned,
        TaskPackagingUnit = packaging,
        NormPartWeightGrams = weight
    };

    [Fact]
    public void Map_WithOutputWithoutFallback_FillsWeightPackagingAndPlacesOnly()
    {
        var entry = Entry(1234);

        var input = ManualEntryMapper.Map([entry]).Single();

        input.Should().Be(new ShiftClosureManualEntryInput(entry.TaskId, 3.2m, null, 500, 2.47m, null, null));
    }

    [Fact]
    public void Map_Fallback_CopiesAutomaticOutputAndRoundsAverageCycle()
    {
        var entry = Entry(600, fallback: true, average: 27.4, packaging: 1000);

        var input = ManualEntryMapper.Map([entry]).Single();

        input.Should().Be(new ShiftClosureManualEntryInput(entry.TaskId, 3.2m, 27, 1000, 0.6m, 600, 0));
    }

    [Fact]
    public void Map_FallbackWithTinyAverage_UsesAtLeastOneSecond()
    {
        var input = ManualEntryMapper.Map([Entry(10, fallback: true, average: 0.3)]).Single();

        input.ManualFullCycleSeconds.Should().Be(1);
    }

    [Fact]
    public void Map_FallbackWithoutCycles_UsesPlannedCycleAndLeavesWeightEmpty()
    {
        var entry = Entry(0, fallback: true, average: null, planned: 42);

        var input = ManualEntryMapper.Map([entry]).Single();

        input.Should().Be(new ShiftClosureManualEntryInput(entry.TaskId, null, 42, null, null, 0, 0));
    }

    [Fact]
    public void Map_ZeroOutputWithoutFallback_SkipsRow()
    {
        ManualEntryMapper.Map([Entry(0)]).Should().BeEmpty();
    }

    [Fact]
    public void Map_FallbackFlagWithoutOperators_IsNotManualInput()
    {
        ManualEntryMapper.Map([Entry(0, hasOperators: false, fallback: true)]).Should().BeEmpty();
    }

    [Fact]
    public void Map_PlacesRoundHalfAwayFromZero()
    {
        var input = ManualEntryMapper.Map([Entry(1, packaging: 8)]).Single();

        input.PackagingPlaces.Should().Be(0.13m);
    }

    [Fact]
    public void Map_WithoutPackagingUnit_LeavesPackagingEmpty()
    {
        var input = ManualEntryMapper.Map([Entry(100, packaging: null)]).Single();

        input.ActualPackagingUnit.Should().BeNull();
        input.PackagingPlaces.Should().BeNull();
        input.ActualPartWeightGrams.Should().Be(3.2m);
    }
}
