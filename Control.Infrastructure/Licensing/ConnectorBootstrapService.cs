using Control.Core.Constants;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Licensing;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Licensing;

public interface IConnectorBootstrapService
{
    Task<BootstrapResponseDto> BuildAsync(Guid requestId, CancellationToken ct);
}

/// <summary>
/// Snapshot для USR-Modbus: все активные ТПА usr-modbus (в том числе нелицензированные), сохранённый JWT
/// или null. Snapshot не транзакционен — смешанное состояние сходится на следующем цикле.
/// </summary>
public sealed class ConnectorBootstrapService(ControlDbContext db, IInstallationContext installation,
    ILicensingService licensing) : IConnectorBootstrapService
{
    public async Task<BootstrapResponseDto> BuildAsync(Guid requestId, CancellationToken ct)
    {
        var machines = await db.Imms.AsNoTracking()
            .Where(i => i.IsActive && i.Template.ConnectorType == LicensedConnectorTypes.UsrModbus)
            .OrderBy(i => i.Id)
            .Select(i => new BootstrapMachineDto(i.Id, i.Name, i.ConnectorAlias))
            .ToListAsync(ct);
        return new BootstrapResponseDto(requestId, await installation.GetInstallationIdAsync(ct),
            await licensing.GetStoredTokenAsync(LicensedConnectorTypes.UsrModbus, ct), machines);
    }
}
