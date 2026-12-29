using Control.Core.Constants;
using Control.Core.DTOs.Licensing;

namespace Control.Core.Policies;

public enum LicenseStatusKind { Missing, Invalid, Expired, Valid }

/// <summary>Claims подлинной подписи. Недоверенные claims сюда не передаются.</summary>
public sealed record LicenseWarningClaims(IReadOnlyCollection<Guid> LicensedImmIds, DateOnly ExpiresOn,
    string TimeZone, DateTimeOffset ExpiresAt);

/// <summary>
/// Матрица 8.5, применяется к каждому типу отдельно. Активный набор A — активные ТПА этого типа в Control; U — A вне подписанного списка.
/// Приоритет: Blocked → UnlicensedImms → ExpiringSoon. Описывает только конфигурацию Control,
/// а не фактический polling коннектора.
/// </summary>
public static class LicenseWarningPolicy
{
    public static LicenseWarningDto? Evaluate(string connectorType, LicenseStatusKind status,
        LicenseWarningClaims? claims, IReadOnlyCollection<Guid> activeImmIds, DateTimeOffset now)
    {
        var configured = activeImmIds.Count;
        if (configured == 0) return null;

        int? unlicensed = claims is null ? null : activeImmIds.Count(id => !claims.LicensedImmIds.Contains(id));
        var expiresOn = claims?.ExpiresOn;
        var timeZone = claims?.TimeZone;
        var maxImms = claims?.LicensedImmIds.Count;

        if (status != LicenseStatusKind.Valid)
            return new LicenseWarningDto(connectorType, "Critical", status.ToString(), expiresOn, timeZone, maxImms,
                configured, unlicensed, false, null);

        if (claims is null) throw new ArgumentException("Для Valid обязательны claims подлинной подписи.", nameof(claims));
        var (soon, days) = LicenseTerm.Compute(claims.ExpiresAt, now);
        int? daysOrNull = soon ? days : null;

        if (unlicensed > 0)
            return new LicenseWarningDto(connectorType, "Warning", "UnlicensedImms", expiresOn, timeZone, maxImms,
                configured, unlicensed, soon, daysOrNull);
        if (soon)
            return new LicenseWarningDto(connectorType, "Warning", "ExpiringSoon", expiresOn, timeZone, maxImms,
                configured, unlicensed, true, days);
        return null;
    }

    /// <summary>Порядок показа (CONN-07, 8.2): сначала Critical, внутри — порядок <see cref="LicensedConnectorTypes.All"/>.</summary>
    public static IReadOnlyList<LicenseWarningDto> Order(IEnumerable<LicenseWarningDto> warnings)
    {
        var typeOrder = LicensedConnectorTypes.All.Select(t => t.Code).ToList();
        return warnings
            .OrderBy(w => w.Severity == "Critical" ? 0 : 1)
            .ThenBy(w => typeOrder.IndexOf(w.ConnectorType))
            .ToList();
    }
}
