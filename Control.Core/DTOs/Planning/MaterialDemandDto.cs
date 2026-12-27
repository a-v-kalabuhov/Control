namespace Control.Core.DTOs.Planning;

/// <summary>Виды предупреждений потребности в сырье; виды о рецепте — <c>MaterialReportWarningKinds</c>.</summary>
public static class MaterialDemandWarningKinds
{
    public const string UnknownCycle = "unknownCycle";
    public const string OverdueNotIssued = "overdueNotIssued";
}

/// <summary>
/// Потребность в сырье по плану заданий (BL-54). Столбцы — смены, массы — в граммах без округления;
/// итоги по датам складываются из столбцов с одной <c>ShiftDate</c>.
/// </summary>
public class MaterialDemandDto
{
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public DateTime Now { get; set; }
    public List<MaterialDemandColumnDto> Columns { get; set; } = new();

    /// <summary>Материалы всех заданий.</summary>
    public List<MaterialDemandGroupDto> Groups { get; set; } = new();
    /// <summary>То же с разбивкой по ТПА, по названию ТПА.</summary>
    public List<MaterialDemandImmDto> Imms { get; set; } = new();
    public List<MaterialDemandWarningDto> Warnings { get; set; } = new();
}

public class MaterialDemandColumnDto
{
    public DateOnly ShiftDate { get; set; }
    /// <summary>Номер смены; <c>null</c> — смен в графике нет, столбец — сутки завода.</summary>
    public int? ShiftNumber { get; set; }
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    /// <summary>Идущая смена: потребность только на оставшееся время.</summary>
    public bool IsCurrent { get; set; }
}

public class MaterialDemandAmountsDto
{
    /// <summary>Граммы по столбцам, в порядке <see cref="MaterialDemandDto.Columns"/>.</summary>
    public List<decimal> Grams { get; set; } = new();
    public decimal TotalGrams { get; set; }
}

public class MaterialDemandRowDto : MaterialDemandAmountsDto
{
    /// <summary><c>null</c> — «Материал не указан».</summary>
    public Guid? MaterialId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Article { get; set; }
    public bool IsActive { get; set; }
}

public class MaterialDemandGroupDto
{
    /// <summary><c>MaterialGroupTypes</c>.</summary>
    public string Type { get; set; } = string.Empty;
    public MaterialDemandAmountsDto Total { get; set; } = new();
    public List<MaterialDemandRowDto> Materials { get; set; } = new();
}

public class MaterialDemandImmDto
{
    public Guid ImmId { get; set; }
    public string ImmName { get; set; } = string.Empty;
    public List<MaterialDemandGroupDto> Groups { get; set; } = new();
}

public class MaterialDemandWarningDto
{
    public string Kind { get; set; } = string.Empty;
    public Guid TaskId { get; set; }
    public string ImmName { get; set; } = string.Empty;
    public string ProductFullArticle { get; set; } = string.Empty;
}
