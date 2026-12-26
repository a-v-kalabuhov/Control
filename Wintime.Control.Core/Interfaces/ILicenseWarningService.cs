using Wintime.Control.Core.DTOs.Licensing;

namespace Wintime.Control.Core.Interfaces;

public interface ILicenseWarningService
{
    /// <summary>Пересчёт на каждый вызов (8.5). null — предупреждения нет.</summary>
    Task<LicenseWarningDto?> GetAsync(CancellationToken ct = default);
}
