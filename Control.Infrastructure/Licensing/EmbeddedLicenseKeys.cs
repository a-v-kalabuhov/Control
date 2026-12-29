// Своя реализация правил лицензии; согласованность с закрытым пакетом коннекторов проверяют общие тест-векторы (ADR-0046).
using Control.Core.Constants;

namespace Control.Infrastructure.Licensing;

/// <summary>
/// Встроенный набор доверенных ключей поставщика (спека 5.2). Меняется только новой версией
/// приложения; ротация — добавить новый kid, позже удалить старый (обновлением Control и коннектора).
/// </summary>
public static class EmbeddedLicenseKeys
{
    public static IReadOnlyList<TrustedLicenseKey> All { get; } =
    [
        new("control-usr-modbus-2026-1", LicenseKeyRing.Es256, LicensedConnectorTypes.UsrModbus, "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE4D5jELlZCo93iwZ8JObXB3ibbE5BuzL+VcjVBBtLvoEkSq8OVKMWIgqNR6nTh9Nqyx3kA36SAVa5ayFLd6olpQ=="),
        new("control-kemro-opc-2026-1", LicenseKeyRing.Es256, LicensedConnectorTypes.KemroOpc, "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEwiqST3QWEkKWalJDsDLFHU+jR5oeqsPetOcrPq6dbgv5CmL/OxxWd8hldjyb05aXFzS1zPjNwGBeOTalLltF/g=="),
        new("control-opc-ua-2026-1", LicenseKeyRing.Es256, LicensedConnectorTypes.OpcUa, "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAERFo54roAUQwjjkj1QQeHVGIuW/9GE7JA9tK53333jZYwSbhvz2LRQRmGevwtfbHyCBFViqZL9B4lAQ0X7/gQ3A=="),
    ];

    public static LicenseKeyRing CreateRing() => new(All);
}
