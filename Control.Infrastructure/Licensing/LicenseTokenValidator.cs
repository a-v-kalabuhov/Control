// Своя реализация правил лицензии; согласованность с закрытым пакетом коннекторов проверяют общие тест-векторы (ADR-0046).
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Control.Infrastructure.Licensing;

public enum LicenseTokenStatus { Missing, Invalid, Expired, Valid }

/// <summary>Claims подлинной (подпись проверена) лицензии. Exp — единственный авторитетный момент окончания.</summary>
public sealed record LicenseClaims(
    string Kid, int Ver, string Jti, Guid InstallationId, string ConnectorType,
    IReadOnlyList<Guid> LicensedImmIds, string? CustomerName, DateOnly ExpiresOn, string TimeZone,
    DateTimeOffset ExpiresAt, DateTimeOffset IssuedAt);

/// <summary>Результат проверки. Claims != null ⇔ подпись и формат claims проверены (этап 1).</summary>
public sealed record LicenseCheckResult(LicenseTokenStatus Status, LicenseClaims? Claims, string? Reason)
{
    /// <summary>
    /// <see cref="SignatureVerified"/> истинно, только когда проверены подпись И формат/версия claims
    /// (корректно подписанный токен с неподдерживаемой <c>ver</c> даёт false).
    /// </summary>
    public bool SignatureVerified => Claims is not null;
}

/// <summary>
/// Двухэтапная проверка JWT лицензии (спека 5.1). Этап 1 — подпись, kid, alg, формат claims и их тип
/// коннектора против типа ключа, без учёта времени. Этап 2 — привязка (ожидаемый тип, installation_id)
/// и срок now &lt; exp без допуска.
/// Библиотечная проверка lifetime не используется; iat/nbf в разрешении не участвуют;
/// tzdb не читается; claims берутся из исходного JSON payload с проверкой типов.
/// </summary>
public sealed class LicenseTokenValidator
{
    private const int MaxCustomerName = 200;
    private const int MaxTimeZone = 100;

    private readonly LicenseKeyRing _keys;

    public LicenseTokenValidator(LicenseKeyRing keys) => _keys = keys;

    public LicenseCheckResult Validate(string? token, string expectedConnectorType, Guid expectedInstallationId,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new(LicenseTokenStatus.Missing, null, "Лицензия отсутствует.");
        if (!TryReadAuthentic(token, out var claims, out var reason))
            return new(LicenseTokenStatus.Invalid, null, reason);
        if (!string.Equals(claims!.ConnectorType, expectedConnectorType, StringComparison.Ordinal))
            return new(LicenseTokenStatus.Invalid, claims,
                $"Лицензия для коннектора '{claims.ConnectorType}', ожидается '{expectedConnectorType}'.");
        if (expectedInstallationId == Guid.Empty || claims.InstallationId != expectedInstallationId)
            return new(LicenseTokenStatus.Invalid, claims, "Лицензия выпущена для другой установки.");
        if (now >= claims.ExpiresAt)
            return new(LicenseTokenStatus.Expired, claims, "Срок лицензии истёк.");
        return new(LicenseTokenStatus.Valid, claims, null);
    }

    /// <summary>Этап 1: подпись, заголовок, обязательные claims, их формат и тип ключа. Время не учитывается.</summary>
    public bool TryReadAuthentic(string token, out LicenseClaims? claims, out string? reason)
    {
        claims = null;
        var parts = token.Trim().Split('.');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0))
            return Fail("Неверный формат compact JWS.", out reason);
        if (!Base64Url.TryDecode(parts[0], out var headerBytes) ||
            !Base64Url.TryDecode(parts[1], out var payloadBytes) ||
            !Base64Url.TryDecode(parts[2], out var signature))
            return Fail("Неверный base64url.", out reason);

        string kid;
        try
        {
            using var header = JsonDocument.Parse(headerBytes);
            var h = header.RootElement;
            if (h.ValueKind != JsonValueKind.Object) return Fail("Заголовок не объект.", out reason);
            if (Str(h, "alg") != LicenseKeyRing.Es256) return Fail("Алгоритм не ES256.", out reason);
            if (Str(h, "typ") != "JWT") return Fail("typ не JWT.", out reason);
            kid = Str(h, "kid") ?? "";
            if (kid.Length == 0) return Fail("Нет kid.", out reason);
        }
        catch (JsonException) { return Fail("Заголовок не JSON.", out reason); }

        if (!_keys.TryGet(kid, out var key, out var keyType)) return Fail($"Неизвестный kid '{kid}'.", out reason);
        if (signature.Length != 64) return Fail("Неверная длина подписи ES256.", out reason);
        var signingInput = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        // Кольцо отдаёт общий ECDsa, а члены экземпляра .NET не документированы как потокобезопасные;
        // Control использует кольцо как singleton при параллельных запросах.
        bool signatureOk;
        lock (key) { signatureOk = key.VerifyData(signingInput, signature, HashAlgorithmName.SHA256); }
        if (!signatureOk)
            return Fail("Подпись не прошла проверку.", out reason);

        try
        {
            using var payload = JsonDocument.Parse(payloadBytes);
            if (!TryReadClaims(payload.RootElement, kid, out var read, out reason))
                return false;
            if (!string.Equals(read!.ConnectorType, keyType, StringComparison.Ordinal))
                return Fail($"Ключ '{kid}' предназначен для '{keyType}', а connector_type = '{read.ConnectorType}'.", out reason);
            claims = read;
            return true;
        }
        catch (JsonException) { return Fail("Payload не JSON.", out reason); }
    }

    private static bool TryReadClaims(JsonElement p, string kid, out LicenseClaims? claims, out string? reason)
    {
        claims = null;
        if (p.ValueKind != JsonValueKind.Object) return Fail("Payload не объект.", out reason);

        if (!TryInt64(p, "ver", out var ver) || ver != 1) return Fail("ver должен быть 1.", out reason);
        var jti = Str(p, "jti");
        if (string.IsNullOrWhiteSpace(jti)) return Fail("Нет jti.", out reason);
        if (!TryGuid(Str(p, "installation_id"), out var installationId))
            return Fail("installation_id не GUID.", out reason);
        var connectorType = Str(p, "connector_type");
        if (string.IsNullOrWhiteSpace(connectorType)) return Fail("Нет connector_type.", out reason);

        if (!p.TryGetProperty("licensed_imm_ids", out var ids) || ids.ValueKind != JsonValueKind.Array ||
            ids.GetArrayLength() == 0)
            return Fail("licensed_imm_ids должен быть непустым массивом.", out reason);
        var list = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (var item in ids.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !TryGuid(item.GetString(), out var g))
                return Fail("licensed_imm_ids содержит не GUID.", out reason);
            if (!seen.Add(g)) return Fail("licensed_imm_ids содержит повтор.", out reason);
            list.Add(g);
        }

        string? customer = null;
        if (p.TryGetProperty("customer_name", out var c) && c.ValueKind != JsonValueKind.Null)
        {
            if (c.ValueKind != JsonValueKind.String || c.GetString()!.Length > MaxCustomerName)
                return Fail("customer_name: строка до 200 символов.", out reason);
            customer = c.GetString();
        }

        if (!DateOnly.TryParseExact(Str(p, "expires_on"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var expiresOn))
            return Fail("expires_on не YYYY-MM-DD.", out reason);
        var tz = Str(p, "time_zone");
        if (string.IsNullOrWhiteSpace(tz) || tz.Length > MaxTimeZone)
            return Fail("time_zone: непустая строка до 100 символов.", out reason);

        if (!TryInt64(p, "exp", out var exp) || !TryUnix(exp, out var expAt))
            return Fail("exp не целое NumericDate.", out reason);
        if (!TryInt64(p, "iat", out var iat) || !TryUnix(iat, out var iatAt))
            return Fail("iat не целое NumericDate.", out reason);

        claims = new LicenseClaims(kid, (int)ver, jti!, installationId, connectorType!, list, customer,
            expiresOn, tz!, expAt, iatAt);
        reason = null;
        return true;
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Целое NumericDate: 1.5, 1.0, 1e3 и строки отклоняются (TryGetInt64 не принимает дробную запись).
    private static bool TryInt64(JsonElement o, string name, out long value)
    {
        value = 0;
        return o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number &&
               v.TryGetInt64(out value) && !v.GetRawText().Contains('.') &&
               !v.GetRawText().Contains('e', StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryUnix(long seconds, out DateTimeOffset value)
    {
        value = default;
        try { value = DateTimeOffset.FromUnixTimeSeconds(seconds); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private static bool TryGuid(string? s, out Guid g) =>
        Guid.TryParseExact(s, "D", out g) && g != Guid.Empty;

    private static bool Fail(string message, out string? reason) { reason = message; return false; }
}
