// Копия Wintime.Connector.UsrModbus.Licensing (CONN-04, фаза 1). Менять синхронно в обоих репозиториях; совпадение проверяют общие тест-векторы.
namespace Wintime.Control.Infrastructure.Licensing;

/// <summary>
/// Встроенный набор доверенных ключей поставщика (спека 5.2). Меняется только новой версией
/// приложения; ротация — добавить новый kid, позже удалить старый (обновлением Control и коннектора).
/// </summary>
public static class EmbeddedLicenseKeys
{
    public static IReadOnlyList<TrustedLicenseKey> All { get; } =
    [
        new("wintime-usr-modbus-2026-1", LicenseKeyRing.Es256, "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE4D5jELlZCo93iwZ8JObXB3ibbE5BuzL+VcjVBBtLvoEkSq8OVKMWIgqNR6nTh9Nqyx3kA36SAVa5ayFLd6olpQ=="),
    ];

    public static LicenseKeyRing CreateRing() => new(All);
}
