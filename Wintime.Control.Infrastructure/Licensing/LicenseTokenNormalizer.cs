using System.Security.Cryptography;
using System.Text;

namespace Wintime.Control.Infrastructure.Licensing;

/// <summary>Нормализация 8.3: начальный BOM и внешние whitespace; SHA-256 от нормализованной строки.</summary>
public static class LicenseTokenNormalizer
{
    public static string Normalize(string raw) => raw.TrimStart('\uFEFF').Trim();

    public static string Sha256Hex(string normalized) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
}