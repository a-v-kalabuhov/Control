using System.ComponentModel.DataAnnotations;
using Control.Core.DTOs.Auth;
using Control.Core.Enums;
using Control.Core.MobileDevices;

namespace Control.Core.DTOs.MobileDevices;

public class MobileLoginRequestDto
{
    [Required, StringLength(MobileDeviceKey.MaxLength, MinimumLength = MobileDeviceKey.MinLength)]
    public string DeviceKey { get; set; } = string.Empty;
    public string Login { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Model { get; set; }
    public string? OsVersion { get; set; }
    public string? AppVersion { get; set; }
}

public class MobileTokenRequestDto
{
    public string? DeviceKey { get; set; }
    public string? AppVersion { get; set; }
}

public class MobileLogoutRequestDto
{
    public string? DeviceKey { get; set; }
}

public class MobileSessionDto
{
    public MobileDeviceStatus Status { get; set; }
    public string? AccessToken { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public UserProfileDto? User { get; set; }
}
