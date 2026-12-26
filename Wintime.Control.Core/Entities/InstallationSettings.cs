namespace Wintime.Control.Core.Entities;

/// <summary>
/// Постоянный ID установки (CONN-04, 8.1). Одна строка Id = 1. Создаёт и сверяет только
/// migrations-runner из INSTALLATION_ID; API значение не генерирует и не меняет.
/// </summary>
public class InstallationSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public Guid InstallationId { get; set; }
}
