namespace Wintime.Control.Core.DTOs.Licensing;

public sealed record LicenseClaimsDto(string Kid, string Jti, string? CustomerName, DateOnly ExpiresOn, string TimeZone,
    DateTimeOffset ExpiresAtUtc, DateTimeOffset IssuedAtUtc, IReadOnlyList<Guid> LicensedImmIds, int MaxImms);

public sealed record ImmRefDto(Guid Id, string Name);

public sealed record LicensingStateDto(Guid InstallationId, string State, string? Reason, LicenseClaimsDto? Claims,
    int ConfiguredImmCount, IReadOnlyList<ImmRefDto> UnlicensedImms, int? UnlicensedImmCount,
    IReadOnlyList<Guid> InactiveLicensedImmIds, bool ExpiringSoon, int? DaysRemaining, DateTime? UploadedAtUtc);

public sealed record LicenseDiffDto(string? OldCustomerName, string? NewCustomerName, string? OldJti, string? NewJti,
    DateOnly? OldExpiresOn, DateOnly? NewExpiresOn, string? OldTimeZone, string? NewTimeZone,
    IReadOnlyList<ImmRefDto> AddedImms, IReadOnlyList<ImmRefDto> RemovedImms, bool ShortensTerm, bool ReducesImms);

public sealed record LicensePreviewDto(string Status, string? Reason, LicenseClaimsDto? Claims, bool ExpiringSoon,
    int? DaysRemaining, LicenseDiffDto? Diff, string CandidateTokenSha256, string? BaseTokenSha256,
    int ConfiguredImmCount, IReadOnlyList<ImmRefDto> UnlicensedImms, int? UnlicensedImmCount,
    IReadOnlyList<Guid> InactiveLicensedImmIds);

public enum ConfirmLicenseOutcome { Ok, PreviewMismatch, Rejected }

public sealed record ConfirmLicenseResult(ConfirmLicenseOutcome Outcome, LicensingStateDto? State, string? Message);
