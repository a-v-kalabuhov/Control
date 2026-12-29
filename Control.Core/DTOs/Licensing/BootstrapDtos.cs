using System.Text.Json;
using System.Text.Json.Serialization;

namespace Control.Core.DTOs.Licensing;

/// <param name="TemplateConfig">
/// Настройки шаблона для KEBA и OPC UA. Значение по умолчанию (Undefined) — поля в ответе нет;
/// элемент null — <c>"templateConfig": null</c> (настройки шаблона не разобраны).
/// </param>
public sealed record BootstrapMachineDto(Guid ImmId, string ImmName, string? ConnectorAlias,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement TemplateConfig = default);

/// <summary>Служебный ответ коннектору (CONN-04, 8.4). Рассчитанного разрешения нет — его считает коннектор.</summary>
public sealed record BootstrapResponseDto(Guid RequestId, Guid InstallationId, string? Token,
    IReadOnlyList<BootstrapMachineDto> Machines);
