using FluentAssertions;
using Control.Core.Entities;
using Control.Core.Exceptions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class SetupRunTests
{
    private static readonly DateTime T0 = new(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc);

    private static ImmCycle Cycle(int minute, int? setupGood = 0, bool successful = true, bool closed = true) => new()
    {
        Cavities = 4,
        SetupGoodQuantity = setupGood,
        IsSuccessful = successful,
        StartTime = T0.AddMinutes(minute - 1),
        EndTime = closed ? T0.AddMinutes(minute) : null
    };

    [Fact]
    public void DistributeGood_fills_from_latest_cycles()
    {
        var cycles = new[] { Cycle(3), Cycle(1), Cycle(5), Cycle(2), Cycle(4) };

        SetupRun.DistributeGood(cycles, 11);

        cycles.OrderBy(c => c.EndTime).Select(c => c.SetupGoodQuantity)
            .Should().Equal(0, 0, 3, 4, 4);
    }

    [Fact]
    public void DistributeGood_skips_unsuccessful_cycles()
    {
        var first = Cycle(1);
        var second = Cycle(2);
        var alarm = Cycle(3, setupGood: 4, successful: false);

        SetupRun.DistributeGood(new[] { first, second, alarm }, 6);

        alarm.SetupGoodQuantity.Should().Be(0);
        second.SetupGoodQuantity.Should().Be(4);
        first.SetupGoodQuantity.Should().Be(2);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(9)]
    public void DistributeGood_rejects_out_of_range(int good)
    {
        var cycles = new[] { Cycle(1), Cycle(2) };

        var act = () => SetupRun.DistributeGood(cycles, good);

        act.Should().Throw<DomainException>();
        cycles.Should().OnlyContain(c => c.SetupGoodQuantity == 0);
    }

    [Fact]
    public void DefectQuantity_excludes_current_setup()
    {
        var cycles = new[]
        {
            Cycle(1, setupGood: 1),                        // прошлая наладка: брак 3
            Cycle(10, setupGood: 0),                       // текущая наладка: брак 4
            Cycle(2, setupGood: 0, closed: false),         // открытый
            Cycle(3, setupGood: 0, successful: false),     // аварийный
            Cycle(4, setupGood: null)                      // производственный
        };

        SetupRun.DefectQuantity(cycles, T0.AddMinutes(10)).Should().Be(3);
        SetupRun.DefectQuantity(cycles, null).Should().Be(7);
    }

    [Fact]
    public void Quantity_without_mold_and_cavities_is_zero()
    {
        var cycle = new ImmCycle { Cavities = 0 };

        CycleOutput.Parts(cycle).Should().Be(0);
        CycleOutput.QuantityQuery.Compile()(cycle).Should().Be(0);
    }
}
