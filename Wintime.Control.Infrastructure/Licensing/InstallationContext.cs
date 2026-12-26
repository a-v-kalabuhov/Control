using Microsoft.EntityFrameworkCore;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Infrastructure.Licensing;

public sealed class InstallationContext(ControlDbContext db) : IInstallationContext
{
    public async Task<Guid> GetInstallationIdAsync(CancellationToken ct = default)
    {
        var id = await db.InstallationSettings.AsNoTracking().Select(s => s.InstallationId).SingleOrDefaultAsync(ct);
        if (id == Guid.Empty)
            throw new InvalidOperationException(
                "InstallationSettings пуст: запустите Wintime.Control.Migrations с Installation__Id.");
        return id;
    }
}
