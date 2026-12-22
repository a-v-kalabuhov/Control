using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wintime.Control.DemoTools.Running;

namespace Wintime.Control.DemoTools;

/// <summary>
/// Операционный слой демо (BL-51): план смен, литейщики и сменные рапорты через сервисы сервера.
/// Запускается один раз после seed_demo.sql при остановленном API. Строка подключения —
/// ConnectionStrings__DefaultConnection. Коды: 0 — успех, 1 — ошибка прогона, 2 — нет строки подключения.
/// </summary>
internal static class Program
{
    public static async Task<int> Main()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Не задана переменная ConnectionStrings__DefaultConnection");
            return 2;
        }

        // Логгер берётся из провайдера: до его создания ошибки DI идут в Console.Error
        // Провайдер освобождается в finally — уже после записи ошибки в лог
        ILogger? logger = null;
        ServiceProvider? provider = null;
        try
        {
            provider = new ServiceCollection()
                .AddDemoTools(connectionString)
                .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
            logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoTools");
            var stopwatch = Stopwatch.StartNew();
            await provider.GetRequiredService<DemoOperationsRunner>().RunAsync(CancellationToken.None);
            logger.LogInformation("Операционный слой готов за {Elapsed}", stopwatch.Elapsed.ToString(@"mm\:ss"));
            return 0;
        }
        catch (Exception ex)
        {
            if (logger is null)
                Console.Error.WriteLine($"Утилита остановлена: {ex}");
            else
                logger.LogError(ex, "Утилита остановлена: {Message}", ex.Message);
            return 1;
        }
        finally
        {
            if (provider is not null)
                await provider.DisposeAsync();
        }
    }
}
