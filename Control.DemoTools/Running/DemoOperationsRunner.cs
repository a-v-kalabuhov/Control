using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Control.Core.DTOs.ShiftClosures;
using Control.Core.DTOs.ShiftPlans;
using Control.Core.DTOs.ShiftStaffing;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.DemoTools.Planning;
using Control.DemoTools.Time;
using Control.Infrastructure.Data;

namespace Control.DemoTools.Running;

/// <summary>
/// Выполняет отсортированный список действий через настоящие сервисы смен. Для каждого действия
/// выставляет DemoTime и открывает новый DI-scope: SaveDraftAsync/CloseAsync держат tracked-сущности,
/// и за прогон они бы копились в одном DbContext. Отката нет: при сбое БД пересоздаёт reset-db.sh.
/// </summary>
public sealed class DemoOperationsRunner
{
    private readonly IServiceScopeFactory _scopes;
    private readonly DemoTime _time;
    private readonly DemoRunOptions _options;
    private readonly ILogger<DemoOperationsRunner> _logger;

    public DemoOperationsRunner(
        IServiceScopeFactory scopes, DemoTime time, DemoRunOptions options, ILogger<DemoOperationsRunner> logger)
    {
        _scopes = scopes;
        _time = time;
        _options = options;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var input = await LoadInputAsync(ct);
        var actions = DemoActionPlanner.Build(input);
        _logger.LogInformation(
            "t0 {T0:u}; смен с действиями {Shifts}, действий {Actions}; pending {PendingDate} поз. {PendingPosition}",
            input.T0Utc, input.Calendar.Slots.Count(s => s.StartAtUtc <= input.T0Utc), actions.Count,
            input.Calendar.Pending.Date, input.Calendar.Pending.Position);

        var itemIds = new Dictionary<(DateOnly Date, int Position), Guid>();
        var openAssignments = new Dictionary<(Guid ItemId, Guid ImmId, string OperatorId), Guid>();
        var defects = new DefectAllocator(await LoadTaskOutputsAsync(ct));
        var done = 0;
        foreach (var action in actions)
        {
            _time.UtcNow = action.AtUtc;
            try
            {
                await ExecuteAsync(action, itemIds, openAssignments, defects, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new DemoToolsException(
                    $"Смена {action.Slot.Date:yyyy-MM-dd} поз. {action.Slot.Position}, шаг {action.Kind} " +
                    $"в {action.AtUtc:u} от {action.Caller.UserId}: {ex.Message}", ex);
            }
            if (++done % 100 == 0)
                _logger.LogInformation("Выполнено {Done} из {Total}", done, actions.Count);
        }
        _logger.LogInformation("Выполнено {Total} действий", actions.Count);
    }

    private async Task ExecuteAsync(
        DemoAction action,
        Dictionary<(DateOnly Date, int Position), Guid> itemIds,
        Dictionary<(Guid ItemId, Guid ImmId, string OperatorId), Guid> openAssignments,
        DefectAllocator defects,
        CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var key = (action.Slot.Date, action.Slot.Position);

        switch (action.Kind)
        {
            case DemoActionKind.SetLead:
                Remember(itemIds, await sp.GetRequiredService<IShiftPlanService>().SetLeadAsync(
                    action.Slot.Date, action.Slot.Position, action.Caller.UserId, action.Caller.UserId, ct));
                break;

            case DemoActionKind.Materialize:
                Remember(itemIds, await sp.GetRequiredService<IShiftPlanService>().MaterializeAsync(
                    action.Slot.Date, action.Slot.Position, action.Caller.UserId, ct));
                break;

            case DemoActionKind.Assign:
            {
                var op = action.Staffing!;
                var itemId = itemIds[key];
                var assignment = await sp.GetRequiredService<IShiftStaffingService>().AssignAsync(
                    itemId, new AssignOperatorRequest(op.ImmId, op.OperatorId, op.AssignedAt, op.UnassignedAt),
                    action.Caller, ct);
                if (op.UnassignedAt == null)
                    openAssignments[(itemId, op.ImmId, op.OperatorId)] = assignment.Id;
                break;
            }

            case DemoActionKind.Finish:
            {
                var op = action.Staffing!;
                var itemId = itemIds[key];
                var assignmentKey = (itemId, op.ImmId, op.OperatorId);
                await sp.GetRequiredService<IShiftStaffingService>().FinishAsync(
                    openAssignments[assignmentKey], new FinishOperatorWorkRequest(op.UnassignedAt), action.Caller, ct);
                openAssignments.Remove(assignmentKey);
                break;
            }

            case DemoActionKind.SaveDraft:
            {
                var closures = sp.GetRequiredService<IShiftClosureService>();
                var itemId = itemIds[key];
                var current = await closures.GetAsync(itemId, action.Caller, ct);
                await closures.SaveDraftAsync(
                    itemId, new SaveShiftClosureDraftRequest(ManualEntryMapper.Map(current.Entries, defects.Take)), action.Caller, ct);
                break;
            }

            case DemoActionKind.Close:
                await sp.GetRequiredService<IShiftClosureService>().CloseAsync(
                    itemIds[key], new CloseShiftClosureRequest(ConfirmEarlyClose: false), action.Caller, ct);
                break;

            default:
                throw new InvalidOperationException($"Неизвестное действие {action.Kind}");
        }
    }

    private static void Remember(Dictionary<(DateOnly Date, int Position), Guid> itemIds, ShiftPlanDayDto day)
    {
        foreach (var item in day.Items.Where(i => i.Id.HasValue))
            itemIds[(day.ShiftDate, item.Position)] = item.Id!.Value;
    }

    private async Task<Dictionary<Guid, TaskOutput>> LoadTaskOutputsAsync(CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ControlDbContext>().ShiftTasks.AsNoTracking()
            .Where(t => t.DefectQuantity > 0)
            .ToDictionaryAsync(t => t.Id, t => new TaskOutput(t.ActualQuantity, t.DefectQuantity), ct);
    }

    private async Task<DemoPlanInput> LoadInputAsync(CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        if (await db.ShiftPlanDays.AnyAsync(ct) || await db.ShiftClosures.AnyAsync(ct))
            throw new DemoToolsException(
                "В БД уже есть план смен или сменные рапорты: утилита запускается один раз сразу после сида (reset-db.sh)");

        var t0 = await db.AppHeartbeat.Where(h => h.Id == 1)
                .Select(h => (DateTime?)h.LastHeartbeatAt).SingleOrDefaultAsync(ct)
            ?? throw new DemoToolsException("Нет AppHeartbeat (t0): сначала загрузите seed_demo.sql");
        var historyStart = await db.ImmStatusHistory.MinAsync(h => (DateTime?)h.ChangedAt, ct)
            ?? throw new DemoToolsException("Нет истории статусов ТПА: сначала загрузите seed_demo.sql");
        var shifts = await db.Shifts.AsNoTracking().ToListAsync(ct);
        var calendar = CrewCalendar.Build(shifts, Utc(historyStart), Utc(t0));

        var managerId = await RequireUserAsync(db, DemoSeedIds.ManagerLogin, UserRole.Manager, ct);
        var shiftLeadId = await RequireUserAsync(db, DemoSeedIds.ShiftLeadLogin, UserRole.ShiftLead, ct);
        var defaults = await db.ShiftDefaultLeads.AsNoTracking().ToDictionaryAsync(d => d.Position, d => d.ShiftLeadId, ct);
        var crewPosition = calendar.ShiftLeadCrewPosition;
        if (defaults.Count != 2 || !defaults.TryGetValue(crewPosition, out var crewLead) || crewLead != shiftLeadId)
            throw new DemoToolsException(
                $"ShiftDefaultLeads: позиция {crewPosition} (последняя завершённая к t0 смена) должна быть за shiftlead, " +
                "вторая позиция — за старшим второй бригады");
        var secondPosition = defaults.Keys.Single(p => p != crewPosition);

        var operators = new Dictionary<int, IReadOnlyList<string>>
        {
            [crewPosition] = await RequireOperatorsAsync(db, DemoSeedIds.ShiftLeadCrewOperatorIds, ct),
            [secondPosition] = await RequireOperatorsAsync(db, DemoSeedIds.SecondCrewOperatorIds, ct)
        };
        var immIds = await db.Imms.AsNoTracking().Where(i => i.IsActive)
            .OrderBy(i => i.Name).Select(i => i.Id).ToListAsync(ct);

        return new DemoPlanInput(
            calendar, Utc(t0), managerId, defaults, operators, immIds,
            _options.PastSubstitutions, _options.FutureSubstitutions, _options.Seed, DemoSeedIds.PairImmId);
    }

    private static async Task<string> RequireUserAsync(
        ControlDbContext db, string login, UserRole role, CancellationToken ct) =>
        await db.Users.AsNoTracking()
            .Where(u => u.UserName == login && u.IsActive && u.Role == role)
            .Select(u => u.Id)
            .SingleOrDefaultAsync(ct)
        ?? throw new DemoToolsException($"Нет активного демо-аккаунта {login} ({role}): запустите API с DemoMode=true");

    private static async Task<IReadOnlyList<string>> RequireOperatorsAsync(
        ControlDbContext db, IReadOnlyList<string> ids, CancellationToken ct)
    {
        var found = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.IsActive && u.Role == UserRole.Operator)
            .Select(u => u.Id)
            .ToListAsync(ct);
        var missing = ids.Except(found).ToList();
        if (missing.Count > 0)
            throw new DemoToolsException($"Нет литейщиков сида: {string.Join(", ", missing)}");
        return ids;
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
