using Control.Core.Policies;
using FluentAssertions;

namespace Control.Tests.Unit.Policies;

public class DowntimeAllocationTests
{
    private static readonly DateTime Day = new(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double hours) => Day.AddHours(hours);
    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);
    private static DowntimeRecord Rec(int n, double from, double? to, bool reason) =>
        new(Id(n), At(from), to is { } t ? At(t) : null, reason);

    private static IReadOnlyDictionary<Guid, long> CountedSeconds(
        IReadOnlyCollection<DowntimeRecord> records, DateTime from, DateTime to) =>
        DowntimeAllocation.CountedSeconds(records, from, to);

    [Fact]
    public void ControlExample_FromSpec()
    {
        var result = CountedSeconds(
        [
            Rec(1, -2, 4, false),
            Rec(2, 3, 5, true),
            Rec(3, 3.5, 4.5, true),
            new(Id(4), At(3).AddMinutes(10), At(3).AddMinutes(20), false),
        ], Day, Day.AddDays(1));

        result.Should().BeEquivalentTo(new Dictionary<Guid, long> { [Id(1)] = 10800, [Id(2)] = 3600, [Id(3)] = 3600 });
    }

    [Fact]
    public void OpenRecord_LastsToWindowEnd() =>
        CountedSeconds([Rec(1, 20, null, false)], Day, At(23))[Id(1)].Should().Be(10800);

    [Fact]
    public void RecordWiderThanWindow_IsClipped() =>
        CountedSeconds([Rec(1, -5, 30, true)], Day, At(24))[Id(1)].Should().Be(86400);

    [Fact]
    public void SameStart_GreaterIdWins()
    {
        var a = Rec(1, 1, 3, true);
        var b = Rec(2, 1, 2, true);

        foreach (var order in new[] { new[] { a, b }, new[] { b, a } })
            CountedSeconds(order, Day, At(24))
                .Should().BeEquivalentTo(new Dictionary<Guid, long> { [Id(1)] = 3600, [Id(2)] = 3600 });
    }

    [Fact]
    public void LaterStartIsByRealStart_NotClipped() =>
        CountedSeconds([Rec(9, -3, 2, true), Rec(1, -1, 2, true)], Day, At(24)).Keys.Should().Equal(Id(1));

    [Fact]
    public void FractionsRoundFromWindowStart()
    {
        var result = CountedSeconds(
        [
            new(Id(1), Day, Day.AddSeconds(10.6), false),
            new(Id(2), Day.AddSeconds(10.6), Day.AddSeconds(20), false),
        ], Day, At(1));

        result.Should().BeEquivalentTo(new Dictionary<Guid, long> { [Id(1)] = 10, [Id(2)] = 10 });
    }

    [Fact]
    public void EmptyWindowOrInvertedRecord_GivesNothing()
    {
        CountedSeconds([Rec(1, 1, 2, true)], At(3), At(3)).Should().BeEmpty();
        CountedSeconds([Rec(1, 1, 2, true)], At(3), At(0)).Should().BeEmpty();
        CountedSeconds([Rec(1, 2, 1, true)], Day, At(24)).Should().BeEmpty();
    }

    [Fact]
    public void LongPeriod_DoesNotOverflow()
    {
        var from = Day;
        var to = Day.AddYears(80);

        CountedSeconds([new(Id(1), from, to, false)], from, to)[Id(1)]
            .Should().Be((long)(to - from).TotalSeconds);
    }

    [Fact]
    public void TotalEqualsUnionLength()
    {
        var random = new Random(16);
        var to = At(24);
        for (var set = 0; set < 200; set++)
        {
            var records = Enumerable.Range(1, 12).Select(n =>
            {
                var start = Day.AddSeconds(random.Next(-3 * 3600, 27 * 3600));
                DateTime? end = random.Next(5) == 0
                    ? null
                    : start.AddSeconds(random.Next(0, (int)(At(27) - start).TotalSeconds + 1));
                return new DowntimeRecord(Id(n), start, end, random.Next(2) == 0);
            }).ToList();

            long union = 0;
            var covered = Day;
            foreach (var (start, end) in records
                .Select(r => (Start: r.Start < Day ? Day : r.Start, End: r.End is { } e && e < to ? e : to))
                .OrderBy(r => r.Start))
            {
                var uncovered = start > covered ? start : covered;
                if (end <= uncovered)
                    continue;
                union += (long)(end - uncovered).TotalSeconds;
                covered = end;
            }

            CountedSeconds(records, Day, to).Values.Sum().Should().Be(union, "набор №{0}", set);
        }
    }
}
