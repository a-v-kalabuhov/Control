using FluentAssertions;
using Wintime.Control.DemoTools.Planning;
using static Wintime.Control.Tests.Unit.DemoTools.DemoTestData;

namespace Wintime.Control.Tests.Unit.DemoTools;

public class DemoActionPlannerTests
{
    private const string Manager = "manager-id";
    private const string ShiftLead = "shiftlead-id";
    private const string SecondLead = "second-lead-id";

    private static readonly IReadOnlyList<Guid> Imms =
        Enumerable.Range(1, 6).Select(i => new Guid($"b3000000-0000-0000-0000-0000000000{i:D2}")).ToList();

    public static IEnumerable<object[]> T0s() =>
    [
        [Utc(2026, 12, 10, 9, 0)],    // день
        [Utc(2026, 12, 10, 20, 0)],   // ночь
        [Utc(2026, 12, 10, 5, 1)],    // минута после начала дня
        [Utc(2026, 12, 10, 16, 59)]   // минута до конца дня
    ];

    private static DemoPlanInput Input(DateTime t0)
    {
        var calendar = CrewCalendar.Build(Shifts(), HistoryStart, t0);
        var a = calendar.ShiftLeadCrewPosition;
        var b = 3 - a;
        return new DemoPlanInput(
            calendar, t0, Manager,
            new Dictionary<int, string> { [a] = ShiftLead, [b] = SecondLead },
            new Dictionary<int, IReadOnlyList<string>> { [a] = ["a1", "a2", "a3"], [b] = ["b1", "b2", "b3"] },
            Imms);
    }

    [Theory]
    [MemberData(nameof(T0s))]
    public void Build_ActionsAreSortedAndNotAfterT0(DateTime t0)
    {
        var actions = DemoActionPlanner.Build(Input(t0));

        actions.Should().NotBeEmpty();
        actions.Select(a => a.AtUtc).Should().BeInAscendingOrder();
        actions.Should().OnlyContain(a => a.AtUtc <= t0 && a.AtUtc.Kind == DateTimeKind.Utc);
    }

    [Theory]
    [MemberData(nameof(T0s))]
    public void Build_MaterializesEachDateBeforeItsFirstAssignment(DateTime t0)
    {
        var actions = DemoActionPlanner.Build(Input(t0));

        foreach (var date in actions.Where(a => a.Kind == DemoActionKind.Assign).Select(a => a.Slot.Date).Distinct())
        {
            var materialize = actions.First(a => a.Kind == DemoActionKind.Materialize && a.Slot.Date == date);
            var firstAssign = actions.First(a => a.Kind == DemoActionKind.Assign && a.Slot.Date == date);
            materialize.AtUtc.Should().BeBefore(firstAssign.AtUtc);
        }
    }

    [Theory]
    [MemberData(nameof(T0s))]
    public void Build_SpecialShiftsFollowRules(DateTime t0)
    {
        var input = Input(t0);
        var cal = input.Calendar;

        var actions = DemoActionPlanner.Build(input);

        actions.Should().NotContain(a => a.Slot == cal.NearestShiftLead);
        actions.Where(a => a.Kind == DemoActionKind.SetLead).Should()
            .NotContain(a => a.Slot == cal.Pending || a.Slot == cal.Current);
        foreach (var special in new[] { cal.Pending, cal.Current })
        {
            actions.Should().Contain(a => a.Slot == special && a.Kind == DemoActionKind.Assign);
            actions.Should().NotContain(a => a.Slot == special
                && (a.Kind == DemoActionKind.SaveDraft || a.Kind == DemoActionKind.Close));
        }
        actions.Where(a => a.Slot == cal.Pending && a.Kind == DemoActionKind.Assign)
            .Should().OnlyContain(a => a.Caller.UserId == ShiftLead && a.Caller.IsShiftLead);
    }

    [Theory]
    [MemberData(nameof(T0s))]
    public void Build_EveryOtherPastShiftIsDraftedThenClosedByItsLead(DateTime t0)
    {
        var input = Input(t0);
        var cal = input.Calendar;
        var actions = DemoActionPlanner.Build(input);
        var substituted = actions.Where(a => a.Kind == DemoActionKind.SetLead && a.Slot.StartAtUtc <= t0)
            .Select(a => a.Slot).ToHashSet();

        foreach (var slot in cal.Slots.Where(s => s.EndAtUtc <= t0 && s != cal.Pending))
        {
            var draft = actions.Single(a => a.Slot == slot && a.Kind == DemoActionKind.SaveDraft);
            var close = actions.Single(a => a.Slot == slot && a.Kind == DemoActionKind.Close);
            draft.AtUtc.Should().BeOnOrAfter(slot.EndAtUtc.AddMinutes(10));
            close.AtUtc.Should().BeAfter(draft.AtUtc);
            var expected = substituted.Contains(slot) ? Manager : input.DefaultLeadByPosition[slot.Position];
            close.Caller.UserId.Should().Be(expected);
            close.Caller.IsManagerOrAdmin.Should().Be(substituted.Contains(slot));
            close.Caller.IsShiftLead.Should().Be(!substituted.Contains(slot));
        }
    }

    [Fact]
    public void Build_SubstitutesThreePastAndTwoFutureShifts()
    {
        var t0 = Utc(2026, 12, 10, 9, 0);
        var actions = DemoActionPlanner.Build(Input(t0));

        var setLeads = actions.Where(a => a.Kind == DemoActionKind.SetLead).ToList();

        setLeads.Should().OnlyContain(a => a.Caller.UserId == Manager && a.Caller.IsManagerOrAdmin);
        setLeads.Count(a => a.Slot.StartAtUtc <= t0).Should().Be(3);
        var future = setLeads.Where(a => a.Slot.StartAtUtc > t0).ToList();
        future.Should().HaveCount(2);
        future.Should().OnlyContain(a => a.AtUtc == t0 && a.Slot.StartAtUtc >= t0.AddDays(3));
        setLeads.Where(a => a.Slot.StartAtUtc <= t0).Should().OnlyContain(a =>
            a.Slot.StartAtUtc - a.AtUtc >= TimeSpan.FromDays(1) && a.Slot.StartAtUtc - a.AtUtc <= TimeSpan.FromDays(3));
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        var t0 = Utc(2026, 12, 10, 9, 0);

        DemoActionPlanner.Build(Input(t0)).Should().Equal(DemoActionPlanner.Build(Input(t0)));
    }
}
