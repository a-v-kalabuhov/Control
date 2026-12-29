using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Control.Core.DTOs.Tasks;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using Control.Infrastructure.Services;
using Control.Shared.Constants;

namespace Control.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class TasksController : ControllerBase
{
    private readonly ControlDbContext _context;
    private readonly IFactoryClock _factoryClock;
    private readonly IPlanningDefaultsService _planningDefaults;
    private readonly ITaskResultsService _taskResults;
    private readonly ITaskOutputRecalculationService _outputRecalculation;
    private readonly ISetupService _setup;
    private readonly ILogger<TasksController> _logger;

    public TasksController(ControlDbContext context, IFactoryClock factoryClock,
                           IPlanningDefaultsService planningDefaults, ITaskResultsService taskResults,
                           ITaskOutputRecalculationService outputRecalculation, ISetupService setup,
                           ILogger<TasksController> logger)
    {
        _context = context;
        _factoryClock = factoryClock;
        _planningDefaults = planningDefaults;
        _taskResults = taskResults;
        _outputRecalculation = outputRecalculation;
        _setup = setup;
        _logger = logger;
    }

    /// <summary>
    /// Список заданий (с фильтрацией). Три диапазона дат объединяются через И (ARCH-03):
    /// <c>issued*</c> — по моменту выдачи; <c>planned*</c> — по плановой дате (даты завода);
    /// <c>active*</c> — окно активности задания пересекается с <c>[activeFrom, activeTo)</c>.
    /// Без <c>status</c> выполненные и закрытые исключаются — кроме фильтра <c>active*</c>:
    /// задание, завершённое в периоде, в нём было в работе.
    /// Observer — только чтение: список нужен хронологии карточки ТПА на дашборде (BL-40).
    /// </summary>
    [HttpGet]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer}")]
    public async Task<ActionResult<IEnumerable<TaskDto>>> GetTaskList(
        [FromQuery] Core.Enums.TaskStatus? status = null,
        [FromQuery] Guid? immId = null,
        [FromQuery] string? personnelId = null,
        [FromQuery] DateTime? issuedFrom = null,
        [FromQuery] DateTime? issuedTo = null,
        [FromQuery] DateOnly? plannedFrom = null,
        [FromQuery] DateOnly? plannedTo = null,
        [FromQuery] DateTime? activeFrom = null,
        [FromQuery] DateTime? activeTo = null,
        [FromQuery] string? search = null)
    {
        var query = _context.ShiftTasks
            .Include(t => t.Imm)
            .Include(t => t.Mold)
            .Include(t => t.Product).ThenInclude(p => p!.ProductType)
            .Include(t => t.Personnel)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.OriginalMaterial)
            .Include(t => t.Order)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(t =>
                EF.Functions.ILike(t.Imm.Name, pattern) ||
                EF.Functions.ILike(t.Mold.Name, pattern) ||
                EF.Functions.ILike(t.Product!.FullArticle, pattern) ||
                EF.Functions.ILike(t.Product!.Name, pattern));
        }

        bool activeFilter = activeFrom.HasValue || activeTo.HasValue;

        if (status.HasValue)
            query = query.Where(t => t.Status == status.Value);
        else if (!activeFilter)
            query = query.Where(t => t.Status != Core.Enums.TaskStatus.Completed
                                  && t.Status != Core.Enums.TaskStatus.Closed);
        if (immId.HasValue)
            query = query.Where(t => t.ImmId == immId.Value);
        if (!string.IsNullOrEmpty(personnelId))
            query = query.Where(t => t.PersonnelId == personnelId);

        if (issuedFrom.HasValue)
        {
            var from = DateTime.SpecifyKind(issuedFrom.Value, DateTimeKind.Utc);
            query = query.Where(t => t.IssuedAt >= from);
        }
        if (issuedTo.HasValue)
        {
            var to = DateTime.SpecifyKind(issuedTo.Value, DateTimeKind.Utc);
            query = query.Where(t => t.IssuedAt <= to);
        }

        if (plannedFrom.HasValue)
            query = query.Where(t => t.PlannedDate >= plannedFrom.Value);
        if (plannedTo.HasValue)
            query = query.Where(t => t.PlannedDate <= plannedTo.Value);

        if (activeFilter)
        {
            var from = activeFrom.HasValue ? DateTime.SpecifyKind(activeFrom.Value, DateTimeKind.Utc) : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
            var to   = activeTo.HasValue   ? DateTime.SpecifyKind(activeTo.Value,   DateTimeKind.Utc) : DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
            query = query.Where(TaskActivityWindow.OverlapsPeriod(from, to));
        }

        var tasks = await query.ToListAsync();

        var schedule = await _factoryClock.GetScheduleAsync();
        var dtos = tasks.Select(t => t.ToDto(schedule)).ToList();

        return Ok(dtos);
    }

    /// <summary>
    /// Мои задания — для текущего наладчика (по JWT): в работе, очередь по плановому началу, архив.
    /// </summary>
    /// <param name="search">Фильтр по названию ТПА, пресс-формы, артикулу или названию изделия (регистронезависимый).</param>
    /// <param name="archivePage">Номер страницы архива (с 1).</param>
    /// <param name="archivePageSize">Размер страницы архива.</param>
    [HttpGet("my")]
    [Authorize(Roles = $"{Roles.Adjuster},{Roles.Manager},{Roles.Admin}")]
    public async Task<ActionResult<MyTasksDto>> GetMyTasks(
        [FromQuery] string? search = null,
        [FromQuery] int archivePage = 1,
        [FromQuery] int archivePageSize = 20)
    {
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(userId))
            return Unauthorized();

        if (archivePage < 1) archivePage = 1;
        if (archivePageSize < 1) archivePageSize = 20;

        var baseQuery = _context.ShiftTasks
            .Include(t => t.Imm)
            .Include(t => t.Mold)
            .Include(t => t.Product).ThenInclude(p => p!.ProductType)
            .Include(t => t.Personnel)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.OriginalMaterial)
            .Include(t => t.Order)
            .Where(t => t.PersonnelId == userId)
            .Where(t => t.Status != Core.Enums.TaskStatus.Planned);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            baseQuery = baseQuery.Where(t =>
                EF.Functions.ILike(t.Imm.Name, pattern) ||
                EF.Functions.ILike(t.Mold.Name, pattern) ||
                EF.Functions.ILike(t.Product!.FullArticle, pattern) ||
                EF.Functions.ILike(t.Product!.Name, pattern));
        }

        var schedule = await _factoryClock.GetScheduleAsync();

        var active = await baseQuery
            .Where(t => t.Status == Core.Enums.TaskStatus.Setup
                     || t.Status == Core.Enums.TaskStatus.InProgress)
            .OrderBy(t => t.SetupStartedAt)
            .ToListAsync();

        // Плановое начало вычисляется (PlannedTaskStart), поэтому сортируем в памяти:
        // выданных заданий у одного наладчика — единицы.
        var queue = (await baseQuery
                .Where(t => t.Status == Core.Enums.TaskStatus.Issued)
                .ToListAsync())
            .Select(t => t.ToDto(schedule))
            .OrderBy(d => d.PlannedStartAt)
            .ToList();

        var archiveQuery = baseQuery.Where(t => t.Status == Core.Enums.TaskStatus.Completed
                                             || t.Status == Core.Enums.TaskStatus.Closed);
        var archiveTotal = await archiveQuery.CountAsync();
        var archiveItems = await archiveQuery
            .OrderByDescending(t => t.CompletedAt ?? t.ClosedAt)
            .ThenByDescending(t => t.Id)
            .Skip((archivePage - 1) * archivePageSize)
            .Take(archivePageSize)
            .ToListAsync();

        return Ok(new MyTasksDto
        {
            Active = active.Select(t => t.ToDto(schedule)).ToList(),
            Queue = queue,
            Archive = new PagedTasksDto
            {
                Items = archiveItems.Select(t => t.ToDto(schedule)).ToList(),
                Total = archiveTotal,
                Page = archivePage,
                PageSize = archivePageSize
            }
        });
    }

    /// <summary>
    /// Получить детали задания
    /// </summary>
    [HttpGet("{id:guid}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer}")]
    public async Task<ActionResult<TaskDto>> GetTaskById(Guid id)
    {
        var task = await _context.ShiftTasks
            .Include(t => t.Imm)
            .Include(t => t.Mold)
            .Include(t => t.Product).ThenInclude(p => p!.ProductType)
            .Include(t => t.Personnel)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.OriginalMaterial)
            .Include(t => t.Order)
            .FirstOrDefaultAsync(t => t.Id == id);

        if (task == null)
            return NotFound();

        var schedule = await _factoryClock.GetScheduleAsync();
        return Ok(task.ToDto(schedule));
    }

    /// <summary>
    /// Итоги выполнения задания по окну выпуска (вкладка «Результаты выполнения»): выпуск, средние
    /// циклы против эталонов, время работы / простоев / без связи. Считается на лету.
    /// </summary>
    [HttpGet("{id:guid}/results")]
    // Observer — только чтение: итоги задания из хронологии карточки ТПА на дашборде
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer}")]
    public async Task<ActionResult<TaskResultsDto>> GetTaskResults(Guid id)
    {
        var results = await _taskResults.GetAsync(id, HttpContext.RequestAborted);
        return results == null ? NotFound() : Ok(results);
    }

    /// <summary>Наладчик существует, активен и имеет роль Adjuster (PZP-13).</summary>
    private Task<bool> IsActiveAdjusterAsync(string personnelId) =>
        _context.Users.AnyAsync(u => u.Id == personnelId && u.IsActive && u.Role == UserRole.Adjuster);

    /// <summary>
    /// Ищет заказ по Id и проверяет правило привязки (PZP-05, PZP-19: активен, изделие задания
    /// совпадает с изделием заказа). Общая последовательность для CreateTask и SetOrder (M4).
    /// Возвращает найденный заказ, либо готовый ActionResult ошибки (заказ не найден — 400;
    /// нарушение правила привязки — DomainException, отдаётся глобальным хендлером как 400).
    /// </summary>
    private async Task<(Order? Order, ActionResult? Error)> ResolveOrderForBindingAsync(
        Guid orderId, Guid taskProductId)
    {
        var order = await _context.Orders.FindAsync(orderId);
        if (order == null)
            return (null, BadRequest("Указан несуществующий заказ."));

        Control.Core.Policies.OrderTaskBinding.EnsureCanBind(order, taskProductId);
        return (order, null);
    }

    /// <summary>
    /// Создать новое задание (ССЗ)
    /// </summary>
    [HttpPost]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<ActionResult<TaskDto>> CreateTask([FromBody] CreateTaskRequestDto request)
    {
        if (request.PlannedDate is null)
            return BadRequest("Укажите плановую дату");

        var mold = await _context.Molds.Include(m => m.CompatibleImms).FirstOrDefaultAsync(m => m.Id == request.MoldId);
        if (mold == null || !mold.IsActive)
            return BadRequest("Указана неактивная или несуществующая пресс-форма.");
        if (mold.ProductTypeId == null)
            return BadRequest("У пресс-формы не задан тип изделия.");
        if (request.ProductId is null)
            return BadRequest("Укажите изделие.");

        var product = await _context.Products.Include(p => p.ProductType)
            .Include(p => p.RecipeIngredients).ThenInclude(i => i.Material)
            .FirstOrDefaultAsync(p => p.Id == request.ProductId.Value);
        if (product == null)
            return BadRequest("Указано несуществующее изделие.");
        ProductSelection.EnsureSelectable(product);
        ProductSelection.EnsureBelongsToMold(product, mold.ProductTypeId);
        var defaultCavities = product.Cavities ?? mold.Cavities;
        if (request.Cavities is < 1 || request.Cavities > mold.Cavities)
            return BadRequest($"Количество гнёзд в задании должно быть от 1 до {mold.Cavities}.");

        // PZP-16: ТПА должен входить в список совместимых ПФ (пустой список — любой ТПА).
        if (!MoldImmCompatibility.IsCompatible(mold.CompatibleImms.Select(i => i.Id).ToList(), request.ImmId))
            return BadRequest("Пресс-форма не совместима с выбранным ТПА.");

        var task = new Core.Entities.ShiftTask
        {
            ImmId = request.ImmId,
            MoldId = request.MoldId,
            ProductId = request.ProductId.Value,
            PersonnelId = string.IsNullOrWhiteSpace(request.PersonnelId) ? null : request.PersonnelId,
            PlanQuantity = request.PlanQuantity,
            Cavities = request.Cavities ?? defaultCavities,
            Note = request.Note,
            Status = Core.Enums.TaskStatus.Planned
        };

        var schedule = await _factoryClock.GetScheduleAsync();
        task.SetPartWeight(request.PartWeightGrams ?? product.PartWeightGrams);
        task.SetRunnerWeight(request.RunnerWeightGrams ?? product.RunnerWeightGrams);
        task.SetPackagingUnit(request.ClearPackagingUnit
            ? null
            : request.PackagingUnit ?? product.ProductType!.PackagingUnit);
        task.SetPlannedStart(request.PlannedDate.Value, request.PlannedSetupStartTime,
                             schedule.ToLocal(_factoryClock.UtcNow));

        task.SetCycleNorms(
            request.WorkMode,
            request.PlannedFullCycleSeconds,
            request.PlannedInjectionCycleSeconds,
            requireFullCycle: true);

        // PZP-14: норматив и буфер — снапшот умолчаний; явно переданные значения важнее.
        var defaults = await _planningDefaults.GetAsync();
        task.SetSetupNorm(request.PlannedSetupMinutes ?? defaults.SetupMinutes);
        task.SetReleaseBuffer(request.ReleaseBufferFixedMinutes ?? defaults.ReleaseBufferFixedMinutes,
                              request.ReleaseBufferPercent ?? defaults.ReleaseBufferPercent);

        if (request.OrderId.HasValue)
        {
            var (order, error) = await ResolveOrderForBindingAsync(request.OrderId.Value, request.ProductId.Value);
            if (error != null)
                return error;
            task.OrderId = order!.Id;
        }

        if (!string.IsNullOrWhiteSpace(request.PersonnelId) && !await IsActiveAdjusterAsync(request.PersonnelId))
            return BadRequest("Укажите активного наладчика");

        task.Mold = mold;
        task.Product = product;
        task.ApplyRecipe(product.RecipeIngredients);   // BL-36: копия рецепта изделия
        _context.ShiftTasks.Add(task);
        await _context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetTaskById), new { id = task.Id }, task.ToDto(schedule));
    }

    /// <summary>
    /// Обновить задание
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<IActionResult> UpdateTask(Guid id, [FromBody] UpdateTaskRequestDto request)
    {
        // Вес, изделие и гнёзда меняют выпуск и расход — под очередью ТПА (BL-21).
        using var gate = await AcquireImmGateAsync(id);
        var task = await _context.ShiftTasks.Include(t => t.Mold)
            .Include(t => t.Product)
            .Include(t => t.RecipeIngredients)
            .FirstOrDefaultAsync(t => t.Id == id);
        if (task == null)
            return NotFound();
        var previousPartWeight = task.PartWeightGrams;
        var previousRunnerWeight = task.RunnerWeightGrams;
        var previousCavities = task.Cavities;
        var defaultCavities = task.Product?.Cavities ?? task.Mold.Cavities;
        var productChanged = false;

        if (request.ProductId.HasValue && request.ProductId.Value != task.ProductId)
        {
            var product = await _context.Products.Include(p => p.ProductType)
                .Include(p => p.RecipeIngredients).ThenInclude(i => i.Material)
                .FirstOrDefaultAsync(p => p.Id == request.ProductId.Value);
            if (product == null)
                return BadRequest("Указано несуществующее изделие.");
            ProductSelection.EnsureSelectable(product);
            ProductSelection.EnsureBelongsToMold(product, task.Mold.ProductTypeId);
            // BL-36: смена изделия перезаписывает копию рецепта; тот же продукт — no-op.
            // статус и заказ — гард в сущности (ADR-0002)
            if (task.SetProduct(product.Id))
            {
                productChanged = true;
                task.Product = product;
                task.ApplyRecipe(product.RecipeIngredients);
                task.SetPartWeight(product.PartWeightGrams);
                task.SetRunnerWeight(product.RunnerWeightGrams);
                defaultCavities = product.Cavities ?? task.Mold.Cavities;
                task.Cavities = defaultCavities;
            }
        }

        if (request.Cavities.HasValue)
        {
            if (request.Cavities.Value < 1 || request.Cavities.Value > task.Mold.Cavities)
                return BadRequest($"Количество гнёзд в задании должно быть от 1 до {task.Mold.Cavities}.");
            if (productChanged || request.Cavities.Value != previousCavities)
                task.Cavities = request.Cavities.Value;
        }

        if (request.PartWeightGrams.HasValue)
            task.SetPartWeight(request.PartWeightGrams.Value);
        if (request.RunnerWeightGrams.HasValue)
            task.SetRunnerWeight(request.RunnerWeightGrams.Value);
        if (request.ClearPackagingUnit)
            task.SetPackagingUnit(null);
        else if (request.PackagingUnit.HasValue)
            task.SetPackagingUnit(request.PackagingUnit.Value);
        if (request.PlanQuantity.HasValue)
            task.SetPlanQuantity(request.PlanQuantity.Value);
        if (request.Note != null)
            task.SetNote(request.Note);
        bool planTouched = request.PlannedDate.HasValue
                        || request.PlannedSetupStartTime.HasValue
                        || request.ClearPlannedSetupStartTime;
        if (planTouched)
        {
            var schedule = await _factoryClock.GetScheduleAsync();
            var date = request.PlannedDate ?? task.PlannedDate;
            var time = request.ClearPlannedSetupStartTime
                ? null
                : request.PlannedSetupStartTime ?? task.PlannedSetupStartTime;
            task.SetPlannedStart(date, time, schedule.ToLocal(_factoryClock.UtcNow));
        }
        bool cycleFieldsTouched = request.WorkMode.HasValue
                               || request.PlannedFullCycleSeconds.HasValue
                               || request.PlannedInjectionCycleSeconds.HasValue
                               || request.ClearPlannedInjectionCycleSeconds;
        if (cycleFieldsTouched)
        {
            // Не переданные поля сохраняют текущее значение задания. Эталон полного цикла обязателен
            // (PZP-07b: без него не посчитать план, отрезки и конфликты).
            task.SetCycleNorms(
                request.WorkMode ?? task.WorkMode,
                request.PlannedFullCycleSeconds ?? task.PlannedFullCycleSeconds,
                request.ClearPlannedInjectionCycleSeconds
                    ? null
                    : request.PlannedInjectionCycleSeconds ?? task.PlannedInjectionCycleSeconds,
                requireFullCycle: true);
        }
        if (request.PlannedSetupMinutes.HasValue)
            task.SetSetupNorm(request.PlannedSetupMinutes.Value);
        if (request.ReleaseBufferFixedMinutes.HasValue || request.ReleaseBufferPercent.HasValue)
        {
            // Не переданная часть буфера сохраняет текущее значение задания.
            task.SetReleaseBuffer(request.ReleaseBufferFixedMinutes ?? task.ReleaseBufferFixedMinutes,
                                  request.ReleaseBufferPercent ?? task.ReleaseBufferPercent);
        }
        // BL-55: гнёзда изменили, а у задания уже есть выпуск — решает пользователь: пересчитать или оставить.
        if (task.Cavities != previousCavities && request.RecalculateOutput != false)
        {
            var preview = await _outputRecalculation.PreviewAsync(task);
            if (preview.HasChanges)
            {
                if (request.RecalculateOutput is null)
                    return Conflict(new
                    {
                        message = "У задания уже есть выпуск, посчитанный по прежнему числу гнёзд",
                        outputRecalculation = new
                        {
                            currentQuantity = task.ActualQuantity,
                            recalculatedQuantity = preview.OutputQuantity,
                            hasClosedShiftCycles = preview.HasProtectedCycles
                        }
                    });

                await _outputRecalculation.SaveWithRecalculationAsync(
                    task, previousCavities, User.FindFirstValue(ClaimTypes.NameIdentifier));
                return NoContent();
            }
        }

        if (productChanged || task.PartWeightGrams != previousPartWeight
            || task.RunnerWeightGrams != previousRunnerWeight)
        {
            // Веса не снапшотятся в каждый цикл: смена изделия или веса пересчитывает весь
            // накопленный расход, иначе карточка разойдётся с отчётом и последующим откатом циклов.
            task.ActualMaterialWeightGrams = await _context.ImmCycles
                .Where(c => c.TaskId == task.Id && c.IsSuccessful && c.EndTime != null)
                .GroupBy(c => c.TaskId)
                .Select(g => g.Sum(c => c.Cavities * task.PartWeightGrams + task.RunnerWeightGrams))
                .FirstOrDefaultAsync();
        }
        await _context.SaveChangesAsync();

        return NoContent();
    }

    /// <summary>Назначить, переназначить или снять наладчика (PZP-13).</summary>
    [HttpPut("{id:guid}/personnel")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<IActionResult> SetPersonnel(Guid id, [FromBody] SetTaskPersonnelRequestDto request)
    {
        var task = await _context.ShiftTasks.FindAsync(id);
        if (task == null)
            return NotFound();

        if (!string.IsNullOrWhiteSpace(request.PersonnelId) && !await IsActiveAdjusterAsync(request.PersonnelId))
            return BadRequest("Укажите активного наладчика");

        task.AssignPersonnel(request.PersonnelId);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// BL-36: заменить материал ингредиента копии рецепта. Только активный материал того же типа;
    /// статус задания не проверяется — замена разрешена в любом статусе, включая завершённые.
    /// Выбор исходного материала возвращает строку к исходному (RecipeEdited сбрасывается).
    /// </summary>
    [HttpPut("{id:guid}/recipe/{ingredientId:guid}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<ActionResult<TaskDto>> ReplaceRecipeIngredient(
        Guid id, Guid ingredientId, [FromBody] ReplaceRecipeIngredientRequestDto request)
    {
        var task = await _context.ShiftTasks
            .Include(t => t.Imm)
            .Include(t => t.Mold)
            .Include(t => t.Product).ThenInclude(p => p!.ProductType)
            .Include(t => t.Personnel)
            .Include(t => t.Order)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.OriginalMaterial)
            .FirstOrDefaultAsync(t => t.Id == id);
        if (task == null)
            return NotFound();
        if (task.RecipeIngredients.All(i => i.Id != ingredientId))
            return NotFound();

        var material = await _context.Materials.FirstOrDefaultAsync(m => m.Id == request.MaterialId);
        if (material == null)
            return NotFound("Материал не найден.");

        task.ReplaceIngredient(ingredientId, material);
        await _context.SaveChangesAsync();

        var schedule = await _factoryClock.GetScheduleAsync();
        return Ok(task.ToDto(schedule));
    }

    /// <summary>
    /// Выдать задание («Планируется» → «Выдано»)
    /// </summary>
    [HttpPost("{id:guid}/issue")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<IActionResult> IssueTask(
        Guid id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
        IssueTaskRequestDto? request)
    {
        var task = await _context.ShiftTasks.FindAsync(id);
        if (task == null)
            return NotFound();

        // Статус проверяет сама сущность (Issue), поэтому для не-Planned сначала вернётся ошибка статуса.
        if (task.Status == Core.Enums.TaskStatus.Planned
            && !string.IsNullOrWhiteSpace(request?.PersonnelId)
            && !await IsActiveAdjusterAsync(request.PersonnelId))
            return BadRequest("Укажите активного наладчика");

        task.Issue(request?.PersonnelId);

        await _context.SaveChangesAsync();

        return Ok(new { message = "Задание выдано" });
    }

    /// <summary>
    /// Начать наладку — перевести задание в статус Setup
    /// </summary>
    [HttpPost("{id:guid}/start")]
    [Authorize(Roles = $"{Roles.Adjuster}")]
    public async Task<IActionResult> StartTask(
        Guid id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
        StartTaskRequestDto? request)
    {
        var task = await _context.ShiftTasks.FindAsync(id);
        if (task == null)
            return NotFound();

        // На ТПА одновременно допустимо только одно активное задание (Setup/InProgress).
        // Сначала завершите текущее, иначе циклы пойдут не тому заданию.
        const string activeTaskMessage = "На этом ТПА уже есть активное задание. Сначала завершите текущее задание.";
        var hasActiveTask = await _context.ShiftTasks.AnyAsync(t =>
            t.Id != task.Id &&
            t.ImmId == task.ImmId &&
            (t.Status == Core.Enums.TaskStatus.Setup || t.Status == Core.Enums.TaskStatus.InProgress));
        if (hasActiveTask)
            return BadRequest(activeTaskMessage);

        // PZP-07b: ПФ сейчас в наладке/выпуске на другом ТПА — не запрет, а предупреждение с подтверждением.
        // Журнал таких событий для руководителя — BL-47.
        if (task.Status == Core.Enums.TaskStatus.Issued && request?.ConfirmMoldBusy != true)
        {
            var busy = await _context.ShiftTasks
                .Where(t => t.Id != task.Id && t.MoldId == task.MoldId && t.ImmId != task.ImmId &&
                            (t.Status == Core.Enums.TaskStatus.Setup || t.Status == Core.Enums.TaskStatus.InProgress))
                .Select(t => new { t.Id, ImmName = t.Imm.Name })
                .FirstOrDefaultAsync();
            if (busy != null)
                return Conflict(new
                {
                    message = $"Пресс-форма сейчас используется на ТПА «{busy.ImmName}»",
                    moldBusy = new { immName = busy.ImmName, taskId = busy.Id }
                });
        }

        task.StartSetup();

        // PZP-04: закрыть открытый эпизод «работы без задания» этого ТПА —
        // старт задания = детерминированная граница эпизода.
        var openRun = await _context.UnplannedRuns
            .Where(r => r.ImmId == task.ImmId && r.ClosedAt == null)
            .OrderBy(r => r.StartTime)
            .FirstOrDefaultAsync();
        if (openRun != null)
            openRun.ClosedAt = DateTime.UtcNow;

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException exception) when (IsActiveTaskPerImmViolation(exception))
        {
            // Параллельный /start прошёл предварительную проверку: решает partial unique index.
            return BadRequest(activeTaskMessage);
        }

        return Ok(new { message = "Наладка начата" });
    }

    /// <summary>
    /// <see cref="ImmCycleGate"/> ТПА задания; <c>null</c> — задания нет. Само задание читать только после
    /// захвата: отслеживаемая до него сущность устаревает.
    /// </summary>
    private async Task<IDisposable?> AcquireImmGateAsync(Guid taskId)
    {
        var immId = await _context.ShiftTasks.Where(t => t.Id == taskId)
            .Select(t => (Guid?)t.ImmId).FirstOrDefaultAsync();
        return immId is { } value ? await ImmCycleGate.AcquireAsync(value, HttpContext.RequestAborted) : null;
    }

    private static bool IsActiveTaskPerImmViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "UX_ShiftTasks_ImmId_Active"
        };

    /// <summary>
    /// Завершить наладку — перевести задание в статус InProgress.
    /// Менеджер и админ завершают наладку, которую забыл завершить наладчик (BL-85).
    /// </summary>
    [HttpPost("{id:guid}/complete-setup")]
    [Authorize(Roles = $"{Roles.Adjuster},{Roles.Manager},{Roles.Admin}")]
    public async Task<IActionResult> CompleteSetup(
        Guid id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
        CompleteSetupRequestDto? request)
    {
        if (!await _setup.CompleteAsync(id, request?.CompletedAt, request?.GoodQuantity, HttpContext.RequestAborted))
            return NotFound();

        // Кто завершил, в БД не хранится — только здесь.
        _logger.LogInformation(
            "Наладка задания {TaskId} завершена пользователем {UserId} ({Role}): время {CompletedAt}, годных {GoodQuantity}",
            id, User.FindFirstValue(ClaimTypes.NameIdentifier), User.FindFirstValue(ClaimTypes.Role),
            request?.CompletedAt?.ToString("O") ?? "текущее", request?.GoodQuantity?.ToString() ?? "все");

        return Ok(new { message = "Наладка завершена, задание в работе" });
    }

    /// <summary>BL-21: циклы и детали наладки — для диалога завершения и правки числа годных.</summary>
    [HttpGet("{id:guid}/setup-summary")]
    [Authorize(Roles = $"{Roles.Adjuster},{Roles.Manager},{Roles.Admin}")]
    public async Task<ActionResult<SetupSummaryDto>> GetSetupSummary(Guid id, [FromQuery] DateTime? completedAt = null)
    {
        var summary = await _setup.GetSummaryAsync(id, completedAt, HttpContext.RequestAborted);
        return summary == null ? NotFound() : Ok(summary);
    }

    /// <summary>BL-21: исправить число годных деталей завершённой наладки.</summary>
    [HttpPut("{id:guid}/setup-good")]
    [Authorize(Roles = $"{Roles.Adjuster}")]
    public async Task<IActionResult> SetSetupGood(Guid id, [FromBody] SetupGoodRequestDto request)
    {
        if (!await _setup.SetGoodAsync(id, request.GoodQuantity, HttpContext.RequestAborted))
            return NotFound();

        return Ok(new { message = "Число годных изменено" });
    }

    /// <summary>
    /// Отменить наладку — вернуть задание в статус Issued
    /// </summary>
    [HttpPost("{id:guid}/cancel-setup")]
    [Authorize(Roles = $"{Roles.Adjuster}")]
    public async Task<IActionResult> CancelSetup(Guid id)
    {
        if (!await _setup.CancelAsync(id, HttpContext.RequestAborted))
            return NotFound();

        return Ok(new { message = "Наладка отменена" });
    }

    /// <summary>
    /// Зафиксировать верификацию пресс-формы по QR-коду
    /// </summary>
    [HttpPost("{id:guid}/verify-mold")]
    [Authorize(Roles = $"{Roles.Adjuster}")]
    public async Task<IActionResult> VerifyMold(Guid id)
    {
        var task = await _context.ShiftTasks.FindAsync(id);
        if (task == null)
            return NotFound();

        task.VerifyMold();

        await _context.SaveChangesAsync();

        return Ok(new { message = "Пресс-форма верифицирована" });
    }

    /// <summary>
    /// Завершить задание
    /// </summary>
    [HttpPost("{id:guid}/complete")]
    [Authorize(Roles = $"{Roles.Adjuster},{Roles.Manager}")]
    public async Task<IActionResult> CompleteTask(Guid id, [FromBody] CompleteTaskRequestDto request)
    {
        using var gate = await AcquireImmGateAsync(id);
        var task = await _context.ShiftTasks.FindAsync(id);
        if (task == null)
            return NotFound();

        task.Complete(request.ActualQuantity, request.CompletionReason, request.DefectQuantity);

        await _context.SaveChangesAsync();

        return Ok(new { message = "Задание завершено" });
    }

    /// <summary>
    /// PZP-08: увеличить план задания в работе (компенсация брака / допвыпуск).
    /// </summary>
    [HttpPost("{id:guid}/add-quantity")]
    [Authorize(Roles = $"{Roles.Adjuster},{Roles.Manager}")]
    public async Task<IActionResult> AddQuantity(Guid id, [FromBody] AddQuantityRequestDto request)
    {
        var task = await _context.ShiftTasks.FindAsync(id);
        if (task == null)
            return NotFound();

        task.AddPlannedQuantity(request.Delta);

        await _context.SaveChangesAsync();

        return Ok(new { message = "План задания увеличен", planQuantity = task.PlanQuantity });
    }

    /// <summary>
    /// PZP-05: привязать/сменить заказ задания из формы задания (UC-6).
    /// Отвязка отсюда недоступна (UC-7) — только через карточку заказа (DELETE /orders/{id}/tasks/{taskId}).
    /// </summary>
    [HttpPost("{id:guid}/set-order")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<IActionResult> SetOrder(Guid id, [FromBody] SetOrderRequestDto request)
    {
        var task = await _context.ShiftTasks
            .FirstOrDefaultAsync(t => t.Id == id);
        if (task == null)
            return NotFound();

        var (_, error) = await ResolveOrderForBindingAsync(request.OrderId, task.ProductId);
        if (error != null)
            return error;

        task.OrderId = request.OrderId;
        await _context.SaveChangesAsync();
        return Ok(new { message = "Заказ задания обновлён" });
    }

    /// <summary>
    /// Закрыть задание (ручное закрытие в конце дня)
    /// </summary>
    [HttpPost("{id:guid}/close")]
    [Authorize(Roles = $"{Roles.Manager},{Roles.Admin}")]
    public async Task<IActionResult> CloseTask(Guid id, [FromBody] CloseTaskRequestDto? request = null)
    {
        if (!await _setup.CloseAsync(id, request?.CloseReason, HttpContext.RequestAborted))
            return NotFound();

        return Ok(new { message = "Задание закрыто" });
    }
}