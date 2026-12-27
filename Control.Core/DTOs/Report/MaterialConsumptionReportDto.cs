namespace Control.Core.DTOs.Report;

/// <summary>Типы групп материалов отчёта о расходе (BL-57).</summary>
public static class MaterialGroupTypes
{
    public const string Plastic = "plastic";
    public const string Colorant = "colorant";
    public const string Unspecified = "unspecified";
}

/// <summary>Виды предупреждений отчёта о расходе материалов.</summary>
public static class MaterialReportWarningKinds
{
    public const string NoRecipe = "noRecipe";
    public const string PlasticSumBelow100 = "plasticSumBelow100";
    public const string PlasticSumAbove100 = "plasticSumAbove100";
    public const string ClosedOutputMismatch = "closedOutputMismatch";
}

/// <summary>Отчёт о расходе материалов. Массы — в граммах без округления, проценты — числом процентов.</summary>
public class MaterialConsumptionReportDto
{
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public int UnclosedShiftCount { get; set; }
    public List<MaterialConsumptionGroupDto> Groups { get; set; } = new();
    public List<MaterialDeviationDto> Deviations { get; set; } = new();
    public List<MaterialReportWarningDto> Warnings { get; set; } = new();
}

public class MaterialConsumptionAmountsDto
{
    public decimal PlanGrams { get; set; }
    public decimal FactGrams { get; set; }
    public decimal PreliminaryGrams { get; set; }
    public decimal DeviationGrams { get; set; }
    public decimal? DeviationPercent { get; set; }
}

public class MaterialConsumptionGroupDto
{
    public string Type { get; set; } = string.Empty;
    public MaterialConsumptionAmountsDto Total { get; set; } = new();
    public List<MaterialConsumptionRowDto> Materials { get; set; } = new();
}

public class MaterialConsumptionRowDto : MaterialConsumptionAmountsDto
{
    public Guid? MaterialId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Article { get; set; }
    public bool IsActive { get; set; }
}

/// <summary>Узел дерева отклонений от нормы по материалу (только закрытые смены).</summary>
public class MaterialDeviationDto
{
    public Guid? MaterialId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Article { get; set; }
    public bool IsActive { get; set; }
    public decimal OverrunGrams { get; set; }
    public decimal? OverrunPercent { get; set; }
    public List<ProductDeviationDto> Products { get; set; } = new();
}

public class DeviationNumbersDto
{
    public long PlanQuantity { get; set; }
    public long FactQuantity { get; set; }
    public decimal NormGramsPerPart { get; set; }
    public decimal FactGramsPerPart { get; set; }
    public decimal OverrunGrams { get; set; }
    public decimal? OverrunPercent { get; set; }
}

public class ProductDeviationDto : DeviationNumbersDto
{
    public Guid ProductId { get; set; }
    public string ProductFullArticle { get; set; } = string.Empty;
    public List<TaskDeviationDto> Tasks { get; set; } = new();
}

public class TaskDeviationDto : DeviationNumbersDto
{
    public Guid TaskId { get; set; }
    public string ImmName { get; set; } = string.Empty;
    public DateOnly ReleaseFrom { get; set; }
    public DateOnly ReleaseTo { get; set; }
    public bool HasManualOutput { get; set; }
    public long AutomaticQuantity { get; set; }
}

public class MaterialReportWarningDto
{
    public string Kind { get; set; } = string.Empty;
    public Guid TaskId { get; set; }
    public string ImmName { get; set; } = string.Empty;
    public string ProductFullArticle { get; set; } = string.Empty;

    // Следующие четыре поля заполнены только у closedOutputMismatch.
    public DateOnly? ShiftDate { get; set; }
    public int? ShiftNumber { get; set; }
    public int? ReportQuantity { get; set; }
    public int? CyclesQuantity { get; set; }
}
