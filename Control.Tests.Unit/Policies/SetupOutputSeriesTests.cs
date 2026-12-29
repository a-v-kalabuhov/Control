using FluentAssertions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class SetupOutputSeriesTests
{
    private static readonly DateTime T0 = new(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Threshold = TimeSpan.FromMinutes(30);

    private static DateTime? Reached(IEnumerable<(DateTime, DateTime)> cycles, int? planned = 60) =>
        SetupOutputSeries.ReachedAt(cycles, planned, 900, Threshold);

    /// <summary>Циклы по 60 с подряд, начиная с <paramref name="start"/>.</summary>
    private static List<(DateTime Start, DateTime End)> Run(DateTime start, int count) =>
        Enumerable.Range(0, count)
            .Select(i => (start.AddSeconds(i * 60), start.AddSeconds((i + 1) * 60)))
            .ToList();

    /// <summary>Два отрезка по 15 циклов с паузой <paramref name="pauseSeconds"/> между ними.</summary>
    private static List<(DateTime Start, DateTime End)> RunWithPause(int pauseSeconds)
    {
        var cycles = Run(T0, 15);
        cycles.AddRange(Run(cycles[^1].End.AddSeconds(pauseSeconds), 15));
        return cycles;
    }

    [Fact]
    public void Thirty_cycles_without_pauses_reach_at_end_of_thirtieth() =>
        Reached(Run(T0, 30)).Should().Be(T0.AddMinutes(30));

    [Fact]
    public void Twenty_nine_cycles_do_not_reach() =>
        Reached(Run(T0, 29)).Should().BeNull();

    [Fact]
    public void Pause_at_limit_keeps_series()
    {
        // 15 мин + пауза 180 с = на 27-м цикле серии (12-м второго отрезка) набирается 30 мин.
        Reached(RunWithPause(180)).Should().Be(T0.AddMinutes(30));
    }

    [Fact]
    public void Pause_over_limit_restarts_series()
    {
        var cycles = RunWithPause(181);

        Reached(cycles).Should().BeNull();

        var restart = cycles[15].Start;
        cycles.AddRange(Run(cycles[^1].End, 15));
        Reached(cycles).Should().Be(restart.AddMinutes(30));
    }

    [Theory]
    [InlineData(20, 120, true)]
    [InlineData(20, 121, false)]
    [InlineData(null, 900, true)]
    [InlineData(null, 901, false)]
    public void Pause_limit_depends_on_planned_cycle(int? planned, int pauseSeconds, bool keeps)
    {
        Reached(RunWithPause(pauseSeconds), planned).HasValue.Should().Be(keeps);
    }

    [Fact]
    public void First_reached_series_wins_over_later_cycles()
    {
        var cycles = Run(T0, 30);
        cycles.AddRange(Run(T0.AddMinutes(90), 40));

        Reached(cycles).Should().Be(T0.AddMinutes(30));
    }

    [Fact]
    public void Single_long_cycle_reaches_at_its_end() =>
        Reached([(T0, T0.AddMinutes(31))]).Should().Be(T0.AddMinutes(31));

    [Fact]
    public void Empty_returns_null() =>
        Reached([]).Should().BeNull();

    [Fact]
    public void Order_of_input_does_not_matter()
    {
        var cycles = Run(T0, 35);
        cycles.Reverse();

        Reached(cycles).Should().Be(T0.AddMinutes(30));
    }
}
