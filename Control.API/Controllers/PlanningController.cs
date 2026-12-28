using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Control.Core.DTOs.Planning;
using Control.Core.Interfaces;
using Control.Infrastructure.Reports;
using Control.Shared.Constants;

namespace Control.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class PlanningController : ControllerBase
{
    /// <summary>Максимальная длина окна доски, сутки (месяц с запасом).</summary>
    public const int MaxBoardDays = 62;

    private readonly IPlanningBoardService _board;
    private readonly IPlanConflictService _conflicts;
    private readonly IMaterialDemandService _materialDemand;

    public PlanningController(IPlanningBoardService board, IPlanConflictService conflicts,
                              IMaterialDemandService materialDemand)
    {
        _board = board;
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
    /// прогноз и остаток буфера — <see cref="Control.Core.Policies.PlanningBoardCalculator"/>, не хранятся.
    /// </summary>
    [HttpGet("board")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<PlanningBoardDto>> GetBoard([FromQuery] DateTime from, [FromQuery] DateTime to,
                                                               CancellationToken ct)
    {
        var (fromUtc, toUtc) = (ToUtc(from), ToUtc(to));
        if (PeriodError(fromUtc, toUtc) is { } error)
            return BadRequest(error);

        return Ok(await _board.GetBoardAsync(fromUtc, toUtc, DateTime.UtcNow, ct));
    }

    /// <summary>
    /// План-график по заказам (PZP-07e): та же доска и заказы с покрытием, сроком и предупреждениями. Предупреждения —
    /// по всем активным заказам, не только по заданиям окна. <paramref name="orderId"/> — заказ, который нужен в ответе
    /// при любом статусе и без заданий в окне (переход из карточки заказа).
    /// </summary>
    [HttpGet("orders-board")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<OrdersBoardDto>> GetOrdersBoard([FromQuery] DateTime from, [FromQuery] DateTime to,
                                                                   [FromQuery] Guid? orderId, CancellationToken ct)
    {
        var (fromUtc, toUtc) = (ToUtc(from), ToUtc(to));
        if (PeriodError(fromUtc, toUtc) is { } error)
            return BadRequest(error);

        return Ok(await _board.GetOrdersBoardAsync(fromUtc, toUtc, DateTime.UtcNow, orderId, ct));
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

    /// <summary>Активные заказы, требующие внимания (PZP-07e): не хватает заданий или выход за срок.</summary>
    [HttpGet("order-warnings")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<IReadOnlyList<BoardOrderDto>>> GetOrderWarnings(CancellationToken ct) =>
        Ok(await _board.GetOrderWarningsAsync(DateTime.UtcNow, ct));

    private static string? PeriodError(DateTime fromUtc, DateTime toUtc) =>
        toUtc <= fromUtc ? "Конец периода должен быть позже начала"
        : (toUtc - fromUtc).TotalDays > MaxBoardDays ? $"Период не может быть длиннее {MaxBoardDays} суток"
        : null;

    // Биндер DateTime (AdjustToUniversal): ISO с «Z»/смещением даёт Kind=Utc, без суффикса — Unspecified (= UTC).
    // Ветка Local — страховка.
    private static DateTime ToUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
