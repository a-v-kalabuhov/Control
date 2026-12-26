namespace Wintime.Control.Core.DTOs.Licensing;

public sealed record BootstrapMachineDto(Guid ImmId, string ImmName, string? ConnectorAlias);

/// <summary>Служебный ответ USR-Modbus (CONN-04, 8.4). Рассчитанного разрешения нет — его считает коннектор.</summary>
public sealed record BootstrapResponseDto(Guid RequestId, Guid InstallationId, string? Token,
    IReadOnlyList<BootstrapMachineDto> Machines);
