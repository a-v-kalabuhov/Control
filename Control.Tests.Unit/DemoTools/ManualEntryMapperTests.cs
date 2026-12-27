using FluentAssertions;
using Control.Core.DTOs.ShiftClosures;
using Control.DemoTools.Planning;

namespace Control.Tests.Unit.DemoTools;

public class ManualEntryMapperTests
{
    private static int NoDefect(Guid taskId, int quantity) => 0;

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
    public void Map_WithOutputWithoutFallback_FillsWeightPackagingPlacesAndGoodQuantity()
    {
        var entry = Entry(1234);

        var input = ManualEntryMapper.Map([entry], NoDefect).Single();

        input.Should().Be(new ShiftClosureManualEntryInput(entry.TaskId, 3.2m, null, 500, 2.47m, 1234, 0));
    }

    [Fact]
    public void Map_Fallback_CopiesAutomaticOutputAndRoundsAverageCycle()
    {
        var entry = Entry(600, fallback: true, average: 27.4, packaging: 1000);

        var input = ManualEntryMapper.Map([entry], NoDefect).Single();

        input.Should().Be(new ShiftClosureManualEntryInput(entry.TaskId, 3.2m, 27, 1000, 0.6m, 600, 0));
    }

    [Fact]
    public void Map_FallbackWithTinyAverage_UsesAtLeastOneSecond()
    {
        var input = ManualEntryMapper.Map([Entry(10, fallback: true, average: 0.3)], NoDefect).Single();

        input.ManualFullCycleSeconds.Should().Be(1);
    }

    [Fact]
    public void Map_FallbackWithoutCycles_UsesPlannedCycleAndLeavesWeightEmpty()
    {
        var entry = Entry(0, fallback: true, average: null, planned: 42);

        var input = ManualEntryMapper.Map([entry], NoDefect).Single();

        input.Should().Be(new ShiftClosureManualEntryInput(entry.TaskId, null, 42, null, null, 0, 0));
    }

    [Fact]
    public void Map_Defect_IsSubtractedFromGoodQuantity()
    {
        var entry = Entry(1000);

        var input = ManualEntryMapper.Map([entry], (task, quantity) => task == entry.TaskId ? quantity / 50 : -1).Single();

        input.ManualDefectQuantity.Should().Be(20);
        input.ManualGoodQuantity.Should().Be(980);
    }

    [Fact]
    public void Map_ZeroOutputWithoutFallback_SkipsRow()
    {
        ManualEntryMapper.Map([Entry(0)], NoDefect).Should().BeEmpty();
    }

    [Fact]
    public void Map_FallbackFlagWithoutOperators_IsNotManualInput()
    {
        ManualEntryMapper.Map([Entry(0, hasOperators: false, fallback: true)], NoDefect).Should().BeEmpty();
    }

    [Fact]
    public void Map_PlacesRoundHalfAwayFromZero()
    {
        var input = ManualEntryMapper.Map([Entry(1, packaging: 8)], NoDefect).Single();

        input.PackagingPlaces.Should().Be(0.13m);
    }

    [Fact]
    public void Map_WithoutPackagingUnit_LeavesPackagingEmpty()
    {
        var input = ManualEntryMapper.Map([Entry(100, packaging: null)], NoDefect).Single();

        input.ActualPackagingUnit.Should().BeNull();
        input.PackagingPlaces.Should().BeNull();
        input.ActualPartWeightGrams.Should().Be(3.2m);
    }
}
