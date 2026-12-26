namespace Wintime.Control.Core.DTOs.Licensing;

/// <summary>Предупреждение о лицензии USR-Modbus по данным Control (CONN-04, 8.5). Текст строит frontend.</summary>
public sealed record LicenseWarningDto(string Severity, string Reason, DateOnly? ExpiresOn, string? TimeZone,
    int? MaxImms, int ConfiguredImmCount, int? UnlicensedImmCount, bool ExpiringSoon, int? DaysRemaining);
