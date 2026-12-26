// Копия Wintime.Connector.UsrModbus.Licensing (CONN-04, фаза 1). Менять синхронно в обоих репозиториях; совпадение проверяют общие тест-векторы.
using System.Security.Cryptography;

namespace Wintime.Control.Infrastructure.Licensing;

/// <summary>Доверенный публичный ключ: kid, алгоритм (только ES256), P-256 в base64 SPKI.</summary>
public sealed record TrustedLicenseKey(string Kid, string Algorithm, string SpkiBase64);

/// <summary>
/// Проверенный набор доверенных ключей (спека 5.2). Строится только из кода
/// (<see cref="EmbeddedLicenseKeys"/> или тестовый набор) — никогда из конфигурации, JWT, MQTT или файлов.
/// </summary>
public sealed class LicenseKeyRing
{
    public const string Es256 = "ES256";
    private const string P256Oid = "1.2.840.10045.3.1.7";

    private readonly Dictionary<string, ECDsa> _keys = new(StringComparer.Ordinal);

    public LicenseKeyRing(IEnumerable<TrustedLicenseKey> keys)
    {
        foreach (var k in keys)
        {
            if (string.IsNullOrWhiteSpace(k.Kid))
                throw new ArgumentException("Пустой kid в наборе ключей.");
            if (!string.Equals(k.Algorithm, Es256, StringComparison.Ordinal))
                throw new ArgumentException($"Ключ '{k.Kid}': алгоритм '{k.Algorithm}', допустим только ES256.");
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
            _keys.Add(k.Kid, ec);
        }
    }

    public IReadOnlyCollection<string> Kids => _keys.Keys;

    public bool TryGet(string kid, out ECDsa key) => _keys.TryGetValue(kid, out key!);
}
