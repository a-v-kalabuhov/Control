using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Planning;
using Control.Core.DTOs.Tasks;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using Control.Infrastructure.Reports;
using Control.Shared.Constants;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class PlanningController : ControllerBase
{
    /// <summary>Максимальная длина окна доски, сутки (месяц с запасом).</summary>
    public const int MaxBoardDays = 62;

    private readonly ControlDbContext _context;
    private readonly IFactoryClock _factoryClock;
    private readonly IReleaseForecastService _releaseForecast;
    private readonly IPlanConflictService _conflicts;
    private readonly IMaterialDemandService _materialDemand;

    public PlanningController(ControlDbContext context, IFactoryClock factoryClock,
                              IReleaseForecastService releaseForecast, IPlanConflictService conflicts,
                              IMaterialDemandService materialDemand)
    {
        _context = context;
        _factoryClock = factoryClock;
        _releaseForecast = releaseForecast;
        _conflicts = conflicts;
        _materialDemand = materialDemand;
    }

    /// <summary>
    /// Конфликты плана (PZP-07b): пары незавершённых заданий на одном ТПА или с одной ПФ, пересечение которых
    /// дольше порога. Подсвечивают, ничего не блокируют.
    /// </summary>
    [HttpGet("conflicts")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<PlanConflictsDto>> GetConflicts(CancellationToken ct) =>
        Ok((await _conflicts.GetAllAsync(DateTime.UtcNow, ct)).Conflicts);

    /// <summary>
    /// План-график цеха (PZP-07a): активные ТПА (по названию) и архивные с заданиями в окне; задания,
    /// у которых плановое окно, окно активности или место в очереди просроченных пересекает <c>[from, to)</c>. План, факт,
    /// прогноз и остаток буфера — <see cref="PlanningBoardCalculator"/>, не хранятся.
    /// </summary>
    [HttpGet("board")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<PlanningBoardDto>> GetBoard([FromQuery] DateTime from, [FromQuery] DateTime to,
                                                               CancellationToken ct)
    {
        var fromUtc = ToUtc(from);
        var toUtc = ToUtc(to);
        if (toUtc <= fromUtc)
            return BadRequest("Конец периода должен быть позже начала");
        if ((toUtc - fromUtc).TotalDays > MaxBoardDays)
            return BadRequest($"Период не может быть длиннее {MaxBoardDays} суток");

        var now = DateTime.UtcNow;
        var (conflicts, overdueForecasts) = await _conflicts.GetAllAsync(now, ct);
        var schedule = await _factoryClock.GetScheduleAsync(ct);

        // План не хранится: в EF грубый отбор по плановой дате завода с запасом,
        // точный — по рассчитанному плановому окну ниже.
        var dateFrom = DateOnly.FromDateTime(schedule.ToLocal(fromUtc)).AddDays(-2);
        var dateTo = DateOnly.FromDateTime(schedule.ToLocal(toUtc)).AddDays(1);

        var byPlan = await TasksQuery()
            .Where(t => t.PlannedDate >= dateFrom && t.PlannedDate <= dateTo)
            .ToListAsync(ct);
        var byActivity = await TasksQuery()
            .Where(TaskActivityWindow.OverlapsPeriod(fromUtc, toUtc))
            .ToListAsync(ct);
        // Просроченное выданное занимает ТПА в прогнозе, даже если его план целиком раньше окна
        var queuedIds = overdueForecasts.Where(f => f.Value.Start < toUtc && f.Value.End > fromUtc)
            .Select(f => f.Key).ToList();
        var byQueue = await TasksQuery().Where(t => queuedIds.Contains(t.Id)).ToListAsync(ct);
        var shownIds = byActivity.Concat(byQueue).Select(t => t.Id).ToHashSet();
        var candidates = byPlan.Concat(byActivity).Concat(byQueue).DistinctBy(t => t.Id).ToList();

        var forecasts = await _releaseForecast.CalculateAsync(
            candidates.Where(t => t.Status == TaskStatus.InProgress).Select(t => t.Id).ToList(), now, ct);

        var items = new List<BoardTaskDto>();
        foreach (var t in candidates)
        {
            var dto = t.ToDto(schedule);
            // План уже посчитан в ToDto (TaskPlanCalculator) — собираем его обратно, без повторного расчёта.
            var plan = new TaskPlan(t.PlannedSetupMinutes * 60L, dto.PlannedReleaseSeconds,
                                    dto.PlannedReleaseBufferSeconds, dto.PlannedEndAt);
            forecasts.TryGetValue(t.Id, out var forecast);
            var timing = PlanningBoardCalculator.Build(dto.PlannedStartAt, plan,
                new BoardTaskFacts(t.Status, t.SetupStartedAt, t.StartedAt, t.CompletedAt, t.ClosedAt),
                forecast, now, overdueForecasts.GetValueOrDefault(t.Id));

            if (!shownIds.Contains(t.Id) && !PlanningBoardCalculator.PlanOverlaps(timing.Plan, fromUtc, toUtc))
                continue;

            items.Add(new BoardTaskDto
            {
                Task = dto,
                ProductArticle = t.Product?.FullArticle,
                Plan = timing.Plan,
                Fact = timing.Fact,
                BufferRemainingSeconds = timing.BufferRemainingSeconds,
                OverdueNotStartedSeconds = timing.OverdueNotStartedSeconds,
                SetupLagSeconds = timing.SetupLagSeconds,
                Conflicts = conflicts.Items.Where(c => c.Task.Id == t.Id || c.Other.Id == t.Id).ToList()
            });
        }

        var immIdsWithTasks = items.Select(i => i.Task.ImmId).ToHashSet();
        var imms = await _context.Imms
            .Where(i => i.IsActive || immIdsWithTasks.Contains(i.Id))
            .OrderBy(i => i.Name)
            .Select(i => new BoardImmDto { Id = i.Id, Name = i.Name, IsActive = i.IsActive })
            .ToListAsync(ct);

        var byImm = items.ToLookup(i => i.Task.ImmId);
        return Ok(new PlanningBoardDto
        {
            From = fromUtc,
            To = toUtc,
            Now = now,
            Rows = imms.Select(imm => new PlanningBoardRowDto
            {
                Imm = imm,
                Tasks = byImm[imm.Id].OrderBy(i => i.Plan.SetupStart).ThenBy(i => i.Task.Id).ToList()
            }).ToList()
        });
    }

    /// <summary>
    /// Потребность в сырье по плану незавершённых заданий (BL-54) за даты смен; без дат — 7 дней от идущей смены.
    /// </summary>
    [HttpGet("material-demand")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public Task<IActionResult> GetMaterialDemand([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        CancellationToken ct) =>
        MaterialDemandAsync(dateFrom, dateTo, Ok, ct);

    [HttpGet("material-demand/excel")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public Task<IActionResult> GetMaterialDemandExcel([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        CancellationToken ct) =>
        MaterialDemandAsync(dateFrom, dateTo, demand => File(MaterialDemandExcel.Write(demand),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"material-demand-{demand.DateFrom:yyyy-MM-dd}-{demand.DateTo:yyyy-MM-dd}.xlsx"), ct);

    [HttpGet("material-demand/pdf")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public Task<IActionResult> GetMaterialDemandPdf([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        CancellationToken ct) =>
        MaterialDemandAsync(dateFrom, dateTo, demand => File(MaterialDemandPdf.Render(demand), "application/pdf",
            $"material-demand-{demand.DateFrom:yyyy-MM-dd}-{demand.DateTo:yyyy-MM-dd}.pdf"), ct);

    private async Task<IActionResult> MaterialDemandAsync(DateOnly? dateFrom, DateOnly? dateTo,
        Func<MaterialDemandDto, IActionResult> result, CancellationToken ct)
    {
        MaterialDemandDto demand;
        try
        {
            demand = await _materialDemand.GetAsync(dateFrom, dateTo, ct);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        return result(demand);
    }

    private IQueryable<ShiftTask> TasksQuery() => _context.ShiftTasks
        .AsNoTracking()
        .Include(t => t.Imm)
        .Include(t => t.Mold).ThenInclude(m => m.ProductType)
        .Include(t => t.Product).ThenInclude(p => p!.ProductType)
        .Include(t => t.Personnel)
        .Include(t => t.Order)
        .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material)
        .Include(t => t.RecipeIngredients).ThenInclude(i => i.OriginalMaterial);

    // Биндер DateTime (AdjustToUniversal): ISO с «Z»/смещением даёт Kind=Utc, без суффикса — Unspecified (= UTC).
    // Ветка Local — страховка.
    private static DateTime ToUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
