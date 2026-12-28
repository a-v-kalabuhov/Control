using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Report;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Отчёт «Анализ простоев» (BL-16): часы берутся из журнала простоев. Сводка и детали строятся из одного
/// расчёта, поэтому при одном asOf сходятся. В БД ничего не пишет.
/// </summary>
public class DowntimeReportService : IDowntimeReportService
{
    private readonly ControlDbContext _context;
    private readonly IFactoryClock _clock;

    public DowntimeReportService(ControlDbContext context, IFactoryClock clock)
    {
        _context = context;
        _clock = clock;
    }

    /// <summary>Простой, которому досталась хотя бы секунда окна.</summary>
    private sealed record Counted(
        Guid Id, Guid ImmId, string ImmName, bool IsActive, Guid? ReasonId, string? ReasonName,
        DateTime StartTime, DateTime? EndTime, long Seconds);

    /// <summary>Результат расчёта по всем причинам за окно [Start, End).</summary>
    private sealed record Calculation(
        DateTime Start, DateTime End, DateTime AsOf, TimeZoneInfo TimeZone, IReadOnlyList<Counted> Items);

    public async Task<DowntimeReportDto> GetSummaryAsync(DowntimeReportFilter filter, CancellationToken ct = default)
    {
        var calculation = await CalculateAsync(filter, null, ct);
        return BuildSummary(filter, calculation);
    }

    public async Task<DowntimeReportExport> GetExportAsync(DowntimeReportFilter filter, CancellationToken ct = default)
    {
        var calculation = await CalculateAsync(filter, null, ct);
        var summary = BuildSummary(filter, calculation);
        // Назначения загружаются один раз на все причины.
        var assignments = await LoadAssignmentsAsync(ImmIds(calculation.Items), calculation.Start, calculation.End, ct);
        var details = summary.Reasons
            .Select(r => BuildDetails(r.ReasonId, assignments, calculation))
            .ToList();
        return new DowntimeReportExport(summary, details, calculation.TimeZone, await OperatorsLabelAsync(filter, ct));
    }

    public async Task<IReadOnlyList<DowntimeReportOperatorDto>> GetOperatorsAsync(CancellationToken ct = default) =>
        await _context.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Operator
                        || _context.ShiftImmOperatorAssignments.Any(a => a.OperatorId == u.Id))
            .OrderByDescending(u => u.IsActive)
            .ThenBy(u => u.FullName)
            .ThenBy(u => u.Id)
            .Select(u => new DowntimeReportOperatorDto { Id = u.Id, FullName = u.FullName, IsActive = u.IsActive })
            .ToListAsync(ct);

    private async Task<string?> OperatorsLabelAsync(DowntimeReportFilter filter, CancellationToken ct)
    {
        if (!filter.ByOperator)
            return null;

        var ids = filter.OperatorIds ?? [];
        var names = await _context.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .OrderBy(u => u.FullName)
            .Select(u => u.FullName)
            .ToListAsync(ct);
        if (filter.WithoutOperator)
            names.Add("Не назначен");
        return string.Join(", ", names);
    }

    private static DowntimeReportDto BuildSummary(DowntimeReportFilter filter, Calculation calculation)
    {
        var reasons = calculation.Items
            .GroupBy(x => x.ReasonId)
            .Select(g => new DowntimeReportReasonDto
            {
                ReasonId = g.Key,
                ReasonName = g.First().ReasonName,
                Seconds = g.Sum(x => x.Seconds),
                EventCount = g.Count()
            })
            .OrderBy(r => r.ReasonId == null)
            .ThenByDescending(r => r.Seconds)
            .ThenBy(r => r.ReasonName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.ReasonId)
            .ToList();

        return new DowntimeReportDto
        {
            DateFrom = DateTime.SpecifyKind(filter.DateFrom.Date, DateTimeKind.Utc),
            DateTo = DateTime.SpecifyKind(filter.DateTo.Date, DateTimeKind.Utc),
            AsOf = calculation.AsOf,
            Seconds = reasons.Sum(r => r.Seconds),
            EventCount = reasons.Sum(r => r.EventCount),
            Reasons = reasons
        };
    }

    public async Task<DowntimeReportDetailsDto> GetDetailsAsync(DowntimeReportFilter filter, DateTime asOf,
        Guid? reasonId, CancellationToken ct = default)
    {
        var calculation = await CalculateAsync(filter, asOf, ct);

        var selected = calculation.Items.Where(x => x.ReasonId == reasonId).ToList();
        var assignments = await LoadAssignmentsAsync(ImmIds(selected), calculation.Start, calculation.End, ct);
        return BuildDetails(reasonId, assignments, calculation);
    }

    private static DowntimeReportDetailsDto BuildDetails(Guid? reasonId,
        ILookup<Guid, OperatorAssignmentPeriod> assignments, Calculation calculation)
    {
        // Отбор по причине — после расчёта: пересечения делятся между всеми простоями ТПА.
        var selected = calculation.Items.Where(x => x.ReasonId == reasonId);

        var imms = selected
            .GroupBy(x => x.ImmId)
            .Select(g => new DowntimeReportImmDto
            {
                ImmId = g.Key,
                ImmName = g.First().ImmName,
                IsActive = g.First().IsActive,
                Seconds = g.Sum(x => x.Seconds),
                EventCount = g.Count(),
                Events = g
                    .OrderBy(x => x.StartTime)
                    .ThenBy(x => x.Id)
                    .Select(x => ToEventDto(x, assignments[g.Key], calculation))
                    .ToList()
            })
            .OrderByDescending(i => i.Seconds)
            .ThenBy(i => i.ImmName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new DowntimeReportDetailsDto
        {
            ReasonId = reasonId,
            Seconds = imms.Sum(i => i.Seconds),
            EventCount = imms.Sum(i => i.EventCount),
            Imms = imms
        };
    }

    private static DowntimeReportEventDto ToEventDto(Counted item,
        IEnumerable<OperatorAssignmentPeriod> assignments, Calculation calculation)
    {
        // Литейщики — за всю часть простоя внутри окна, даже перекрытую другими записями.
        var from = item.StartTime > calculation.Start ? item.StartTime : calculation.Start;
        var to = item.EndTime is { } end && end < calculation.End ? end : calculation.End;
        return new DowntimeReportEventDto
        {
            Id = item.Id,
            StartTime = item.StartTime,
            EndTime = item.EndTime,
            Seconds = item.Seconds,
            Operators = DowntimeOperators.Names(assignments, from, to).ToList()
        };
    }

    /// <param name="requestedAsOf">null — расчёт на текущий момент.</param>
    private async Task<Calculation> CalculateAsync(DowntimeReportFilter filter, DateTime? requestedAsOf,
        CancellationToken ct)
    {
        if (filter.DateFrom.Date > filter.DateTo.Date)
            throw new ArgumentException("Дата начала периода позже даты окончания");

        var now = _clock.UtcNow;
        var asOf = requestedAsOf is { } requested && ToUtc(requested) < now ? ToUtc(requested) : now;
        asOf = new DateTime(asOf.Ticks - asOf.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

        var zone = (await _clock.GetScheduleAsync(ct)).TimeZone;
        var start = FactoryCalendar.DayStartUtc(filter.DateFrom, zone);
        var periodEnd = FactoryCalendar.DayStartUtc(filter.DateTo.Date.AddDays(1), zone);
        var end = periodEnd < asOf ? periodEnd : asOf;
        if (end <= start)
            return new Calculation(start, end, asOf, zone, []);

        var imms = await _context.Imms.AsNoTracking()
            .ForReport(filter.Archive, filter.ImmIds)
            .Select(i => new { i.Id, i.Name, i.IsActive })
            .ToDictionaryAsync(i => i.Id, ct);
        var immIds = imms.Keys.ToList();

        var records = await _context.Events.AsNoTracking()
            .Where(e => immIds.Contains(e.ImmId) && e.EventType == EventType.Downtime
                        && e.StartTime < end && (e.EndTime == null || e.EndTime > start))
            .Select(e => new
            {
                e.Id, e.ImmId, e.StartTime, e.EndTime, e.ReasonId,
                ReasonName = e.Reason != null ? e.Reason.Name : null
            })
            .ToListAsync(ct);

        // Отбор по литейщикам — после деления пересечений, как и отбор по причине.
        var assignments = filter.ByOperator
            ? await LoadAssignmentsAsync(records.Select(r => r.ImmId).Distinct().ToList(), start, end, ct)
            : null;
        var operatorIds = (filter.OperatorIds ?? []).ToHashSet();

        var items = new List<Counted>(records.Count);
        foreach (var immRecords in records.GroupBy(r => r.ImmId))
        {
            var imm = imms[immRecords.Key];
            var journal = immRecords
                .Select(r => new DowntimeRecord(r.Id, r.StartTime, r.EndTime, r.ReasonId != null)).ToList();
            var seconds = assignments == null
                ? DowntimeAllocation.CountedSeconds(journal, start, end)
                : DowntimeOperatorFilter.CountedSeconds(
                    DowntimeAllocation.Segments(journal, start, end),
                    DowntimeOperatorFilter.Intervals(
                        assignments[immRecords.Key], operatorIds, filter.WithoutOperator, start, end),
                    start);

            foreach (var r in immRecords)
            {
                if (seconds.TryGetValue(r.Id, out var counted))
                    items.Add(new Counted(r.Id, r.ImmId, imm.Name, imm.IsActive, r.ReasonId, r.ReasonName,
                        r.StartTime, r.EndTime, counted));
            }
        }

        return new Calculation(start, end, asOf, zone, items);
    }

    private static List<Guid> ImmIds(IEnumerable<Counted> items) => items.Select(x => x.ImmId).Distinct().ToList();

    private async Task<ILookup<Guid, OperatorAssignmentPeriod>> LoadAssignmentsAsync(
        List<Guid> immIds, DateTime start, DateTime end, CancellationToken ct)
    {
        if (immIds.Count == 0)
            return Enumerable.Empty<OperatorAssignmentPeriod>().ToLookup(_ => Guid.Empty);

        var rows = await _context.ShiftImmOperatorAssignments.AsNoTracking()
            .Where(a => immIds.Contains(a.ImmId)
                        && a.ShiftPlanItem.StartAtUtc < end && a.ShiftPlanItem.EndAtUtc > start)
            .Select(a => new
            {
                a.ImmId, a.OperatorId, a.Operator.FullName, a.AssignedAt, a.UnassignedAt,
                a.ShiftPlanItem.StartAtUtc, a.ShiftPlanItem.EndAtUtc
            })
            .ToListAsync(ct);

        return rows.ToLookup(r => r.ImmId, r => new OperatorAssignmentPeriod(
            r.OperatorId, r.FullName, r.AssignedAt, r.UnassignedAt, r.StartAtUtc, r.EndAtUtc));
    }

    // Из query string дата с поясом приходит как Utc, без пояса — Unspecified: считаем её UTC.
    private static DateTime ToUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
