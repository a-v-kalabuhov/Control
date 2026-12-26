using Wintime.Control.Core.DTOs.Licensing;

namespace Wintime.Control.Core.Interfaces;

public interface ILicensingService
{
    Task<LicensingStateDto> GetAsync(CancellationToken ct = default);
    Task<LicensePreviewDto> PreviewAsync(string rawToken, CancellationToken ct = default);
    Task<ConfirmLicenseResult> ConfirmAsync(string rawToken, string candidateSha256, string? baseSha256, string? userId, CancellationToken ct = default);
    Task<string?> GetStoredTokenAsync(CancellationToken ct = default);
}
