using System.Data.Common;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Process-wide общий PostgreSQL-сервер integration-тестов: ровно один контейнер
/// на testhost. Выдаёт изолированные БД: клоны эталонной (обычные классы) и
/// пустые из template0 (migration-тесты). Не разделяется между процессами.
/// </summary>
internal static class IntegrationPostgresServer
{
    internal const string TemplateDatabaseName = "wintime_it_template_latest";

    private static readonly Lazy<Task<ServerState>> Server = new(
        StartServerAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Task> Template = new(
        InitializeTemplateAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly SemaphoreSlim TemplateInitializationGate = new(1, 1);

    private static int _containerStartCount;
    private static int _templateInitializationCount;

    public static string? ContainerId { get; private set; }
    public static Guid? ResourceReaperSessionId { get; private set; }
    public static int ContainerStartCount => _containerStartCount;
    public static int TemplateInitializationCount => _templateInitializationCount;

    /// <summary>Пустая БД из template0 для одного migration-теста. Эталонная БД не готовится.</summary>
    public static async Task<IntegrationTestDatabase> CreateEmptyDatabaseAsync()
    {
        var state = await Server.Value;
        var name = NewDatabaseName();
        await CreateDatabaseAsync(state, name, "template0");
        return new IntegrationTestDatabase(
            state.AdminConnectionString, name, BuildConnectionString(name));
    }

    /// <summary>Клон эталонной БД последней схемы для одного обычного класса.</summary>
    public static async Task<IntegrationTestDatabase> CreateLatestDatabaseAsync()
    {
        var state = await Server.Value;
        using (await LockTemplateInitializationAsync())
            await Template.Value; // faulted задача кэшируется: повторной подготовки нет
        var name = NewDatabaseName();
        try
        {
            await using var admin = await OpenAdminConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                $"CREATE DATABASE \"{name}\" WITH TEMPLATE \"{TemplateDatabaseName}\" ALLOW_CONNECTIONS TRUE",
                admin);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw WrapWithCompensation(state, name, "клонирование эталонной БД", ex);
        }
        return new IntegrationTestDatabase(
            state.AdminConnectionString, name, BuildConnectionString(name));
    }

    /// <summary>Административное подключение только к служебной БД контейнера.</summary>
    internal static async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var state = await Server.Value;
        return await OpenConnectionAsync(new NpgsqlConnection(state.AdminConnectionString));
    }

    internal static async Task<T> OpenConnectionAsync<T>(T connection) where T : DbConnection
    {
        try
        {
            await connection.OpenAsync();
            return connection;
        }
        catch (Exception primary)
        {
            try { await connection.DisposeAsync(); }
            catch (Exception cleanupError)
            {
                throw new AggregateException(
                    "Ошибка открытия подключения и последующего освобождения.", primary, cleanupError);
            }
            throw;
        }
    }

    internal static Task<IDisposable> LockTemplateInitializationForTestingAsync() =>
        LockTemplateInitializationAsync();

    private static async Task<IDisposable> LockTemplateInitializationAsync()
    {
        await TemplateInitializationGate.WaitAsync();
        return new GateReleaser(TemplateInitializationGate);
    }

    internal static string BuildConnectionString(string databaseName)
    {
        // Server.Value должен быть уже завершён вызывающим (CreateEmpty/CreateLatest).
        var state = Server.IsValueCreated && Server.Value.IsCompletedSuccessfully
            ? Server.Value.Result
            : throw new InvalidOperationException("Общий сервер ещё не запущен.");
        return new NpgsqlConnectionStringBuilder(state.AdminConnectionString) { Database = databaseName }
            .ConnectionString;
    }

    private static string NewDatabaseName() => "wintime_it_" + Guid.NewGuid().ToString("N");

    internal static async Task<T> ExecuteResourceReaperCheckAsync<T>(Func<Task<T>> check)
    {
        try
        {
            return await check();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Этап 'проверка Resource Reaper': default Resource Reaper недоступен.", ex);
        }
    }

    private static async Task<ServerState> StartServerAsync()
    {
        // 1. Reaper обязателен: проверка конфигурации до создания контейнера.
        if (!TestcontainersSettings.ResourceReaperEnabled)
            throw new InvalidOperationException(
                "Этап 'проверка Resource Reaper': Testcontainers Resource Reaper отключён " +
                "(TESTCONTAINERS_RYUK_DISABLED или конфигурация). Работа общего контейнера " +
                "без Reaper не поддерживается.");

        // 2. Подтверждение доступности default Reaper до запуска PostgreSQL.
        var reaper = await ExecuteResourceReaperCheckAsync(async () =>
        {
            var authConfig = TestcontainersSettings.OS.DockerEndpointAuthConfig;
            return await ResourceReaper.GetAndStartDefaultAsync(
                authConfig, NullLogger.Instance, false, CancellationToken.None)
                ?? throw new InvalidOperationException("default Resource Reaper не вернул экземпляр");
        });
        ResourceReaperSessionId = reaper.SessionId;

        // 3. Единая точка конфигурации контейнера (1B добавит WithTmpfsMount сюда).
        var container = new PostgreSqlBuilder()
            .WithImage("postgres:16-alpine")
            .WithTmpfsMount("/var/lib/postgresql/data")
            .Build();

        try
        {
            await container.StartAsync();
        }
        catch (Exception ex)
        {
            // Явное освобождение частично созданного контейнера;
            // ошибка освобождения не заменяет первичный сбой.
            try { await container.DisposeAsync(); }
            catch (Exception disposeError)
            {
                throw new AggregateException(
                    "Этап 'запуск контейнера': сбой старта и последующего освобождения.",
                    ex, disposeError);
            }
            throw new InvalidOperationException(
                "Этап 'запуск контейнера': PostgreSQL-контейнер не запустился.", ex);
        }

        Interlocked.Increment(ref _containerStartCount);
        ContainerId = container.Id;
        return new ServerState(container, container.GetConnectionString());
    }

    private static async Task CreateDatabaseAsync(ServerState state, string name, string template)
    {
        try
        {
            await using var admin = new NpgsqlConnection(state.AdminConnectionString);
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                $"CREATE DATABASE \"{name}\" TEMPLATE {template}", admin);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw WrapWithCompensation(state, name, $"создание БД из {template}", ex);
        }
    }

    // Компенсация частично созданной БД: очистка пула и DROP; первичное исключение сохраняется.
    private static Exception WrapWithCompensation(
        ServerState state, string name, string stage, Exception primary)
    {
        try
        {
            using var releaseProbe = new NpgsqlConnection(BuildConnectionString(name));
            NpgsqlConnection.ClearPool(releaseProbe);
            using var admin = new NpgsqlConnection(state.AdminConnectionString);
            admin.Open();
            using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
            cmd.ExecuteNonQuery();
        }
        catch (Exception cleanupError)
        {
            return new AggregateException(
                $"Этап '{stage}' для БД '{name}': первичный сбой и ошибка компенсирующей очистки.",
                primary, cleanupError);
        }
        return new InvalidOperationException($"Этап '{stage}' для БД '{name}' завершился ошибкой.", primary);
    }

    private static async Task InitializeTemplateAsync()
    {
        await TemplateDatabaseInitializer.InitializeAsync();
        Interlocked.Increment(ref _templateInitializationCount);
    }

    private sealed record ServerState(PostgreSqlContainer Container, string AdminConnectionString);

    private sealed class GateReleaser(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
