using Control.Core.Constants;
using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Control.Core.DTOs.Licensing;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Licensing;

/// <summary>CONN-04, 8.2–8.3; CONN-07, 8.2. Статус вычисляется из JWT и серверного времени при каждом чтении, по типам.</summary>
public sealed class LicensingService(ControlDbContext db, IInstallationContext installation,
    LicenseTokenValidator validator, TimeProvider time) : ILicensingService
{
    public async Task<string?> GetStoredTokenAsync(string connectorType, CancellationToken ct = default) =>
        await db.ConnectorLicenses.AsNoTracking().Where(l => l.ConnectorType == connectorType)
            .Select(l => l.Token).SingleOrDefaultAsync(ct);

    public async Task<LicensingOverviewDto> GetAsync(CancellationToken ct = default)
    {
        var installationId = await installation.GetInstallationIdAsync(ct);
        var codes = LicensedConnectorTypes.All.Select(t => t.Code).ToList();
        var rows = await db.ConnectorLicenses.AsNoTracking().Where(l => codes.Contains(l.ConnectorType))
            .ToDictionaryAsync(l => l.ConnectorType, ct);
        var active = await ActiveImmsAsync(codes, ct);
        var now = time.GetUtcNow();

        return new LicensingOverviewDto(installationId, codes.Select(code =>
        {
            var row = rows.GetValueOrDefault(code);
            return BuildState(code, row?.Token, row?.UploadedAtUtc, installationId, now, active[code].ToList());
        }).ToList());
    }

    public async Task<LicensePreviewDto> PreviewAsync(string connectorType, string rawToken, CancellationToken ct = default)
    {
        var candidate = LicenseTokenNormalizer.Normalize(rawToken);
        var installationId = await installation.GetInstallationIdAsync(ct);
        var now = time.GetUtcNow();
        var check = validator.Validate(candidate, connectorType, installationId, now);
        var status = check.Status == LicenseTokenStatus.Missing ? LicenseTokenStatus.Invalid : check.Status;

        var current = await GetStoredTokenAsync(connectorType, ct);
        LicenseClaims? currentClaims = null;
        if (current is not null && validator.TryReadAuthentic(current, out var cc, out _)) currentClaims = cc;

        var active = (await ActiveImmsAsync([connectorType], ct))[connectorType].ToList();
        var (soon, days) = status == LicenseTokenStatus.Valid ? Term(check.Claims!, now) : (false, (int?)null);

        // Подлинная лицензия чужого типа: отличия и наборы ТПА этого типа к ней не относятся.
        var comparable = IsForeignType(check.Claims, connectorType) ? null : check.Claims;
        LicenseDiffDto? diff = null;
        if (comparable is { } nc)
        {
            var oldIds = currentClaims?.LicensedImmIds.ToHashSet() ?? [];
            var names = await ImmNamesAsync(oldIds.Union(nc.LicensedImmIds).ToList(), ct);
            var added = nc.LicensedImmIds.Where(id => !oldIds.Contains(id)).Select(id => Ref(id, names)).ToList();
            var removed = oldIds.Where(id => !nc.LicensedImmIds.Contains(id)).Select(id => Ref(id, names)).ToList();
            diff = new LicenseDiffDto(currentClaims?.CustomerName, nc.CustomerName, currentClaims?.Jti, nc.Jti,
                currentClaims?.ExpiresOn, nc.ExpiresOn, currentClaims?.TimeZone, nc.TimeZone, added, removed,
                ShortensTerm: currentClaims is not null && nc.ExpiresAt < currentClaims.ExpiresAt,
                ReducesImms: removed.Count > 0);
        }

        var (unlicensed, inactive) = Sets(comparable, active);
        return new LicensePreviewDto(status.ToString(), Reason(check, connectorType), ToDto(check.Claims), soon, days, diff,
            LicenseTokenNormalizer.Sha256Hex(candidate),
            current is null ? null : LicenseTokenNormalizer.Sha256Hex(current),
            active.Count, unlicensed, comparable is null ? null : unlicensed.Count, inactive);
    }

    public async Task<ConfirmLicenseResult> ConfirmAsync(string connectorType, string rawToken, string candidateSha256,
        string? baseSha256, string? userId, CancellationToken ct = default)
    {
        var candidate = LicenseTokenNormalizer.Normalize(rawToken);
        if (!string.Equals(LicenseTokenNormalizer.Sha256Hex(candidate), candidateSha256, StringComparison.OrdinalIgnoreCase))
            return Mismatch("Файл изменился после предпросмотра — выполните предпросмотр заново.");
        var expectedBase = string.IsNullOrEmpty(baseSha256) ? null : baseSha256.ToLowerInvariant();

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Mutex подтверждений (8.1): работает и при первой загрузке, когда строки лицензии нет.
        await db.Database.ExecuteSqlRawAsync(
            "SELECT 1 FROM \"InstallationSettings\" WHERE \"Id\" = 1 FOR UPDATE", ct);

        var row = await db.ConnectorLicenses.SingleOrDefaultAsync(l => l.ConnectorType == connectorType, ct);
        var actualBase = row is null ? null : LicenseTokenNormalizer.Sha256Hex(row.Token);
        if (actualBase != expectedBase)
        {
            await tx.RollbackAsync(ct);
            return Mismatch("Лицензию уже заменили после предпросмотра — выполните предпросмотр заново.");
        }

        var installationId = await installation.GetInstallationIdAsync(ct);
        var check = validator.Validate(candidate, connectorType, installationId, time.GetUtcNow()); // now — после ожидания mutex
        if (check.Status != LicenseTokenStatus.Valid)
        {
            await tx.RollbackAsync(ct);
            return new ConfirmLicenseResult(ConfirmLicenseOutcome.Rejected, null,
                $"Подтвердить можно только действующую лицензию ({check.Status}: {Reason(check, connectorType)}).");
        }

        var nowUtc = time.GetUtcNow().UtcDateTime;
        if (row is null)
            db.ConnectorLicenses.Add(new ConnectorLicense
                { ConnectorType = connectorType, Token = candidate, UploadedAtUtc = nowUtc, UploadedById = userId });
        else
        {
            row.Token = candidate;
            row.UploadedAtUtc = nowUtc;
            row.UploadedById = userId;
        }

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            await tx.RollbackAsync(ct);
            return Mismatch("Лицензию уже загрузили параллельно — выполните предпросмотр заново.");
        }

        var active = (await ActiveImmsAsync([connectorType], ct))[connectorType].ToList();
        return new ConfirmLicenseResult(ConfirmLicenseOutcome.Ok,
            BuildState(connectorType, candidate, nowUtc, installationId, time.GetUtcNow(), active), null);
    }

    private ConnectorLicenseStateDto BuildState(string connectorType, string? token, DateTime? uploadedAt,
        Guid installationId, DateTimeOffset now, List<ImmRefDto> active)
    {
        var check = validator.Validate(token, connectorType, installationId, now);
        var (unlicensed, inactive) = Sets(check.Claims, active);
        var valid = check.Status == LicenseTokenStatus.Valid;
        var (soon, days) = valid ? Term(check.Claims!, now) : (false, (int?)null);

        return new ConnectorLicenseStateDto(connectorType, valid ? "Valid" : "Blocked", valid ? null : check.Status.ToString(),
            ToDto(check.Claims), active.Count, unlicensed, check.Claims is null ? null : unlicensed.Count, inactive,
            soon, days, uploadedAt);
    }

    private static bool IsForeignType(LicenseClaims? claims, string connectorType) =>
        claims is not null && !string.Equals(claims.ConnectorType, connectorType, StringComparison.Ordinal);

    /// <summary>Причина для пользователя: чужой тип называется названиями из списка типов, а не кодами валидатора.</summary>
    private static string? Reason(LicenseCheckResult check, string connectorType) =>
        IsForeignType(check.Claims, connectorType)
            ? $"Лицензия для коннектора «{DisplayName(check.Claims!.ConnectorType)}», ожидается «{DisplayName(connectorType)}»."
            : check.Reason;

    private static string DisplayName(string code) => LicensedConnectorTypes.Find(code)?.DisplayName ?? code;

    /// <summary>Активные ТПА указанных типов по коду типа, внутри типа — по названию.</summary>
    private async Task<ILookup<string, ImmRefDto>> ActiveImmsAsync(List<string> connectorTypes, CancellationToken ct)
    {
        var imms = await db.Imms.AsNoTracking()
            .Where(i => i.IsActive && connectorTypes.Contains(i.Template.ConnectorType!))
            .OrderBy(i => i.Name)
            .Select(i => new { i.Id, i.Name, i.Template.ConnectorType })
            .ToListAsync(ct);
        return imms.ToLookup(i => i.ConnectorType!, i => new ImmRefDto(i.Id, i.Name));
    }

    /// <summary>Названия всех известных ТПА (включая архивные и других коннекторов) для отличий лицензий (спека 9.1).</summary>
    private Task<Dictionary<Guid, string>> ImmNamesAsync(List<Guid> ids, CancellationToken ct) =>
        db.Imms.AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.Name, ct);

    /// <summary>U — активные вне списка; «неактивные» — подписанные ID без активного ТПА. Только для подлинной подписи.</summary>
    private static (List<ImmRefDto> Unlicensed, List<Guid> Inactive) Sets(LicenseClaims? claims, List<ImmRefDto> active)
    {
        if (claims is null) return ([], []);
        var listed = claims.LicensedImmIds.ToHashSet();
        var activeIds = active.Select(a => a.Id).ToHashSet();
        return (active.Where(a => !listed.Contains(a.Id)).ToList(),
                claims.LicensedImmIds.Where(id => !activeIds.Contains(id)).ToList());
    }

    private static (bool, int?) Term(LicenseClaims c, DateTimeOffset now)
    {
        var (soon, days) = LicenseTerm.Compute(c.ExpiresAt, now);
        return (soon, days);
    }

    private static ImmRefDto Ref(Guid id, Dictionary<Guid, string> names) =>
        new(id, names.TryGetValue(id, out var n) ? n : "");

    private static LicenseClaimsDto? ToDto(LicenseClaims? c) => c is null ? null :
        new(c.Kid, c.Jti, c.CustomerName, c.ExpiresOn, c.TimeZone, c.ExpiresAt, c.IssuedAt,
            c.LicensedImmIds, c.LicensedImmIds.Count);

    private static ConfirmLicenseResult Mismatch(string message) =>
        new(ConfirmLicenseOutcome.PreviewMismatch, null, message);
}
