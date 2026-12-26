using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wintime.Control.Migrations;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Однократная подготовка эталонной БД последней схемы: MigrationRunner,
/// прикладной Program seed через отдельный инициализационный host, общий сид
/// тестовых пользователей, затем обязательный quiesce и IS_TEMPLATE = TRUE.
/// Любая ошибка любого шага = faulted initialization (кэшируется lazy-задачей).
/// </summary>
internal static class TemplateDatabaseInitializer
{
    private static readonly TimeSpan QuiesceTimeout = TimeSpan.FromSeconds(30);

    public static async Task InitializeAsync()
    {
        var connectionString = IntegrationPostgresServer.BuildConnectionString(
            IntegrationPostgresServer.TemplateDatabaseName);

        // Шаг: создание пустой эталонной БД.
        await using (var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync())
        await using (var cmd = new NpgsqlCommand(
            $"CREATE DATABASE \"{IntegrationPostgresServer.TemplateDatabaseName}\" TEMPLATE template0", admin))
        {
            try { await cmd.ExecuteNonQueryAsync(); }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Этап 'создание эталонной БД' завершился ошибкой.", ex);
            }
        }

        // Шаг: схема — только существующий MigrationRunner (TD-06). Ненулевой код = faulted.
        var migrationResult = await RunMigrationsAsync(connectionString, Console.Error);
        if (migrationResult != 0)
            throw new InvalidOperationException(
                $"Этап 'миграции эталонной БД': MigrationRunner вернул код {migrationResult}.");

        // Шаг: прикладной сид Program + общий тестовый сид. Host освобождается
        // в finally при любом исходе; ошибка освобождения не заменяет первичную.
        Exception? seedError = null;
        Exception? hostDisposeError = null;
        var host = new InitializationHostFactory(connectionString);
        try
        {
            using var scope = host.Services.CreateScope();
            await TestUserSeed.SeedAsync(scope.ServiceProvider);
        }
        catch (Exception ex)
        {
            seedError = ex;
        }
        finally
        {
            try { await host.DisposeAsync(); }
            catch (Exception ex) { hostDisposeError = ex; }
        }
        if (seedError != null)
        {
            if (hostDisposeError != null)
                throw new AggregateException(
                    "Этап 'сид эталонной БД': первичная ошибка сида и ошибка освобождения host.",
                    seedError, hostDisposeError);
            throw new InvalidOperationException("Этап 'сид эталонной БД' завершился ошибкой.", seedError);
        }
        if (hostDisposeError != null)
            throw new InvalidOperationException(
                "Этап 'освобождение инициализационного host' завершился ошибкой.", hostDisposeError);

        // Шаг: quiesce. Очистка пула НЕ считается достаточной: AppHeartbeatWorker
        // пишет через fire-and-forget Task.Run, а ClearPool не закрывает занятое соединение.
        await using (var releaseProbe = new NpgsqlConnection(connectionString))
            NpgsqlConnection.ClearPool(releaseProbe);
        await QuiesceTemplateAsync();

        // Шаг: пометка template — только после подтверждённого quiesce.
        await using (var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync())
        await using (var cmd = new NpgsqlCommand(
            $"ALTER DATABASE \"{IntegrationPostgresServer.TemplateDatabaseName}\" WITH IS_TEMPLATE TRUE", admin))
            await cmd.ExecuteNonQueryAsync();
    }

    internal static async Task<int> RunMigrationsAsync(string connectionString, TextWriter diagnostics)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Installation:Id"] = "11111111-1111-1111-1111-111111111111"
            })
            .Build();
        return await MigrationRunner.RunAsync(configuration, new TextWriterLogger(diagnostics));
    }

    private static async Task QuiesceTemplateAsync()
    {
        var name = IntegrationPostgresServer.TemplateDatabaseName;
        await using var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync();

        await using (var cmd = new NpgsqlCommand(
            $"ALTER DATABASE \"{name}\" ALLOW_CONNECTIONS FALSE", admin))
            await cmd.ExecuteNonQueryAsync();

        await using (var cmd = new NpgsqlCommand(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity " +
            "WHERE datname = @name AND pid <> pg_backend_pid()", admin))
        {
            cmd.Parameters.AddWithValue("name", name);
            await cmd.ExecuteNonQueryAsync();
        }

        var deadline = DateTime.UtcNow + QuiesceTimeout;
        while (true)
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT COUNT(*) FROM pg_stat_activity " +
                "WHERE datname = @name AND pid <> pg_backend_pid()", admin);
            cmd.Parameters.AddWithValue("name", name);
            var backends = (long)(await cmd.ExecuteScalarAsync())!;
            if (backends == 0)
                return;
            if (DateTime.UtcNow >= deadline)
                throw new InvalidOperationException(
                    $"Этап 'quiesce эталонной БД': за {QuiesceTimeout.TotalSeconds:0} с осталось " +
                    $"{backends} backend БД '{name}'.");
            await Task.Delay(100);
        }
    }

    private sealed class TextWriterLogger(TextWriter output) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            output.WriteLine(formatter(state, exception));
            if (exception != null)
                output.WriteLine(exception);
        }
    }

    /// <summary>Host только для прикладной инициализации; схему он не применяет.</summary>
    private sealed class InitializationHostFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        public InitializationHostFactory(string connectionString) => _connectionString = connectionString;

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
            IntegrationTestHostConfiguration.Configure(builder, _connectionString);
    }
}
