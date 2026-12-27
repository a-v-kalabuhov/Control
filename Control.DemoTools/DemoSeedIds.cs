namespace Control.DemoTools;

/// <summary>
/// Контракт с deploy/demo/seed/seed_demo.sql: логины демо-аккаунтов API и фиксированные Id сотрудников сида.
/// Бригада shiftlead — демо shiftlead + демо adjuster + литейщики 011–013; вторая — старший 001,
/// наладчик 002, литейщики 021–023.
/// </summary>
public static class DemoSeedIds
{
    public const string ManagerLogin = "manager";
    public const string ShiftLeadLogin = "shiftlead";
    public const string AdjusterLogin = "adjuster";

    public const string SecondCrewLeadId = "f3000000-0000-0000-0000-000000000001";
    public const string SecondCrewAdjusterId = "f3000000-0000-0000-0000-000000000002";

    /// <summary>ТПА-04: пара литейщиков текущей и незакрытой смен. Назначение литейщиков на нём не показывают.</summary>
    public static readonly Guid PairImmId = new("b3000000-0000-0000-0000-000000000004");

    public static readonly IReadOnlyList<string> ShiftLeadCrewOperatorIds =
    [
        "f3000000-0000-0000-0000-000000000011",
        "f3000000-0000-0000-0000-000000000012",
        "f3000000-0000-0000-0000-000000000013"
    ];

    public static readonly IReadOnlyList<string> SecondCrewOperatorIds =
    [
        "f3000000-0000-0000-0000-000000000021",
        "f3000000-0000-0000-0000-000000000022",
        "f3000000-0000-0000-0000-000000000023"
    ];
}
