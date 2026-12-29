using Control.Core.DTOs.Licensing;

namespace Control.Core.Interfaces;

public interface ILicenseWarningService
{
    /// <summary>Пересчёт на каждый вызов (8.5), по одной строке на проблемный тип. Пустой список — проблем нет.</summary>
    Task<IReadOnlyList<LicenseWarningDto>> GetAsync(CancellationToken ct = default);
}
