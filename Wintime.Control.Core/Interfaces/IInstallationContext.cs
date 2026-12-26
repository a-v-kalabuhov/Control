namespace Wintime.Control.Core.Interfaces;

/// <summary>ID установки из InstallationSettings (только чтение).</summary>
public interface IInstallationContext
{
    Task<Guid> GetInstallationIdAsync(CancellationToken ct = default);
}
