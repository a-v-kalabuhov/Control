namespace Control.Core.DTOs.Licensing;

/// <summary>Предупреждение о лицензии одного типа коннектора по данным Control (CONN-04, 8.5; CONN-07, 8.2). Текст строит frontend.</summary>
public sealed record LicenseWarningDto(string ConnectorType, string Severity, string Reason, DateOnly? ExpiresOn, string? TimeZone,
    int? MaxImms, int ConfiguredImmCount, int? UnlicensedImmCount, bool ExpiringSoon, int? DaysRemaining);
