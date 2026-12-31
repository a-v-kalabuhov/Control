using Control.Core.DTOs.MobileDevices;

namespace Control.Core.Interfaces;

public enum MobileLoginStatus { Success, InvalidCredentials, Inactive, RoleNotAllowed }

public sealed record MobileLoginResult(MobileLoginStatus Status, MobileSessionDto? Session = null);

/// <summary>Вход, токен и выход мобильного приложения (BL-86).</summary>
public interface IMobileAuthService
{
    Task<MobileLoginResult> LoginAsync(MobileLoginRequestDto request, CancellationToken ct);

    /// <summary>null — сессии нет, приложению нужен вход.</summary>
    Task<MobileSessionDto?> GetTokenAsync(string? deviceKey, string? appVersion, CancellationToken ct);

    Task LogoutAsync(string? deviceKey, CancellationToken ct);

    /// <summary>Действует ли сессия из токена устройства: устройство одобрено и сессия та же.</summary>
    Task<bool> ValidateSessionAsync(Guid deviceId, Guid sessionId, CancellationToken ct);
}
