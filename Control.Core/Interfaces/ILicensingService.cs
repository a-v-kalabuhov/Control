using Control.Core.DTOs.Licensing;

namespace Control.Core.Interfaces;

public interface ILicensingService
{
    Task<LicensingOverviewDto> GetAsync(CancellationToken ct = default);
    Task<LicensePreviewDto> PreviewAsync(string connectorType, string rawToken, CancellationToken ct = default);
    Task<ConfirmLicenseResult> ConfirmAsync(string connectorType, string rawToken, string candidateSha256, string? baseSha256, string? userId, CancellationToken ct = default);
    Task<string?> GetStoredTokenAsync(string connectorType, CancellationToken ct = default);
}
