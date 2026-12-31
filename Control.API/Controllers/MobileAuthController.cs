using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Control.Core.DTOs.MobileDevices;
using Control.Core.Interfaces;

namespace Control.API.Controllers;

/// <summary>Вход мобильного приложения (BL-86). Ключ устройства передаётся только в теле.</summary>
[ApiController]
[Route("api/mobile")]
[AllowAnonymous]
public class MobileAuthController : ControllerBase
{
    private readonly IMobileAuthService _mobileAuth;

    public MobileAuthController(IMobileAuthService mobileAuth) => _mobileAuth = mobileAuth;

    [HttpPost("login")]
    public async Task<ActionResult<MobileSessionDto>> Login(
        [FromBody] MobileLoginRequestDto request, CancellationToken ct)
    {
        var result = await _mobileAuth.LoginAsync(request, ct);
        return result.Status switch
        {
            MobileLoginStatus.Success => Ok(result.Session),
            MobileLoginStatus.Inactive => Unauthorized(new { message = "Учётная запись деактивирована" }),
            MobileLoginStatus.RoleNotAllowed => StatusCode(StatusCodes.Status403Forbidden,
                new { message = "Приложение доступно только наладчикам и старшим смены" }),
            _ => Unauthorized(new { message = "Неверный логин или пароль" })
        };
    }

    [HttpPost("token")]
    public async Task<ActionResult<MobileSessionDto>> Token(
        [FromBody] MobileTokenRequestDto request, CancellationToken ct)
    {
        var session = await _mobileAuth.GetTokenAsync(request.DeviceKey, request.AppVersion, ct);
        return session == null ? Unauthorized(new { message = "Требуется вход" }) : Ok(session);
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout(
        [FromBody] MobileLogoutRequestDto? request = null, CancellationToken ct = default)
    {
        await _mobileAuth.LogoutAsync(request?.DeviceKey, ct);
        return NoContent();
    }
}
