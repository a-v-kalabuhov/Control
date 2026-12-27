using Control.Core.DTOs.ShiftStaffing;

namespace Control.DemoTools.Planning;

/// <summary>Порядок значений — порядок выполнения действий с одинаковым временем.</summary>
public enum DemoActionKind { SetLead = 0, Materialize = 1, Finish = 2, Assign = 3, SaveDraft = 4, Close = 5 }

/// <summary>Действие утилиты: в момент AtUtc от имени Caller. Для SetLead старший — Caller.UserId.</summary>
public sealed record DemoAction(
    DateTime AtUtc, DemoActionKind Kind, ShiftSlot Slot, StaffingCaller Caller, StaffingOp? Staffing = null);

public sealed record DemoPlanInput(
    CrewCalendarResult Calendar,
    DateTime T0Utc,
    string ManagerId,
    IReadOnlyDictionary<int, string> DefaultLeadByPosition,
    IReadOnlyDictionary<int, IReadOnlyList<string>> OperatorsByPosition,
    IReadOnlyList<Guid> ImmIds,
    int PastSubstitutions = 3,
    int FutureSubstitutions = 2,
    int Seed = 51,
    Guid? PairImmId = null);

/// <summary>
/// Общий список действий по всем сменам от начала истории до текущей, отсортированный по времени:
/// часы утилиты никогда не идут назад (состав смены N+1 назначается раньше, чем закрывается смена N).
/// Pending (последняя завершённая, бригада shiftlead) — только состав; текущая — состав с парой;
/// ближайшая смена shiftlead — без действий; подмены менеджером не попадают на эти три смены.
/// </summary>
public static class DemoActionPlanner
{
    public static readonly TimeSpan MaterializeLead = TimeSpan.FromMinutes(40);
    public static readonly TimeSpan FutureSubstitutionGap = TimeSpan.FromDays(3);

    public static IReadOnlyList<DemoAction> Build(DemoPlanInput input)
    {
        var random = new Random(input.Seed);
        var cal = input.Calendar;
        var t0 = input.T0Utc;
        var manager = new StaffingCaller(input.ManagerId, IsShiftLead: false, IsManagerOrAdmin: true);
        var acted = cal.Slots.Where(s => s.StartAtUtc <= t0).ToList();
        var actions = new List<DemoAction>();

        var pastSubstitutions = Pick(
            acted.Where(s => s != cal.Pending && s != cal.Current).ToList(), input.PastSubstitutions);
        foreach (var slot in pastSubstitutions)
            actions.Add(new DemoAction(
                slot.StartAtUtc - TimeSpan.FromDays(random.Next(1, 4)), DemoActionKind.SetLead, slot, manager));

        var futureSubstitutions = Pick(
            cal.Slots.Where(s => s.StartAtUtc >= t0 + FutureSubstitutionGap).ToList(), input.FutureSubstitutions);
        foreach (var slot in futureSubstitutions)
            actions.Add(new DemoAction(t0, DemoActionKind.SetLead, slot, manager));

        foreach (var day in acted.GroupBy(s => s.Date))
        {
            var at = day.Min(s => s.StartAtUtc) - MaterializeLead;
            foreach (var slot in day.OrderBy(s => s.Position))
                actions.Add(new DemoAction(at, DemoActionKind.Materialize, slot, manager));
        }

        var substituted = pastSubstitutions.ToHashSet();
        foreach (var slot in acted)
        {
            var caller = substituted.Contains(slot)
                ? manager
                : new StaffingCaller(Lead(input, slot.Position), IsShiftLead: true, IsManagerOrAdmin: false);
            var mode = slot == cal.Current ? StaffingMode.Current
                : slot == cal.Pending ? StaffingMode.Pending
                : StaffingMode.Regular;

            foreach (var op in StaffingScenarioBuilder.Build(
                         slot, input.ImmIds, Operators(input, slot.Position), mode, random, input.PairImmId))
            {
                var kind = op.Kind == StaffingOpKind.Assign ? DemoActionKind.Assign : DemoActionKind.Finish;
                actions.Add(new DemoAction(op.AtUtc, kind, slot, caller, op));
            }

            if (mode != StaffingMode.Regular)
                continue;
            var draftAt = slot.EndAtUtc + TimeSpan.FromMinutes(random.Next(10, 41));
            actions.Add(new DemoAction(draftAt, DemoActionKind.SaveDraft, slot, caller));
            actions.Add(new DemoAction(draftAt + TimeSpan.FromMinutes(random.Next(1, 4)), DemoActionKind.Close, slot, caller));
        }

        var ordered = actions
            .Select((action, index) => (action, index))
            .OrderBy(x => x.action.AtUtc).ThenBy(x => x.action.Kind).ThenBy(x => x.index)
            .Select(x => x.action)
            .ToList();
        var late = ordered.FirstOrDefault(a => a.AtUtc > t0);
        if (late != null)
            throw new InvalidOperationException(
                $"Действие {late.Kind} смены {late.Slot.Date:yyyy-MM-dd} поз. {late.Slot.Position} позже t0: {late.AtUtc:u}");
        return ordered;
    }

    private static List<ShiftSlot> Pick(IReadOnlyList<ShiftSlot> slots, int count)
    {
        if (count <= 0 || slots.Count == 0)
            return [];
        return Enumerable.Range(1, count)
            .Select(k => slots[(int)((long)slots.Count * k / (count + 1))])
            .Distinct()
            .ToList();
    }

    private static string Lead(DemoPlanInput input, int position) =>
        input.DefaultLeadByPosition.TryGetValue(position, out var lead)
            ? lead
            : throw new InvalidOperationException($"Нет старшего по умолчанию для позиции {position}");

    private static IReadOnlyList<string> Operators(DemoPlanInput input, int position) =>
        input.OperatorsByPosition.TryGetValue(position, out var operators)
            ? operators
            : throw new InvalidOperationException($"Нет литейщиков бригады позиции {position}");
}
