using Control.Core.Constants;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Licensing;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Licensing;

public sealed class LicenseWarningService(ControlDbContext db, IInstallationContext installation,
    LicenseTokenValidator validator, TimeProvider time) : ILicenseWarningService
{
    public async Task<IReadOnlyList<LicenseWarningDto>> GetAsync(CancellationToken ct = default)
    {
        // Endpoint опрашивают все открытые браузеры раз в 60 с: ТПА и токены читаются одним запросом на все типы.
        var codes = LicensedConnectorTypes.All.Select(t => t.Code).ToList();
        var active = (await db.Imms.AsNoTracking()
                .Where(i => i.IsActive && i.Template.ConnectorType != null && codes.Contains(i.Template.ConnectorType))
                .Select(i => new { i.Id, i.Template.ConnectorType })
                .ToListAsync(ct))
            .ToLookup(i => i.ConnectorType!, i => i.Id);
        if (active.Count == 0) return [];

        var tokens = await db.ConnectorLicenses.AsNoTracking().Where(l => codes.Contains(l.ConnectorType))
            .ToDictionaryAsync(l => l.ConnectorType, l => l.Token, ct);
        var installationId = await installation.GetInstallationIdAsync(ct);
        var now = time.GetUtcNow();

        var warnings = new List<LicenseWarningDto>();
        foreach (var code in codes)
        {
            var check = validator.Validate(tokens.GetValueOrDefault(code), code, installationId, now);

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
            if (LicenseWarningPolicy.Evaluate(code, status, claims, active[code].ToList(), now) is { } warning)
                warnings.Add(warning);
        }
        return LicenseWarningPolicy.Order(warnings);
    }
}
