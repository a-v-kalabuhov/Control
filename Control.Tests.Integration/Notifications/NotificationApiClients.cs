using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Tests.Integration.Infrastructure;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Notifications;

internal static class NotificationApiClients
{
    private const string Password = "Notify123!";

    /// <summary>Свой пользователь на тест: база общая на класс.</summary>
    public static async Task<(string UserId, HttpClient Client)> SignInAsync(this IntegrationTestFactory factory,
        UserRole role)
    {
        var login = $"n{Guid.NewGuid():N}";
        var user = new User { UserName = login, FullName = login, Role = role };
        using (var scope = factory.Services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<UserManager<User>>()
                .CreateAsync(user, Password);
            if (!result.Succeeded)
                throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        var client = factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, login, Password)
                    ?? throw new InvalidOperationException($"Вход {role} не выполнен");
        AuthHelper.SetBearerToken(client, token);
        return (user.Id, client);
    }
}
