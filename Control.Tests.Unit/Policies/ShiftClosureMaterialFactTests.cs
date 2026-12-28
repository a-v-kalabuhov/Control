using Control.Core.Entities;
using Control.Core.Policies;
using FluentAssertions;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class ShiftClosureMaterialFactTests
{
    private static ClosedShiftOutput Calc(int auto, int? good, int? defect, decimal? actualWeight = 106.6m) =>
        ShiftClosureMaterialFact.Calculate(new ShiftClosureEntry
        {
            Cavities = 4,
            ActualPartWeightGrams = actualWeight,
            AutomaticOutputQuantity = auto,
            ManualGoodQuantity = good,
            ManualDefectQuantity = defect
        }, taskPartWeightGrams: 98m, taskRunnerWeightGrams: 8m);

    // Контрольный пример спеки
    [Fact]
    public void AutomaticOutput_FactByActualWeight_NormByTaskWeight() =>
        Calc(auto: 7000, good: null, defect: null).Should()
            .Be(new ClosedShiftOutput(7000, 7000, false, 760_200m, 700_000m));

    [Theory]
    [InlineData(10, 2, 12, true)]      // BothFields_Sum
    [InlineData(10, null, 10, true)]   // OnlyGood_DefectIsZero
    [InlineData(null, 3, 3, true)]     // OnlyDefect_GoodIsZero
    [InlineData(7, null, 7, true)]     // OnlyOneField_EqualToAutomatic_StillMarked
    [InlineData(5, 2, 7, false)]       // BothFields_EqualToAutomatic_NoMark
    public void ManualOutput_OverridesAutomatic(int? good, int? defect, long quantity, bool mark)
    {
        var result = Calc(auto: 7, good, defect);

        result.Quantity.Should().Be(quantity);
        result.AutomaticQuantity.Should().Be(7);
        result.ShowManualMark.Should().Be(mark);
    }

    [Fact]
    public void ManualZero_OverridesAutomatic() =>
        Calc(auto: 7, good: 0, defect: 0).Should()
            .Be(new ClosedShiftOutput(0, 7, true, 0m, 0m));

    // BL-21: автоматический выпуск — 11 годных наладочных; сверху 9 бракованных деталей
    // и литники тех смыканий, что не покрыты ⌈11 / 4⌉ = 3.
    private static ClosedShiftOutput CalcScrap(SetupScrap scrap, int auto = 11) =>
        ShiftClosureMaterialFact.Calculate(new ShiftClosureEntry
        {
            Cavities = 4,
            ActualPartWeightGrams = 10m,
            AutomaticOutputQuantity = auto
        }, taskPartWeightGrams: 8m, taskRunnerWeightGrams: 5m, scrap);

    [Fact]
    public void SetupScrap_AddsRejectedPartsAndRunners()
    {
        var result = CalcScrap(new SetupScrap(Parts: 9, Cycles: 5, Good: 11));

        result.Quantity.Should().Be(11);
        result.FactGrams.Should().Be(20 * 10m + 5 * 5m);
        result.NormGrams.Should().Be(20 * 8m + 5 * 5m);
    }

    [Fact]
    public void SetupScrap_WithoutGoodParts_CountsEveryRunner() =>
        CalcScrap(new SetupScrap(Parts: 8, Cycles: 2, Good: 0), auto: 0).FactGrams.Should().Be(8 * 10m + 2 * 5m);

    [Fact]
    public void SetupScrap_FewerCyclesThanShots_AddsNoNegativeRunner() =>
        // Неполные гнёзда после пересчёта: ⌈11 / 4⌉ = 3 смыкания на 2 цикла.
        CalcScrap(new SetupScrap(Parts: 0, Cycles: 2, Good: 11)).FactGrams.Should().Be(11 * 10m + 3 * 5m);

    [Fact]
    public void MissingActualWeight_FallsBackToTaskWeight() =>
        Calc(auto: 4, good: null, defect: null, actualWeight: null).FactGrams.Should().Be(400m);
}
