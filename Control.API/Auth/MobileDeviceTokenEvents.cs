using Microsoft.AspNetCore.Authentication.JwtBearer;
using Control.Core.Interfaces;
using Control.Shared.Constants;

namespace Control.API.Auth;

/// <summary>BL-86: токен мобильного устройства действует, только пока жива его сессия.</summary>
public static class MobileDeviceTokenEvents
{
    public static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var deviceClaim = context.Principal?.FindFirst(MobileDeviceClaims.DeviceId);
        var sessionClaim = context.Principal?.FindFirst(MobileDeviceClaims.SessionId);
        if (deviceClaim == null && sessionClaim == null)
            return;

        // Исключение проверки не перехватываем: сбой БД — это 500, а 401 приложение понимает как «нужен вход».
        if (!Guid.TryParse(deviceClaim?.Value, out var deviceId)
            || !Guid.TryParse(sessionClaim?.Value, out var sessionId)
            || !await context.HttpContext.RequestServices.GetRequiredService<IMobileAuthService>()
                .ValidateSessionAsync(deviceId, sessionId, context.HttpContext.RequestAborted))
        {
            context.Fail("Сессия мобильного устройства недействительна");
        }
    }
}
