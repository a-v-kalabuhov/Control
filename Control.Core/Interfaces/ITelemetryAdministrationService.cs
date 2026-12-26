using Control.Core.DTOs.Telemetry;

namespace Control.Core.Interfaces;

public interface ITelemetryAdministrationService
{
    Task<TelemetryStatisticsDto> GetStatisticsAsync(string? timeZone, CancellationToken ct);

    Task<TelemetryCleanupPreviewDto> PreviewCleanupAsync(
        DateOnly date, string? timeZone, CancellationToken ct);

    Task<TelemetryCleanupResultDto> CleanupAsync(
        DateOnly date, string? timeZone, string adminUserId, CancellationToken ct);
}
