namespace Wintime.Control.DemoTools.Planning;

public enum StaffingMode { Regular, Pending, Current }

/// <summary>Порядок значений важен: при равном времени снятие выполняется раньше назначения.</summary>
public enum StaffingOpKind { Unassign = 0, Assign = 1 }

/// <summary>
/// Операция состава смены. Assign с AssignedAt/UnassignedAt = null — границы по умолчанию (вся смена).
/// Unassign снимает открытое назначение (ImmId, OperatorId) этой смены с явной границей UnassignedAt.
/// </summary>
public sealed record StaffingOp(
    StaffingOpKind Kind, DateTime AtUtc, Guid ImmId, string OperatorId,
    DateTime? AssignedAt, DateTime? UnassignedAt);

/// <summary>
/// Состав смены: каждый ТПА закрыт литейщиком на всю смену (orphan-выпуска нет), сверх этого —
/// редкая пересменка без разрыва или второй литейщик на интервал (слоты 1/2, деление ⌈Q/2⌉/⌊Q/2⌋).
/// В pending и текущей сменах пара есть всегда. Не больше двух литейщиков на ТПА одновременно.
/// </summary>
public static class StaffingScenarioBuilder
{
    public static readonly TimeSpan BaseLead = TimeSpan.FromMinutes(30);

    private enum Special { None, Handover, Pair }

    public static IReadOnlyList<StaffingOp> Build(
        ShiftSlot slot, IReadOnlyList<Guid> immIds, IReadOnlyList<string> operatorIds,
        StaffingMode mode, Random random)
    {
        if (immIds.Count == 0)
            throw new InvalidOperationException("Нет активных ТПА для состава смены");
        if (operatorIds.Count < 2)
            throw new InvalidOperationException("Для пар и пересменок в бригаде нужно минимум два литейщика");

        var perOperator = (immIds.Count + operatorIds.Count - 1) / operatorIds.Count;
        var baseAt = slot.StartAtUtc - BaseLead;
        var ops = immIds
            .Select((imm, i) => new StaffingOp(StaffingOpKind.Assign, baseAt, imm, operatorIds[i / perOperator], null, null))
            .ToList();

        var special = mode == StaffingMode.Regular
            ? (random.Next(4) == 0 ? (random.Next(2) == 0 ? Special.Handover : Special.Pair) : Special.None)
            : Special.Pair;
        if (special == Special.None)
            return ops;

        var index = random.Next(immIds.Count);
        var immId = immIds[index];
        var ownerIndex = index / perOperator;
        var other = operatorIds[(ownerIndex + 1) % operatorIds.Count];
        var shiftMinutes = (int)(slot.EndAtUtc - slot.StartAtUtc).TotalMinutes;

        if (mode == StaffingMode.Current)
        {
            // Текущая смена: пара на всю смену, назначена вместе с базой (действие не позже t0)
            ops.Add(new StaffingOp(StaffingOpKind.Assign, baseAt, immId, other, null, null));
            return ops;
        }

        if (special == Special.Handover)
        {
            var at = slot.StartAtUtc.AddMinutes(random.Next(120, shiftMinutes - 120));
            ops.Add(new StaffingOp(StaffingOpKind.Unassign, at, immId, operatorIds[ownerIndex], null, at));
            ops.Add(new StaffingOp(StaffingOpKind.Assign, at, immId, other, at, null));
            return ops;
        }

        var from = slot.StartAtUtc.AddMinutes(random.Next(60, shiftMinutes / 2));
        var to = from.AddMinutes(random.Next(90, 241));
        var latest = slot.EndAtUtc.AddMinutes(-30);
        if (to > latest) to = latest;
        ops.Add(new StaffingOp(StaffingOpKind.Assign, from, immId, other, from, to));
        return ops;
    }
}
