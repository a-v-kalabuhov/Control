using System.Security.Cryptography;
using System.Text;

namespace Control.Core.MobileDevices;

/// <summary>Ключ мобильного устройства: в БД хранится только его отпечаток.</summary>
public static class MobileDeviceKey
{
    public const int MinLength = 43;
    public const int MaxLength = 128;

    public static string Hash(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
