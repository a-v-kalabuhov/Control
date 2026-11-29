using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Entities;
using Wintime.Control.Core.Enums;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Общий идемпотентный сид тестовых пользователей. Вызывается при подготовке
/// эталонной БД и при старте каждой обычной фабрики (заполняет TestAdjusterId).
/// </summary>
internal static class TestUserSeed
{
    /// <summary>Создаёт общих тестовых пользователей; возвращает Id test_adjuster.</summary>
    public static async Task<string> SeedAsync(IServiceProvider sp)
    {
        var userManager = sp.GetRequiredService<UserManager<User>>();

        await EnsureUserAsync(userManager, "test_manager",  "Test Manager",  "Manager123!", UserRole.Manager);
        await EnsureUserAsync(userManager, "test_adjuster", "Test Adjuster", "Adjuster123!", UserRole.Adjuster);
        await EnsureUserAsync(userManager, "test_observer", "Test Observer", "Observer123!", UserRole.Observer);
        await EnsureUserAsync(userManager, "test_inactive", "Inactive User", "Inactive123!", UserRole.Admin,
            isActive: false);

        return (await userManager.FindByNameAsync("test_adjuster"))!.Id;
    }

    private static async Task EnsureUserAsync(
        UserManager<User> userManager,
        string userName,
        string fullName,
        string password,
        UserRole role,
        bool isActive = true)
    {
        if (await userManager.FindByNameAsync(userName) != null)
            return;

        var user = new User
        {
            UserName = userName,
            Email = $"{userName}@test.local",
            FullName = fullName,
            Role = role,
            IsActive = isActive
        };

        var result = await userManager.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(e => $"{e.Code}: {e.Description}"));
            throw new InvalidOperationException(
                $"Не удалось создать тестового пользователя '{userName}': {errors}");
        }
    }
}
