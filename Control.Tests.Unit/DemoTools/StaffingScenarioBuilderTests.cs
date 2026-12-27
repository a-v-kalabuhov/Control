using FluentAssertions;
using Control.DemoTools.Planning;

namespace Control.Tests.Unit.DemoTools;

public class StaffingScenarioBuilderTests
{
    private static readonly ShiftSlot Slot = new(new DateOnly(2026, 12, 9), 1,
        new DateTime(2026, 12, 9, 5, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 9, 17, 0, 0, DateTimeKind.Utc));

    private static readonly IReadOnlyList<Guid> SixImms =
        Enumerable.Range(1, 6).Select(i => new Guid($"b3000000-0000-0000-0000-0000000000{i:D2}")).ToList();

    private static readonly IReadOnlyList<string> Crew = ["op-1", "op-2", "op-3"];

    private sealed record Interval(Guid Imm, string Op, DateTime From, DateTime To);

    /// <summary>Воспроизводит журнал назначений так, как его построит сервер.</summary>
    private static List<Interval> Simulate(ShiftSlot slot, IReadOnlyList<StaffingOp> ops)
    {
        var open = new Dictionary<(Guid, string), DateTime>();
        var result = new List<Interval>();
        foreach (var op in ops.OrderBy(o => o.AtUtc).ThenBy(o => o.Kind))
        {
            if (op.Kind == StaffingOpKind.Assign)
            {
                var from = op.AssignedAt ?? slot.StartAtUtc;
                if (op.UnassignedAt is { } to) result.Add(new Interval(op.ImmId, op.OperatorId, from, to));
                else open.Add((op.ImmId, op.OperatorId), from);
            }
            else
            {
                var key = (op.ImmId, op.OperatorId);
                result.Add(new Interval(op.ImmId, op.OperatorId, open[key], op.UnassignedAt!.Value));
                open.Remove(key);
            }
        }
        result.AddRange(open.Select(kv => new Interval(kv.Key.Item1, kv.Key.Item2, kv.Value, slot.EndAtUtc)));
        return result;
    }

    public static IEnumerable<object[]> Modes() =>
        new[] { StaffingMode.Regular, StaffingMode.Pending, StaffingMode.Current }.Select(m => new object[] { m });

    [Theory]
    [MemberData(nameof(Modes))]
    public void Build_CoversEveryImmForWholeShiftWithoutGaps(StaffingMode mode)
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var intervals = Simulate(Slot, StaffingScenarioBuilder.Build(Slot, SixImms, Crew, mode, new Random(seed)));

            foreach (var imm in SixImms)
            {
                var covered = Slot.StartAtUtc;
                foreach (var i in intervals.Where(i => i.Imm == imm).OrderBy(i => i.From))
                {
                    i.From.Should().BeOnOrBefore(covered, $"разрыв на ТПА {imm}, seed {seed}");
                    if (i.To > covered) covered = i.To;
                }
                covered.Should().BeOnOrAfter(Slot.EndAtUtc, $"ТПА {imm} не покрыт до конца смены, seed {seed}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Build_AtMostTwoOperatorsPerImmAndNoOverlapOfSameOperator(StaffingMode mode)
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var intervals = Simulate(Slot, StaffingScenarioBuilder.Build(Slot, SixImms, Crew, mode, new Random(seed)));

            foreach (var group in intervals.GroupBy(i => i.Imm))
                foreach (var point in group.Select(i => i.From))
                    group.Count(i => i.From <= point && point < i.To).Should().BeLessThanOrEqualTo(2);

            foreach (var group in intervals.GroupBy(i => (i.Imm, i.Op)))
                group.OrderBy(i => i.From).Zip(group.OrderBy(i => i.From).Skip(1))
                    .Should().NotContain(p => p.Second.From < p.First.To);
        }
    }

    [Theory]
    [InlineData(StaffingMode.Pending)]
    [InlineData(StaffingMode.Current)]
    public void Build_PendingAndCurrentAlwaysHavePair(StaffingMode mode)
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var intervals = Simulate(Slot, StaffingScenarioBuilder.Build(Slot, SixImms, Crew, mode, new Random(seed)));

            intervals.GroupBy(i => i.Imm).Should().Contain(g =>
                g.Any(a => g.Any(b => b.Op != a.Op && a.From < b.To && b.From < a.To)));
        }
    }

    [Theory]
    [InlineData(StaffingMode.Pending)]
    [InlineData(StaffingMode.Current)]
    public void Build_PendingAndCurrentPairIsOnlyOnPinnedImm(StaffingMode mode)
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var ops = StaffingScenarioBuilder.Build(Slot, SixImms, Crew, mode, new Random(seed), SixImms[3]);

            ops.GroupBy(o => o.ImmId).Where(g => g.Count() > 1).Select(g => g.Key).Should().Equal(SixImms[3]);
        }
    }

    [Fact]
    public void Build_CurrentUsesDefaultBoundsBeforeShiftStart()
    {
        var ops = StaffingScenarioBuilder.Build(Slot, SixImms, Crew, StaffingMode.Current, new Random(1));

        ops.Should().OnlyContain(o => o.Kind == StaffingOpKind.Assign
            && o.AssignedAt == null && o.UnassignedAt == null
            && o.AtUtc == Slot.StartAtUtc - StaffingScenarioBuilder.BaseLead);
        ops.Should().HaveCount(SixImms.Count + 1);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Build_BaseIsAssignedHalfAnHourBeforeStartAndSpecialsAreInsideShift(StaffingMode mode)
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var ops = StaffingScenarioBuilder.Build(Slot, SixImms, Crew, mode, new Random(seed));

            ops.Take(SixImms.Count).Should().OnlyContain(o =>
                o.Kind == StaffingOpKind.Assign && o.AtUtc == Slot.StartAtUtc.AddMinutes(-30)
                && o.AssignedAt == null && o.UnassignedAt == null);
            ops.Skip(SixImms.Count).Where(o => o.AtUtc != Slot.StartAtUtc.AddMinutes(-30)).Should().NotContain(o =>
                o.AtUtc <= Slot.StartAtUtc || o.AtUtc >= Slot.EndAtUtc || o.AtUtc.Kind != DateTimeKind.Utc);
        }
    }

    [Fact]
    public void Build_SameSeedGivesSameOperations()
    {
        var first = StaffingScenarioBuilder.Build(Slot, SixImms, Crew, StaffingMode.Regular, new Random(51));
        var second = StaffingScenarioBuilder.Build(Slot, SixImms, Crew, StaffingMode.Regular, new Random(51));

        second.Should().Equal(first);
    }

    [Fact]
    public void Build_TwoImmsThreeOperators_GivesEachImmItsOwnOperator()
    {
        var imms = SixImms.Take(2).ToList();

        var ops = StaffingScenarioBuilder.Build(Slot, imms, Crew, StaffingMode.Current, new Random(3));

        ops.Take(2).Select(o => o.OperatorId).Should().Equal("op-1", "op-2");
    }

    [Fact]
    public void Build_RejectsCrewOfOneOperator()
    {
        var act = () => StaffingScenarioBuilder.Build(Slot, SixImms, ["op-1"], StaffingMode.Regular, new Random(1));

        act.Should().Throw<InvalidOperationException>();
    }
}
