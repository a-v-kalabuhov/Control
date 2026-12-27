namespace Control.Core.Policies;

/// <summary>Назначение литейщика на ТПА вместе с окном его смены.</summary>
public sealed record OperatorAssignmentPeriod(
    string OperatorId, string FullName, DateTime AssignedAt, DateTime? UnassignedAt,
    DateTime ShiftStartUtc, DateTime ShiftEndUtc);

/// <summary>Литейщики, работавшие на ТПА во время простоя.</summary>
public static class DowntimeOperators
{
    /// <summary>
    /// ФИО всех, чей интервал работы пересекается с [fromUtc, toUtc), — по началу назначения, затем по ФИО;
    /// каждый человек один раз. Назначения передаются для одного ТПА.
    /// </summary>
    public static IReadOnlyList<string> Names(
        IEnumerable<OperatorAssignmentPeriod> assignments, DateTime fromUtc, DateTime toUtc) =>
        assignments
            .Select(a => (Assignment: a, Work: OperatorWorkIntervalPolicy.Resolve(
                a.AssignedAt, a.UnassignedAt, a.ShiftStartUtc, a.ShiftEndUtc)))
            .Where(x => !x.Work.IsEmpty && x.Work.WorkStart < toUtc && x.Work.WorkEnd > fromUtc)
            .OrderBy(x => x.Work.WorkStart)
            .ThenBy(x => x.Assignment.FullName)
            .DistinctBy(x => x.Assignment.OperatorId)
            .Select(x => x.Assignment.FullName)
            .ToList();
}
