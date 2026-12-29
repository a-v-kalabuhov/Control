using Control.Core.Constants;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Licensing;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Licensing;

public sealed class LicenseWarningService(ControlDbContext db, IInstallationContext installation,
    ILicensingService licensing, LicenseTokenValidator validator, TimeProvider time) : ILicenseWarningService
{
    public async Task<LicenseWarningDto?> GetAsync(CancellationToken ct = default)
    {
        var active = await db.Imms.AsNoTracking()
            .Where(i => i.IsActive && i.Template.ConnectorType == LicensedConnectorTypes.UsrModbus)
            .Select(i => i.Id)
            .ToListAsync(ct);
        if (active.Count == 0) return null;

        var now = time.GetUtcNow();
        var check = validator.Validate(await licensing.GetStoredTokenAsync(LicensedConnectorTypes.UsrModbus, ct), LicensedConnectorTypes.UsrModbus,
            await installation.GetInstallationIdAsync(ct), now);

        // check.Claims != null только при подлинной подписи (LicenseCheckResult.SignatureVerified).
        var claims = check.Claims is { } c
            ? new LicenseWarningClaims(c.LicensedImmIds, c.ExpiresOn, c.TimeZone, c.ExpiresAt)
            : null;
        var status = check.Status switch
        {
            LicenseTokenStatus.Missing => LicenseStatusKind.Missing,
            LicenseTokenStatus.Expired => LicenseStatusKind.Expired,
            LicenseTokenStatus.Valid => LicenseStatusKind.Valid,
            _ => LicenseStatusKind.Invalid,
        };
        return LicenseWarningPolicy.Evaluate(status, claims, active, now);
    }
}
