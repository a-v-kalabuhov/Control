using System.Text.Json;
using Control.Core.Constants;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Licensing;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Licensing;

public interface IConnectorBootstrapService
{
    Task<BootstrapResponseDto> BuildAsync(LicensedConnectorType type, Guid requestId, CancellationToken ct);
}

/// <summary>
/// Snapshot для коннектора одного типа: все активные ТПА этого типа (в том числе нелицензированные), сохранённый JWT
/// или null. Snapshot не транзакционен — смешанное состояние сходится на следующем цикле.
/// </summary>
public sealed class ConnectorBootstrapService(ControlDbContext db, IInstallationContext installation,
    ILicensingService licensing) : IConnectorBootstrapService
{
    // Элемент лежит в ответе на третьем уровне (ответ → machines → ТПА), а общий предел глубины JSON — 64.
    private static readonly JsonDocumentOptions TemplateOptions = new() { MaxDepth = 61 };
    private static readonly JsonElement NullElement = JsonSerializer.SerializeToElement<object?>(null);

    public async Task<BootstrapResponseDto> BuildAsync(LicensedConnectorType type, Guid requestId, CancellationToken ct)
    {
        return new BootstrapResponseDto(requestId, await installation.GetInstallationIdAsync(ct),
            await licensing.GetStoredTokenAsync(type.Code, ct), await GetMachinesAsync(type, ct));
    }

    private async Task<List<BootstrapMachineDto>> GetMachinesAsync(LicensedConnectorType type, CancellationToken ct)
    {
        var imms = db.Imms.AsNoTracking()
            .Where(i => i.IsActive && i.Template.ConnectorType == type.Code)
            .OrderBy(i => i.Id);

        if (!type.SendsTemplateConfig)
        {
            var plain = await imms.Select(i => new { i.Id, i.Name, i.ConnectorAlias }).ToListAsync(ct);
            return plain.Select(i => new BootstrapMachineDto(i.Id, i.Name, i.ConnectorAlias)).ToList();
        }

        var withConfig = await imms.Select(i => new { i.Id, i.Name, i.ConnectorAlias, i.Template.JsonConfig })
            .ToListAsync(ct);
        return withConfig
            .Select(i => new BootstrapMachineDto(i.Id, i.Name, i.ConnectorAlias, ParseTemplate(i.JsonConfig)))
            .ToList();
    }

    /// <summary>
    /// Не JSON, не объект или не записывается в ответ — элемент null: один плохой шаблон не ломает ответ.
    /// </summary>
    private static JsonElement ParseTemplate(string jsonConfig)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonConfig, TemplateOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return NullElement;
            // Разбор не проверяет непарные суррогаты (\ud800), а запись проверяет — пробуем записать заранее.
            JsonSerializer.SerializeToUtf8Bytes(doc.RootElement);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return NullElement;
        }
    }
}
