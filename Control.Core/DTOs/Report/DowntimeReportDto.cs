namespace Control.Core.DTOs.Report;

/// <summary>Сводка отчёта «Анализ простоев».</summary>
public class DowntimeReportDto
{
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }

    /// <summary>Момент расчёта (UTC, целые секунды); передаётся в запрос деталей.</summary>
    public DateTime AsOf { get; set; }

    public long Seconds { get; set; }
    public int EventCount { get; set; }
    public List<DowntimeReportReasonDto> Reasons { get; set; } = new();
}

public class DowntimeReportReasonDto
{
    /// <summary>null — причина не указана.</summary>
    public Guid? ReasonId { get; set; }
    public string? ReasonName { get; set; }
    public long Seconds { get; set; }
    public int EventCount { get; set; }
}

/// <summary>Детали одной причины: ТПА и их простои.</summary>
public class DowntimeReportDetailsDto
{
    public Guid? ReasonId { get; set; }
    public long Seconds { get; set; }
    public int EventCount { get; set; }
    public List<DowntimeReportImmDto> Imms { get; set; } = new();
}

public class DowntimeReportImmDto
{
    public Guid ImmId { get; set; }
    public string ImmName { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public long Seconds { get; set; }
    public int EventCount { get; set; }
    public List<DowntimeReportEventDto> Events { get; set; } = new();
}

public class DowntimeReportEventDto
{
    public Guid Id { get; set; }

    /// <summary>Настоящее начало простоя (UTC), а не обрезанное периодом.</summary>
    public DateTime StartTime { get; set; }

    /// <summary>null — простой ещё идёт.</summary>
    public DateTime? EndTime { get; set; }

    /// <summary>Засчитанные простою секунды внутри периода.</summary>
    public long Seconds { get; set; }

    /// <summary>ФИО литейщиков.</summary>
    public List<string> Operators { get; set; } = new();
}

/// <summary>Литейщик в фильтре отчёта.</summary>
public class DowntimeReportOperatorDto
{
    public string Id { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public bool IsActive { get; set; }
}
