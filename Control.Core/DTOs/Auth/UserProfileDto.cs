using Control.Core.Entities;

namespace Control.Core.DTOs.Auth;

public class UserProfileDto
{
    public string Id { get; set; } = string.Empty;
    public string Login { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;

    public static UserProfileDto From(User user) => new()
    {
        Id = user.Id,
        Login = user.UserName ?? string.Empty,
        FullName = user.FullName,
        Role = user.Role.ToString()
    };
}