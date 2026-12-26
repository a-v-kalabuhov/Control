using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Migrations;

public static class MigrationRunner
{
    public static async Task<int> RunAsync(
        IConfiguration configuration,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogError("Connection string 'DefaultConnection' is not configured.");
            return 1;
        }

        // Невалидный Installation:Id не должен менять схему: проверяем до MigrateAsync.
        if (!InstallationIdInitializer.TryGetConfiguredId(configuration, logger, out _)) return 1;

        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<ControlDbContext>(options => options.UseNpgsql(connectionString));
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            // Большие DDL-миграции не ограничиваем клиентским таймаутом только в one-shot runner.
            db.Database.SetCommandTimeout(0);

            logger.LogInformation("Applying EF Core migrations.");
            await db.Database.MigrateAsync(cancellationToken);
            logger.LogInformation("EF Core migrations applied successfully.");

            var installationResult = await InstallationIdInitializer.EnsureAsync(db, configuration, logger, cancellationToken);
            if (installationResult != 0) return installationResult;
            return 0;
        }
        catch (Exception exception)
        {
            // Connection string намеренно не передаётся в structured log.
            logger.LogError(exception, "EF Core migrations failed.");
            return 1;
        }
    }
}
