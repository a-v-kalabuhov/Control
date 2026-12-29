using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using Control.Core.DTOs.ShiftClosures;
using Control.Core.DTOs.ShiftStaffing;
using Control.Core.Entities;
using Control.Core.Exceptions;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Services;

public sealed class ShiftClosureService : IShiftClosureService
{
    private const string ConcurrencyMessage = "Черновик сменного рапорта уже изменён другим пользователем";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ControlDbContext _context;
    private readonly IFactoryClock _factoryClock;
    private readonly ShiftClosureReadModelLoader _loader;
    private readonly IShiftLeadFallbackProvider _fallbackProvider;

    public ShiftClosureService(
        ControlDbContext context, IFactoryClock factoryClock, ShiftClosureReadModelLoader loader,
        IShiftLeadFallbackProvider fallbackProvider)
    {
        _context = context;
        _factoryClock = factoryClock;
        _loader = loader;
        _fallbackProvider = fallbackProvider;
    }

    public Task<ShiftClosureDto> GetAsync(
        Guid itemId, StaffingCaller caller, CancellationToken ct) =>
        _loader.LoadAsync(itemId, caller, Now, ct);

    public async Task<ShiftClosureDto> SaveDraftAsync(
        Guid itemId, SaveShiftClosureDraftRequest request, StaffingCaller caller, CancellationToken ct)
    {
        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(ct);
                var initial = await _context.ShiftPlanItems
                    .AsNoTracking()
                    .Include(i => i.Closure)
                    .SingleOrDefaultAsync(i => i.Id == itemId, ct)
                    ?? throw new ShiftNotFoundException("Смена не найдена");
                var initialClosureState = initial.Closure?.State;

                // Общий порядок со staffing: schedule advisory -> ShiftPlanItem.
                // Начальное состояние позволяет отличить параллельное создание от повторного PUT.
                await ShiftScheduleLock.AcquireAsync(_context, ct);
                var item = await _context.ShiftPlanItems
                    .FromSqlInterpolated(
                        $"SELECT * FROM \"ShiftPlanItems\" WHERE \"Id\" = {itemId} FOR UPDATE")
                    .Include(i => i.Closure).ThenInclude(c => c!.Entries)
                    .SingleOrDefaultAsync(ct)
                    ?? throw new ShiftConcurrencyException(ConcurrencyMessage);
                var fallback = await _fallbackProvider.GetAsync(ct);
                EnsureAccess(caller, fallback, EffectiveShiftLeadResolver.Resolve(item, fallback).Id);
                if (item.Closure?.State != initialClosureState)
                    throw new ShiftConcurrencyException(ConcurrencyMessage);
                if (item.Closure?.State == ShiftClosureState.Closed)
                    throw new DomainException("shiftClosed");

                // Состав и FK берутся только из актуальной серверной read model.
                var readModel = await _loader.LoadAsync(itemId, caller, Now, ct, fallback);
                var currentByTask = readModel.Entries.ToDictionary(e => e.TaskId);
                var errors = new List<ShiftClosureFieldError>();
                foreach (var input in request.Entries)
                {
                    if (!currentByTask.TryGetValue(input.ShiftTaskId, out var current))
                        throw new ShiftNotFoundException("Задание не принадлежит этой смене");
                    errors.AddRange(ShiftClosureValidator.Validate(new ShiftClosureValidationEntry
                    {
                        TaskId = input.ShiftTaskId,
                        HasOperators = current.HasOperators,
                        IsManualFallbackRequired = current.IsManualFallbackRequired,
                        AutomaticOutputQuantity = current.AutomaticOutputQuantity,
                        TaskPackagingUnit = current.TaskPackagingUnit,
                        ActualPartWeightGrams = input.ActualPartWeightGrams,
                        ManualFullCycleSeconds = input.ManualFullCycleSeconds,
                        ActualPackagingUnit = input.ActualPackagingUnit,
                        PackagingPlaces = input.PackagingPlaces,
                        ManualGoodQuantity = input.ManualGoodQuantity,
                        ManualDefectQuantity = input.ManualDefectQuantity
                    }, requireCompleteness: false));
                }
                if (errors.Count > 0)
                {
                    throw new ShiftClosureValidationException(
                        "draftValidationFailed", "Проверьте ручные поля черновика", errors);
                }

                var closure = item.Closure;
                if (closure == null)
                {
                    closure = new ShiftClosure
                    {
                        ShiftPlanItemId = item.Id,
                        State = ShiftClosureState.Draft,
                        CreatedById = caller.UserId,
                        CreatedAt = Now
                    };
                    _context.ShiftClosures.Add(closure);
                }

                foreach (var input in request.Entries)
                {
                    var entry = closure.Entries.SingleOrDefault(e => e.ShiftTaskId == input.ShiftTaskId);
                    if (entry == null)
                    {
                        entry = new ShiftClosureEntry
                        {
                            ShiftClosureId = closure.Id,
                            ShiftTaskId = input.ShiftTaskId,
                            ImmId = currentByTask[input.ShiftTaskId].ImmId
                        };
                        closure.Entries.Add(entry);
                    }
                    entry.ActualPartWeightGrams = input.ActualPartWeightGrams;
                    entry.ManualFullCycleSeconds = input.ManualFullCycleSeconds;
                    entry.ActualPackagingUnit = input.ActualPackagingUnit;
                    entry.PackagingPlaces = input.PackagingPlaces;
                    entry.ManualGoodQuantity = input.ManualGoodQuantity;
                    entry.ManualDefectQuantity = input.ManualDefectQuantity;
                }

                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return await _loader.LoadAsync(itemId, caller, Now, ct, fallback);
            }
            catch (Exception exception) when (IsConcurrencyFailure(exception))
            {
                throw new ShiftConcurrencyException(ConcurrencyMessage);
            }
        });
    }

    public async Task<ShiftClosureDto> CloseAsync(
        Guid itemId, CloseShiftClosureRequest request, StaffingCaller caller, CancellationToken ct)
    {
        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(ct);

                // Общий порядок со staffing: schedule advisory -> ShiftPlanItem FOR UPDATE.
                // Все проверки и весь расчёт выполняются повторно после блокировок.
                await ShiftScheduleLock.AcquireAsync(_context, ct);
                var item = await _context.ShiftPlanItems
                    .FromSqlInterpolated(
                        $"SELECT * FROM \"ShiftPlanItems\" WHERE \"Id\" = {itemId} FOR UPDATE")
                    .Include(i => i.Closure).ThenInclude(c => c!.Entries).ThenInclude(e => e.OutputShares)
                    .SingleOrDefaultAsync(ct)
                    ?? throw new ShiftNotFoundException("Смена не найдена");
                var fallback = await _fallbackProvider.GetAsync(ct);
                EnsureAccess(caller, fallback, EffectiveShiftLeadResolver.Resolve(item, fallback).Id);
                if (item.Closure?.State == ShiftClosureState.Closed)
                    throw new ShiftConcurrencyException(ConcurrencyMessage);

                var now = Now;
                ShiftClosureValidator.ValidateCloseTiming(
                    now, item.StartAtUtc, item.EndAtUtc, request.ConfirmEarlyClose);

                // Loader повторно читает задания, циклы, назначения и сырые статусы
                // в этом же DbContext и после lock; pre-lock DTO здесь не существует.
                var readModel = await _loader.LoadAsync(itemId, caller, now, ct, fallback);
                if (readModel.UnfinishedSetups.Count > 0)
                {
                    var setups = string.Join(", ", readModel.UnfinishedSetups
                        .Select(s => string.IsNullOrWhiteSpace(s.ProductName)
                            ? $"ТПА «{s.ImmName}»"
                            : $"ТПА «{s.ImmName}» ({s.ProductName})"));
                    throw new ShiftClosureValidationException("unfinishedSetup",
                        $"Нельзя закрыть смену: не завершена наладка на {setups}. Завершить её может наладчик или менеджер.",
                        []);
                }
                var errors = new List<ShiftClosureFieldError>();
                foreach (var current in readModel.Entries)
                {
                    errors.AddRange(ShiftClosureValidator.Validate(new ShiftClosureValidationEntry
                    {
                        TaskId = current.TaskId,
                        HasOperators = current.HasOperators,
                        IsManualFallbackRequired = current.IsManualFallbackRequired,
                        AutomaticOutputQuantity = current.AutomaticOutputQuantity,
                        TaskPackagingUnit = current.TaskPackagingUnit,
                        ActualPartWeightGrams = current.ActualPartWeightGrams,
                        ManualFullCycleSeconds = current.ManualFullCycleSeconds,
                        ActualPackagingUnit = current.ActualPackagingUnit,
                        PackagingPlaces = current.PackagingPlaces,
                        ManualGoodQuantity = current.HasOperators ? current.ManualGoodQuantity : 0,
                        ManualDefectQuantity = current.HasOperators ? current.ManualDefectQuantity : 0
                    }, requireCompleteness: true));
                }
                if (errors.Count > 0)
                {
                    throw new ShiftClosureValidationException(
                        "closeValidationFailed", "Проверьте поля закрытия сменного рапорта", errors);
                }
                if (readModel.Timelines.SelectMany(t => t.Intervals).Any(i => i.HasOrphanOutput))
                    throw new DomainException("orphanOutput");

                var closure = item.Closure;
                if (closure == null)
                {
                    closure = new ShiftClosure
                    {
                        ShiftPlanItemId = item.Id,
                        State = ShiftClosureState.Draft,
                        CreatedById = caller.UserId,
                        CreatedAt = now
                    };
                    _context.ShiftClosures.Add(closure);
                    item.Closure = closure;
                }

                var currentTaskIds = readModel.Entries.Select(e => e.TaskId).ToHashSet();
                foreach (var stale in closure.Entries.Where(e => !currentTaskIds.Contains(e.ShiftTaskId)).ToList())
                {
                    _context.ShiftClosureEntries.Remove(stale);
                    closure.Entries.Remove(stale);
                }

                foreach (var current in readModel.Entries)
                {
                    var entry = closure.Entries.SingleOrDefault(e => e.ShiftTaskId == current.TaskId);
                    if (entry == null)
                    {
                        entry = new ShiftClosureEntry
                        {
                            ShiftClosureId = closure.Id,
                            ShiftTaskId = current.TaskId,
                            ImmId = current.ImmId
                        };
                        closure.Entries.Add(entry);
                    }

                    entry.ImmId = current.ImmId;
                    entry.ImmNameSnapshot = current.ImmName;
                    entry.ProductNameSnapshot = current.ProductName;
                    entry.PlasticIngredientsSnapshot = current.PlasticIngredients;
                    entry.ColorantIngredientsSnapshot = current.ColorantIngredients;
                    entry.RemainingAtStart = current.RemainingAtStart;
                    entry.NormPartWeightGrams = current.NormPartWeightGrams;
                    entry.PlannedFullCycleSeconds = current.PlannedFullCycleSeconds;
                    entry.TaskPackagingUnit = current.TaskPackagingUnit;
                    entry.Cavities = current.Cavities;
                    entry.ShiftPlanQuantity = current.ShiftPlanQuantity;
                    entry.PlannedMaterialWeightGrams = current.PlannedMaterialWeightGrams;
                    entry.AutomaticOutputQuantity = current.AutomaticOutputQuantity;
                    entry.AutomaticAverageFullCycleSeconds = current.AutomaticAverageFullCycleSeconds;
                    entry.IsManualFallbackRequired = current.IsManualFallbackRequired;
                    entry.ActualPartWeightGrams = current.ActualPartWeightGrams;
                    entry.ManualFullCycleSeconds = current.ManualFullCycleSeconds;
                    entry.ActualPackagingUnit = current.ActualPackagingUnit;
                    entry.PackagingPlaces = current.PackagingPlaces;
                    entry.ManualGoodQuantity = current.HasOperators ? current.ManualGoodQuantity : 0;
                    entry.ManualDefectQuantity = current.HasOperators ? current.ManualDefectQuantity : 0;

                    if (entry.OutputShares.Count > 0)
                    {
                        _context.ShiftClosureOutputShares.RemoveRange(entry.OutputShares);
                        entry.OutputShares.Clear();
                    }
                    foreach (var share in current.OutputShares)
                    {
                        entry.OutputShares.Add(new ShiftClosureOutputShare
                        {
                            ShiftClosureEntryId = entry.Id,
                            IntervalStartUtc = DateTime.SpecifyKind(share.IntervalStartUtc, DateTimeKind.Utc),
                            IntervalEndUtc = DateTime.SpecifyKind(share.IntervalEndUtc, DateTimeKind.Utc),
                            OperatorId = share.OperatorId,
                            OperatorFullNameSnapshot = share.OperatorFullName,
                            OperatorEmployeeIdSnapshot = share.OperatorEmployeeId,
                            SlotAtIntervalStart = share.SlotAtIntervalStart,
                            Quantity = share.Quantity
                        });
                    }
                }

                closure.State = ShiftClosureState.Closed;
                closure.ClosedAt = now;
                closure.ClosedById = caller.UserId;
                item.ShiftLeadId ??= readModel.ShiftLeadId;
                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return await _loader.LoadAsync(itemId, caller, Now, ct, fallback);
            }
            catch (Exception exception) when (IsConcurrencyFailure(exception))
            {
                throw new ShiftConcurrencyException(ConcurrencyMessage);
            }
        });
    }

    public async Task CorrectAsync(
        Guid closureId, CorrectShiftClosureRequest request, StaffingCaller caller, CancellationToken ct)
    {
        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(ct);
                var closure = await _context.ShiftClosures
                    .FromSqlInterpolated(
                        $"SELECT * FROM \"ShiftClosures\" WHERE \"Id\" = {closureId} FOR UPDATE")
                    .Include(c => c.ShiftPlanItem)
                    .Include(c => c.Entries).ThenInclude(e => e.OutputShares)
                    .SingleOrDefaultAsync(ct)
                    ?? throw new ShiftNotFoundException("Рапорт не найден");
                var fallback = await _fallbackProvider.GetAsync(ct);
                EnsureAccess(caller, fallback,
                    EffectiveShiftLeadResolver.Resolve(closure.ShiftPlanItem, fallback).Id);
                if (closure.State != ShiftClosureState.Closed)
                    throw new DomainException("shiftNotClosed");
                if (string.IsNullOrWhiteSpace(request.Reason))
                    throw new DomainException("reasonRequired");
                var reason = request.Reason.Trim();

                var pending = new List<(
                    ShiftClosureEntry Entry,
                    ShiftClosureManualEntryInput Input,
                    List<ShiftClosureCorrectionChangeDto> Changes)>();
                var errors = new List<ShiftClosureFieldError>();
                var taskIds = new HashSet<Guid>();
                foreach (var input in request.Entries)
                {
                    if (!taskIds.Add(input.ShiftTaskId))
                        throw new DomainException("duplicateTask");
                    var entry = closure.Entries.SingleOrDefault(e => e.ShiftTaskId == input.ShiftTaskId)
                        ?? throw new ShiftNotFoundException("Задание не найдено в этом рапорте");
                    errors.AddRange(ShiftClosureValidator.Validate(new ShiftClosureValidationEntry
                    {
                        TaskId = input.ShiftTaskId,
                        HasOperators = entry.OutputShares.Count > 0,
                        IsManualFallbackRequired = entry.IsManualFallbackRequired,
                        AutomaticOutputQuantity = entry.AutomaticOutputQuantity,
                        TaskPackagingUnit = entry.TaskPackagingUnit,
                        ActualPartWeightGrams = input.ActualPartWeightGrams,
                        ManualFullCycleSeconds = input.ManualFullCycleSeconds,
                        ActualPackagingUnit = input.ActualPackagingUnit,
                        PackagingPlaces = input.PackagingPlaces,
                        ManualGoodQuantity = input.ManualGoodQuantity,
                        ManualDefectQuantity = input.ManualDefectQuantity
                    }, requireCompleteness: true));
                    pending.Add((entry, input, ManualChanges(entry, input)));
                }
                if (errors.Count > 0)
                {
                    throw new ShiftClosureValidationException(
                        "correctionValidationFailed", "Проверьте поля исправления сменного рапорта", errors);
                }

                var changes = pending.SelectMany(p => p.Changes).ToList();
                if (changes.Count == 0)
                    throw new DomainException("noChanges");

                foreach (var (entry, input, _) in pending)
                {
                    entry.ActualPartWeightGrams = input.ActualPartWeightGrams;
                    entry.ManualFullCycleSeconds = input.ManualFullCycleSeconds;
                    entry.ActualPackagingUnit = input.ActualPackagingUnit;
                    entry.PackagingPlaces = input.PackagingPlaces;
                    entry.ManualGoodQuantity = input.ManualGoodQuantity;
                    entry.ManualDefectQuantity = input.ManualDefectQuantity;
                }
                _context.ShiftClosureCorrections.Add(new ShiftClosureCorrection
                {
                    ShiftClosureId = closure.Id,
                    ChangedById = caller.UserId,
                    ChangedAt = Now,
                    Reason = reason,
                    ChangesJson = JsonSerializer.Serialize(changes, JsonOptions)
                });
                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (Exception exception) when (IsConcurrencyFailure(exception))
            {
                throw new ShiftConcurrencyException(ConcurrencyMessage);
            }
        });
    }

    public async Task<IReadOnlyList<ShiftClosureCorrectionDto>> GetCorrectionsAsync(
        Guid closureId, StaffingCaller caller, CancellationToken ct)
    {
        var closure = await _context.ShiftClosures.AsNoTracking()
            .Include(c => c.ShiftPlanItem)
            .SingleOrDefaultAsync(c => c.Id == closureId, ct)
            ?? throw new ShiftNotFoundException("Рапорт не найден");
        var fallback = await _fallbackProvider.GetAsync(ct);
        EnsureAccess(caller, fallback,
            EffectiveShiftLeadResolver.Resolve(closure.ShiftPlanItem, fallback).Id);
        if (closure.State != ShiftClosureState.Closed)
            throw new ShiftNotFoundException("Закрытый рапорт не найден");
        var corrections = await _context.ShiftClosureCorrections.AsNoTracking()
            .Include(c => c.ChangedBy)
            .Where(c => c.ShiftClosureId == closureId)
            .OrderBy(c => c.ChangedAt).ThenBy(c => c.Id)
            .ToListAsync(ct);
        return corrections.Select(c => new ShiftClosureCorrectionDto
        {
            Id = c.Id,
            ChangedById = c.ChangedById,
            ChangedByName = c.ChangedBy.FullName,
            ChangedAt = DateTime.SpecifyKind(c.ChangedAt, DateTimeKind.Utc),
            Reason = c.Reason,
            Changes = JsonSerializer.Deserialize<List<ShiftClosureCorrectionChangeDto>>(
                c.ChangesJson, JsonOptions) ?? new List<ShiftClosureCorrectionChangeDto>()
        }).ToList();
    }

    private static List<ShiftClosureCorrectionChangeDto> ManualChanges(
        ShiftClosureEntry entry, ShiftClosureManualEntryInput input)
    {
        var changes = new List<ShiftClosureCorrectionChangeDto>();
        void Add(string field, object? oldValue, object? newValue, bool changed)
        {
            if (changed)
                changes.Add(new ShiftClosureCorrectionChangeDto(
                    input.ShiftTaskId, field, oldValue, newValue));
        }
        Add("actualPartWeightGrams", entry.ActualPartWeightGrams, input.ActualPartWeightGrams,
            entry.ActualPartWeightGrams != input.ActualPartWeightGrams);
        Add("manualFullCycleSeconds", entry.ManualFullCycleSeconds, input.ManualFullCycleSeconds,
            entry.ManualFullCycleSeconds != input.ManualFullCycleSeconds);
        Add("actualPackagingUnit", entry.ActualPackagingUnit, input.ActualPackagingUnit,
            entry.ActualPackagingUnit != input.ActualPackagingUnit);
        Add("packagingPlaces", entry.PackagingPlaces, input.PackagingPlaces,
            entry.PackagingPlaces != input.PackagingPlaces);
        Add("manualGoodQuantity", entry.ManualGoodQuantity, input.ManualGoodQuantity,
            entry.ManualGoodQuantity != input.ManualGoodQuantity);
        Add("manualDefectQuantity", entry.ManualDefectQuantity, input.ManualDefectQuantity,
            entry.ManualDefectQuantity != input.ManualDefectQuantity);
        return changes;
    }

    public async Task<IReadOnlyList<ShiftClosurePendingDto>> GetPendingAsync(
        StaffingCaller caller, CancellationToken ct)
    {
        var now = Now;
        var query = _context.ShiftPlanItems
            .AsNoTracking()
            .Include(i => i.Day)
            .Include(i => i.ShiftLead)
            .Include(i => i.Closure)
            .Where(i => i.EndAtUtc <= now
                && (i.Closure == null || i.Closure.State != ShiftClosureState.Closed));
        var items = await query.OrderByDescending(i => i.StartAtUtc).ThenByDescending(i => i.Id)
            .ToListAsync(ct);
        var fallback = await _fallbackProvider.GetAsync(ct);
        ShiftLeadAccessPolicy.EnsureCurrentRole(caller, fallback);
        var accessible = items
            .Select(item => (Item: item, Lead: EffectiveShiftLeadResolver.Resolve(item, fallback)))
            .Where(x => x.Lead.Id != null && (!caller.IsShiftLead || x.Lead.Id == caller.UserId))
            .ToList();
        var orphanByItem = await _loader.GetOrphanOutputByItemAsync(
            accessible.Select(x => x.Item).ToList(), now, ct);
        return accessible.Select(x => new ShiftClosurePendingDto
        {
            ShiftPlanItemId = x.Item.Id,
            ShiftDate = x.Item.Day.ShiftDate,
            Position = x.Item.Position,
            StartAtUtc = x.Item.StartAtUtc,
            EndAtUtc = x.Item.EndAtUtc,
            TimeZoneId = x.Item.TimeZoneId,
            ShiftLeadId = x.Lead.Id!,
            ShiftLeadName = fallback.Users.TryGetValue(x.Lead.Id!, out var lead)
                ? lead.FullName
                : string.Empty,
            HasOrphanOutput = orphanByItem[x.Item.Id]
        }).ToList();
    }

    public Task<ShiftClosureDto> GetClosedAsync(
        Guid closureId, StaffingCaller caller, CancellationToken ct) =>
        _loader.LoadClosedAsync(closureId, caller, ct);

    private static void EnsureAccess(
        StaffingCaller caller, ShiftLeadFallbackSnapshot fallback, string? effectiveLeadId)
    {
        ShiftLeadAccessPolicy.EnsureCurrentRole(caller, fallback);
        if (string.IsNullOrEmpty(effectiveLeadId))
            throw new DomainException("shiftLeadRequired");
        if (caller.IsShiftLead && effectiveLeadId != caller.UserId)
            throw new ShiftAccessException("Старшему доступны только собственные смены");
        if (!caller.IsShiftLead && !caller.IsManagerOrAdmin)
            throw new ShiftAccessException("Недостаточно прав для изменения сменного рапорта");
    }

    private static bool IsConcurrencyFailure(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is PostgresException postgres &&
                (postgres.SqlState == PostgresErrorCodes.UniqueViolation ||
                 postgres.SqlState == PostgresErrorCodes.ExclusionViolation ||
                 postgres.SqlState == PostgresErrorCodes.SerializationFailure ||
                 postgres.SqlState == PostgresErrorCodes.DeadlockDetected))
                return true;
        }
        return false;
    }

    private DateTime Now => DateTime.SpecifyKind(_factoryClock.UtcNow, DateTimeKind.Utc);
}
