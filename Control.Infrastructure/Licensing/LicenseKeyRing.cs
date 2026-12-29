// Своя реализация правил лицензии; согласованность с закрытым пакетом коннекторов проверяют общие тест-векторы (ADR-0046).
using System.Security.Cryptography;
using Control.Core.Constants;

namespace Control.Infrastructure.Licensing;

/// <summary>Доверенный публичный ключ: kid, алгоритм (только ES256), тип коннектора, P-256 в base64 SPKI.</summary>
public sealed record TrustedLicenseKey(string Kid, string Algorithm, string ConnectorType, string SpkiBase64);

/// <summary>
/// Проверенный набор доверенных ключей (спека 5.2). Строится только из кода
/// (<see cref="EmbeddedLicenseKeys"/> или тестовый набор) — никогда из конфигурации, JWT, MQTT или файлов.
/// </summary>
public sealed class LicenseKeyRing
{
    public const string Es256 = "ES256";
    private const string P256Oid = "1.2.840.10045.3.1.7";

    private readonly Dictionary<string, (ECDsa Key, string ConnectorType)> _keys = new(StringComparer.Ordinal);

    public LicenseKeyRing(IEnumerable<TrustedLicenseKey> keys)
    {
        foreach (var k in keys)
        {
            if (string.IsNullOrWhiteSpace(k.Kid))
                throw new ArgumentException("Пустой kid в наборе ключей.");
            if (!string.Equals(k.Algorithm, Es256, StringComparison.Ordinal))
                throw new ArgumentException($"Ключ '{k.Kid}': алгоритм '{k.Algorithm}', допустим только ES256.");
            if (LicensedConnectorTypes.Find(k.ConnectorType) is null)
                throw new ArgumentException($"Ключ '{k.Kid}': неизвестный тип коннектора '{k.ConnectorType}'.");
            if (_keys.ContainsKey(k.Kid))
                throw new ArgumentException($"Повторный kid '{k.Kid}'.");

            var ec = ECDsa.Create();
            try
            {
                var bytes = Convert.FromBase64String(k.SpkiBase64);
                ec.ImportSubjectPublicKeyInfo(bytes, out var bytesRead);
                if (bytesRead != bytes.Length)
                    throw new CryptographicException("Лишние байты после SubjectPublicKeyInfo.");
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                ec.Dispose();
                throw new ArgumentException($"Ключ '{k.Kid}': не EC SubjectPublicKeyInfo.", ex);
            }
            if (ec.ExportParameters(false).Curve.Oid?.Value != P256Oid)
            {
                ec.Dispose();
                throw new ArgumentException($"Ключ '{k.Kid}': кривая не P-256.");
            }
            _keys.Add(k.Kid, (ec, k.ConnectorType));
        }
    }

    public IReadOnlyCollection<string> Kids => _keys.Keys;

    /// <summary>Ключ и тип коннектора, лицензии которого он вправе подписывать.</summary>
    public bool TryGet(string kid, out ECDsa key, out string connectorType)
    {
        var found = _keys.TryGetValue(kid, out var entry);
        (key, connectorType) = entry;
        return found;
    }
}
