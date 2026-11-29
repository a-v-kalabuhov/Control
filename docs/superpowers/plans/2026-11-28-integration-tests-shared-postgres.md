# Этап 1 ускорения integration-тестов: общий PostgreSQL и изолированные БД — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Один PostgreSQL-контейнер и одна эталонная БД на процесс integration-testhost, клон эталонной БД на каждый обычный тестовый класс, пустая БД на каждый migration-тест (1A); tmpfs для каталога данных (1B).

**Architecture:** Статический process-wide `IntegrationPostgresServer` (async lazy) владеет единственным `PostgreSqlContainer`. Эталонная БД готовится через существующий `MigrationRunner` + прикладной `Program` seed + общий сид тестовых пользователей, затем переводится в quiesce (`ALLOW_CONNECTIONS=FALSE`, `pg_terminate_backend`, опрос `pg_stat_activity`) и помечается `IS_TEMPLATE=TRUE`. Обычные классы получают клон через `CREATE DATABASE ... WITH TEMPLATE`, migration-тесты — пустую БД из `template0`. Каждая БД выдаётся как lease `IntegrationTestDatabase`, чей `DisposeAsync` очищает пул Npgsql этой БД и удаляет только её. На 1B в единственную точку конфигурации builder добавляется `WithTmpfsMount("/var/lib/postgresql/data")`.

**Tech Stack:** .NET 9, xUnit 2.9.3, Testcontainers.PostgreSql 4.4.0, Npgsql (через EF Core 9), PostgreSQL 16 (`postgres:16-alpine`), FluentAssertions 7.2.0.

**Спека:** `docs/superpowers/specs/2026-11-25-integration-tests-shared-postgres-design.md`

## Global Constraints

- Production-код, схема БД, API и существующие тестовые утверждения **не меняются** (TD-06: схему применяет только `Wintime.Control.Migrations`; `Program.cs` только прикладные сиды и уже не вызывает `Migrate`).
- Не добавлять: параллелизм проектов, `--parallel`, снятие `[Collection("Integration")]`, `maxParallelThreads`, `.WithReuse(true)`, Respawn, общую БД на все тесты, настройки PostgreSQL кроме tmpfs на 1B.
- `.github/workflows/ci.yml` и команды запуска Unit → Integration не меняются.
- Образ PostgreSQL — ровно `postgres:16-alpine` (единственная точка конфигурации после рефакторинга).
- Имена тестовых БД формируются только кодом: `"wintime_it_" + Guid.NewGuid().ToString("N")`; SQL-идентификаторы всегда в двойных кавычках.
- `CREATE DATABASE` и `DROP DATABASE` выполняются отдельными командами вне транзакции. `DROP` — `DROP DATABASE IF EXISTS "name" WITH (FORCE)` (PostgreSQL 16).
- Resource Reaper обязателен: `TESTCONTAINERS_RYUK_DISABLED=true` / отключённый Reaper = faulted initialization до выдачи lease, без fallback. Fallback на localhost/development/production БД запрещён.
- Первичное исключение сохраняется и пробрасывается с исходным stack trace (`ExceptionDispatchInfo`); вторичные ошибки очистки не заменяют первичную; несколько ошибок очистки без первичной → `AggregateException`.
- Ненулевой код `MigrationRunner.RunAsync` = faulted initialization этапа миграций; строка подключения в сообщения об ошибках не включается.
- Fault injection тестируется только на отдельном экземпляре фабрики через test-only точки расширения; process-wide lazy-инициализаторы `IntegrationPostgresServer` в faulted state НЕ переводятся.
- В API Testcontainers 4.4.0: `ResourceReaper.GetAndStartDefaultAsync(IDockerEndpointAuthenticationConfiguration, ILogger, bool, CancellationToken)`; `TestcontainersSettings.ResourceReaperEnabled` (`DotNet.Testcontainers.Configurations`); `new DockerEndpointAuthenticationProvider().GetAuthConfig()` (`DotNet.Testcontainers.Builders`); `ResourceReaper.SessionId`; `IContainer.Id`.
- Тестовый проект ссылается на `Wintime.Control.API` и `Wintime.Control.Migrations` — `MigrationRunner` и `Program` доступны напрямую.
- Память Docker VM ≈ 16 ГБ (проверено `docker info`); приёмка 1B включает отсутствие OOM.
- Каждый коммит: `git add` только файлов задачи; сообщение на русском в стиле репозитория; в конце строка `Co-Authored-By: Claude Code <noreply@anthropic.com>`.
- Команды сборки/тестов запускаются из корня репозитория; полные прогоны — только с `--no-build` после `dotnet build Wintime.Control.sln`.
- Integration-тесты не запускать параллельно с другой тяжёлой нагрузкой (Vitest и т.п.) — перегрузка CPU ломает таймауты Docker/Testcontainers.

---

### Task 0: Базовый замер (3 прогона на исходном commit)

Замер инфраструктуры ДО изменений. Если есть предсуществующие падения — прогон помечается «замер инфраструктуры, не зелёная приёмка», имена упавших тестов фиксируются в файл.

**Files:**
- Create: `docs/superpowers/plans/integration-perf-baseline.md`

- [ ] **Step 1: Убедиться, что образ уже загружен**

Run: `docker image inspect postgres:16-alpine`
Expected: вывод JSON образа (если нет — `docker pull postgres:16-alpine`).

- [ ] **Step 2: Собрать решение один раз**

Run: `dotnet build Wintime.Control.sln`
Expected: `Build succeeded`, 0 ошибок.

- [ ] **Step 3: Три базовых прогона с TRX**

Run (PowerShell, последовательно):
```powershell
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-baseline-1.trx"
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-baseline-2.trx"
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-baseline-3.trx"
```
Expected: каждый прогон пишет общее wall-clock время; падения (если есть) записываются в baseline-файл.

- [ ] **Step 4: Зафиксировать результаты**

Создать `docs/superpowers/plans/integration-perf-baseline.md`: commit (`git rev-parse HEAD`), дата, для каждого из 3 прогонов — wall-clock, Passed/Failed, список упавших тестов; медиана wall-clock. Этот файл пополняется в Task 10/11 результатами 1A/1B.

- [ ] **Step 5: Commit**

```bash
git add docs/superpowers/plans/integration-perf-baseline.md docs/superpowers/plans/2026-11-28-integration-tests-shared-postgres.md docs/superpowers/specs/2026-11-25-integration-tests-shared-postgres-design.md
git commit -m "docs: план и базовый замер этапа 1 ускорения integration-тестов

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 1: Выделение общей настройки тестового хоста и сида пользователей

Рефакторинг без изменения поведения: код из `IntegrationTestFactory` выделяется в статические компоненты, чтобы их мог использовать и фабрика классов, и инициализационный хост эталонной БД (Task 4).

**Files:**
- Create: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationTestHostConfiguration.cs`
- Create: `Wintime.Control.Tests.Integration/Infrastructure/TestUserSeed.cs`
- Modify: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationTestFactory.cs`

**Interfaces:**
- Consumes: существующий `IntegrationTestFactory`.
- Produces:
  - `internal static class IntegrationTestHostConfiguration` — `public static void Configure(IWebHostBuilder builder, string connectionString)`
  - `internal static class TestUserSeed` — `public static Task<string> SeedAsync(IServiceProvider sp)` (возвращает Id пользователя `test_adjuster`)

- [ ] **Step 1: Создать `IntegrationTestHostConfiguration.cs`**

```csharp
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Infrastructure.Services;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Общая замена сервисов для тестовых WebApplicationFactory: строка подключения
/// на контейнер, отключение MQTT, no-op эмулятор. Используется и обычными
/// фабриками классов, и инициализационным хостом эталонной БД.
/// </summary>
internal static class IntegrationTestHostConfiguration
{
    public static void Configure(IWebHostBuilder builder, string connectionString)
    {
        builder.UseEnvironment("Test");

        builder.ConfigureServices(services =>
        {
            var dbDescriptor = services.SingleOrDefault(d =>
                d.ServiceType == typeof(DbContextOptions<ControlDbContext>));
            if (dbDescriptor != null)
                services.Remove(dbDescriptor);

            services.AddDbContext<ControlDbContext>(options =>
                options.UseNpgsql(connectionString));

            RemoveHostedServicesByName(services, "MqttBackgroundService");

            var emulatorDescriptor = services.SingleOrDefault(d =>
                d.ServiceType == typeof(IEmulatorControlService));
            if (emulatorDescriptor != null)
                services.Remove(emulatorDescriptor);
            services.AddSingleton<IEmulatorControlService, NoOpEmulatorControlService>();
        });
    }

    private static void RemoveHostedServicesByName(IServiceCollection services, params string[] typeNames)
    {
        var toRemove = services
            .Where(d => d.ImplementationType?.Name is { } name && typeNames.Contains(name))
            .ToList();
        foreach (var descriptor in toRemove)
            services.Remove(descriptor);
    }
}
```

- [ ] **Step 2: Создать `TestUserSeed.cs`**

```csharp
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

        await userManager.CreateAsync(user, password);
    }
}
```

- [ ] **Step 3: Перевести `IntegrationTestFactory` на новые компоненты**

В `IntegrationTestFactory.cs`:
- `ConfigureWebHost` заменяется на делегирование (пока с `_postgres.GetConnectionString()` — контейнер фабрики удаляется только в Task 5):

```csharp
    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        IntegrationTestHostConfiguration.Configure(builder, _postgres.GetConnectionString());
```
- `SeedTestUsersAsync` и `EnsureUserAsync` удаляются; в `InitializeAsync` заменить вызов:

```csharp
        TestAdjusterId = await TestUserSeed.SeedAsync(scope.ServiceProvider);
        await SeedTestEntitiesAsync(scope.ServiceProvider);
```
- Удалить приватный `RemoveHostedServicesByName` из фабрики.
- Убрать ставшие неиспользуемыми `using` (`Microsoft.AspNetCore.Identity`, `Wintime.Control.Core.Entities` оставить — используется в `SeedTestEntitiesAsync` через `Template`; `Wintime.Control.Core.Enums` больше не нужен — проверить по компилятору).

- [ ] **Step 4: Собрать и прогнать один класс**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~AppInfoTests"`
Expected: сборка без ошибок; оба теста `AppInfoTests` зелёные.

- [ ] **Step 5: Commit**

```bash
git add Wintime.Control.Tests.Integration/Infrastructure/
git commit -m "refactor(tests): выделить общую настройку тестового хоста и сид пользователей

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 2: `IntegrationTestDatabase` — lease БД

**Files:**
- Create: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationTestDatabase.cs`

**Interfaces:**
- Consumes: ничего из предыдущих задач; получает делегат удаления от сервера.
- Produces:
  - `internal sealed class IntegrationTestDatabase : IAsyncDisposable`
  - `public string DatabaseName { get; }`
  - `public string ConnectionString { get; }`
  - `public ValueTask DisposeAsync()` — идемпотентный; очищает пул Npgsql только своей строки подключения, затем вызывает делегат удаления БД; ошибка очистки пула не отменяет попытку DROP.

```csharp
using Npgsql;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Lease конкретной тестовой БД общего сервера. Никогда не останавливает контейнер.
/// DisposeAsync очищает пул физических соединений своей строки подключения
/// и удаляет только выданную БД; повторный вызов безопасен.
/// </summary>
internal sealed class IntegrationTestDatabase : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private int _disposed;

    internal IntegrationTestDatabase(string adminConnectionString, string databaseName, string connectionString)
    {
        _adminConnectionString = adminConnectionString;
        DatabaseName = databaseName;
        ConnectionString = connectionString;
    }

    public string DatabaseName { get; }
    public string ConnectionString { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Exception? clearError = null;
        try
        {
            await using var releaseProbe = new NpgsqlConnection(ConnectionString);
            NpgsqlConnection.ClearPool(releaseProbe);
        }
        catch (Exception ex)
        {
            // Ошибка очистки пула не отменяет попытку DROP DATABASE.
            clearError = ex;
        }

        try
        {
            await using var admin = new NpgsqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{DatabaseName}\" WITH (FORCE)", admin);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception dropError)
        {
            if (clearError != null)
                throw new AggregateException(
                    $"Ошибки удаления тестовой БД '{DatabaseName}'.", clearError, dropError);
            throw;
        }

        if (clearError != null)
            throw new InvalidOperationException(
                $"БД '{DatabaseName}' удалена, но очистка пула завершилась ошибкой.", clearError);
    }
}
```

- [ ] **Step 1: Создать файл `IntegrationTestDatabase.cs`** с кодом выше.

- [ ] **Step 2: Сборка**

Run: `dotnet build Wintime.Control.Tests.Integration`
Expected: без ошибок (класс пока не используется — тесты появятся в Task 3).

- [ ] **Step 3: Commit**

```bash
git add Wintime.Control.Tests.Integration/Infrastructure/IntegrationTestDatabase.cs
git commit -m "test(infra): добавить lease IntegrationTestDatabase для общего сервера

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 3: `IntegrationPostgresServer` — контейнер, Reaper, пустые БД

**Files:**
- Create: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServer.cs`
- Test: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServerTests.cs`

**Interfaces:**
- Consumes: `IntegrationTestDatabase` (Task 2).
- Produces (используют Task 4–7):
  - `internal static class IntegrationPostgresServer`
  - `public static Task<IntegrationTestDatabase> CreateEmptyDatabaseAsync()`
  - `public static string? ContainerId { get; }`
  - `public static Guid? ResourceReaperSessionId { get; }`
  - `public static int ContainerStartCount { get; }`
  - `public static int TemplateInitializationCount { get; }`
  - `internal static Task<NpgsqlConnection> OpenAdminConnectionAsync()` — административное подключение к служебной БД контейнера (для тестов и Task 4).
  - `internal static string BuildConnectionString(string databaseName)` — строка подключения к конкретной БД контейнера.

- [ ] **Step 1: Написать failing-тест `EmptyDatabases_StartWithoutApplicationSchema`**

Создать `IntegrationPostgresServerTests.cs`:

```csharp
using FluentAssertions;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Тесты инфраструктуры общего PostgreSQL-сервера. Наблюдаемые БД, подключения
/// и публичные счётчики, а не приватные детали реализации.
/// </summary>
[Collection("Integration")]
public class IntegrationPostgresServerTests
{
    private readonly ITestOutputHelper _output;
    public IntegrationPostgresServerTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task EmptyDatabases_StartWithoutApplicationSchema()
    {
        var templateCountBefore = IntegrationPostgresServer.TemplateInitializationCount;

        await using var db = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();

        IntegrationPostgresServer.TemplateInitializationCount.Should().Be(templateCountBefore,
            "CreateEmptyDatabaseAsync не должен запускать подготовку эталонной БД");

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM information_schema.tables " +
            "WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory' " +
            "UNION ALL " +
            "SELECT COUNT(*) FROM information_schema.tables " +
            "WHERE table_schema = 'public' AND table_name = '__EFMigrationsHistory'",
            conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var counts = new List<long>();
        while (await reader.ReadAsync())
            counts.Add(reader.GetInt64(0));
        counts.Should().Equal(0, 0, "пустая БД не содержит ни таблиц приложения, ни __EFMigrationsHistory");

        _output.WriteLine($"ContainerStartCount={IntegrationPostgresServer.ContainerStartCount}");
        _output.WriteLine($"TemplateInitializationCount={IntegrationPostgresServer.TemplateInitializationCount}");
    }
}
```

Почему `[Collection("Integration")]`: без коллекции эти тесты бегут параллельно с обычными классами коллекции, и первый обычный класс может инициализировать эталонную БД ровно в окне между чтениями `TemplateInitializationCount` до/после в `EmptyDatabases_StartWithoutApplicationSchema` → ложное flaky-падение. Внутри коллекции такого окна нет: migration-тесты параллельны, но эталонную БД не трогают, а `ContainerStartCount == 1` выполняется process-wide в любом порядке. На migration-only приёмку (Task 8 Step 3) коллекция не влияет — фильтр по имени работает независимо от неё.

- [ ] **Step 2: Убедиться, что тест не компилируется**

Run: `dotnet build Wintime.Control.Tests.Integration`
Expected: ошибка — `IntegrationPostgresServer` не существует.

- [ ] **Step 3: Реализовать `IntegrationPostgresServer`**

```csharp
using System.Collections.Concurrent;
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
        var conn = new NpgsqlConnection(state.AdminConnectionString);
        await conn.OpenAsync();
        return conn;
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

    private static async Task<ServerState> StartServerAsync()
    {
        // 1. Reaper обязателен: проверка конфигурации до создания контейнера.
        if (!TestcontainersSettings.ResourceReaperEnabled)
            throw new InvalidOperationException(
                "Этап 'проверка Resource Reaper': Testcontainers Resource Reaper отключён " +
                "(TESTCONTAINERS_RYUK_DISABLED или конфигурация). Работа общего контейнера " +
                "без Reaper не поддерживается.");

        // 2. Подтверждение доступности default Reaper до запуска PostgreSQL.
        ResourceReaper reaper;
        try
        {
            var authConfig = new DockerEndpointAuthenticationProvider().GetAuthConfig();
            reaper = await ResourceReaper.GetAndStartDefaultAsync(
                authConfig, NullLogger.Instance, false, CancellationToken.None)
                ?? throw new InvalidOperationException("default Resource Reaper не вернул экземпляр");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(
                "Этап 'проверка Resource Reaper': default Resource Reaper недоступен.", ex);
        }
        ResourceReaperSessionId = reaper.SessionId;

        // 3. Единая точка конфигурации контейнера (1B добавит WithTmpfsMount сюда).
        var container = new PostgreSqlBuilder()
            .WithImage("postgres:16-alpine")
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
            NpgsqlConnection.ClearPool(new NpgsqlConnection(BuildConnectionString(name)));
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

    private static Task InitializeTemplateAsync() =>
        throw new NotImplementedException("Реализуется в Task 4.");

    private sealed record ServerState(PostgreSqlContainer Container, string AdminConnectionString);
}
```

Примечание исполнителю: `GetAuthConfig()` у композитного `DockerEndpointAuthenticationProvider` бросает при отсутствии применимого провайдера — это нормально, попадает в общий `catch` этапа Reaper. Если конкретная перегрузка/ctor в 4.4.0 отличается, ориентироваться на XML-документацию пакета в NuGet-кэше (`~/.nuget/packages/testcontainers/4.4.0/lib/net9.0/Testcontainers.xml`; если целевой папки net9.0 нет — ближайшая совместимая, например net8.0), поведение этапов не менять.

- [ ] **Step 4: Собрать и прогнать тест**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~EmptyDatabases_StartWithoutApplicationSchema"`
Expected: PASS. `TemplateInitializationCount` остаётся 0 (сервер запущен, эталонная БД не тронута).

- [ ] **Step 5: Добавить тесты `DisposedDatabase_IsRemoved` и `ConcurrentCreateAndDispose_UsesOneContainerAndUniqueNames`**

В тот же файл:

```csharp
    [Fact]
    public async Task DisposedDatabase_IsRemoved()
    {
        await using var latest = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();
        var name = latest.DatabaseName;
        await using (var conn = new NpgsqlConnection(latest.ConnectionString))
            await conn.OpenAsync();

        await latest.DisposeAsync();

        await using var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM pg_database WHERE datname = @name", admin);
        cmd.Parameters.AddWithValue("name", name);
        (await cmd.ExecuteScalarAsync()).Should().Be(0L, "удалённой БД не должно быть в pg_database");

        // Повторный DisposeAsync безопасен.
        await latest.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentCreateAndDispose_UsesOneContainerAndUniqueNames()
    {
        var leases = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => IntegrationPostgresServer.CreateEmptyDatabaseAsync()));

        leases.Select(l => l.DatabaseName).Should().OnlyHaveUniqueItems();

        foreach (var lease in leases)
        {
            await using var conn = new NpgsqlConnection(lease.ConnectionString);
            await conn.OpenAsync(); // каждая БД принимает подключения
        }

        await Task.WhenAll(leases.Select(l => l.DisposeAsync().AsTask()));

        IntegrationPostgresServer.ContainerStartCount.Should().Be(1, "контейнер ровно один на процесс");
        _output.WriteLine($"ContainerId={IntegrationPostgresServer.ContainerId}");
        _output.WriteLine($"ResourceReaperSessionId={IntegrationPostgresServer.ResourceReaperSessionId}");
    }
```

- [ ] **Step 6: Прогнать весь инфраструктурный файл**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~IntegrationPostgresServerTests"`
Expected: 3 PASS.

- [ ] **Step 7: Commit**

```bash
git add Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServer.cs Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServerTests.cs
git commit -m "test(infra): общий PostgreSQL-сервер с обязательным Reaper и пустыми БД

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 4: Эталонная БД — подготовка и клонирование

**Files:**
- Create: `Wintime.Control.Tests.Integration/Infrastructure/TemplateDatabaseInitializer.cs`
- Modify: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServer.cs` (реализация `InitializeTemplateAsync`)
- Test: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServerTests.cs`

**Interfaces:**
- Consumes: `IntegrationPostgresServer` (Task 3), `IntegrationTestHostConfiguration.Configure` и `TestUserSeed.SeedAsync` (Task 1).
- Produces: `internal static class TemplateDatabaseInitializer` — `public static Task InitializeAsync()`; вызывается только из `IntegrationPostgresServer.Template` lazy.

- [ ] **Step 1: Написать failing-тест `LatestTemplate_ContainsRunnerSchemaAndApplicationSeed`**

Добавить в `IntegrationPostgresServerTests.cs`:

```csharp
    [Fact]
    public async Task LatestTemplate_ContainsRunnerSchemaAndApplicationSeed()
    {
        await using var db = await IntegrationPostgresServer.CreateLatestDatabaseAsync();

        // Схема применена существующим MigrationRunner: история совпадает со сборкой ControlDbContext.
        var expected = new Wintime.Control.Infrastructure.Data.ControlDbContext(
                new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<
                    Wintime.Control.Infrastructure.Data.ControlDbContext>()
                .UseNpgsql(db.ConnectionString).Options)
            .Database.GetMigrations().OrderBy(id => id).ToArray();

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();

        var applied = new List<string>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"", conn))
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                applied.Add(reader.GetString(0));
        applied.Should().Equal(expected);

        // Прикладной сид Program: дефолтная смена 08:00–17:00.
        await using (var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM \"Shifts\"", conn))
            (await cmd.ExecuteScalarAsync()).Should().Be(1L);

        // Общие тестовые пользователи.
        await using (var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM \"AspNetUsers\" WHERE \"UserName\" IN " +
            "('test_manager','test_adjuster','test_observer','test_inactive')", conn))
            (await cmd.ExecuteScalarAsync()).Should().Be(4L);

        // Случайных сущностей конкретной фабрики в эталонной БД нет.
        await using (var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM \"Templates\" WHERE \"Name\" = 'Test Template'", conn))
            (await cmd.ExecuteScalarAsync()).Should().Be(0L);
    }
```

- [ ] **Step 2: Убедиться, что тест падает**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~LatestTemplate_ContainsRunnerSchemaAndApplicationSeed"`
Expected: FAIL с `NotImplementedException` из `InitializeTemplateAsync`.

- [ ] **Step 3: Создать `TemplateDatabaseInitializer.cs`**

```csharp
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString
            })
            .Build();
        var migrationResult = await MigrationRunner.RunAsync(configuration, NullLogger.Instance);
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

    /// <summary>Host только для прикладной инициализации; схему он не применяет.</summary>
    private sealed class InitializationHostFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        public InitializationHostFactory(string connectionString) => _connectionString = connectionString;

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
            IntegrationTestHostConfiguration.Configure(builder, _connectionString);
    }
}
```

В `IntegrationPostgresServer.cs` заменить тело `InitializeTemplateAsync` и увеличить счётчик:

```csharp
    private static async Task InitializeTemplateAsync()
    {
        await TemplateDatabaseInitializer.InitializeAsync();
        Interlocked.Increment(ref _templateInitializationCount);
    }
```

- [ ] **Step 4: Прогнать тест**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~LatestTemplate_ContainsRunnerSchemaAndApplicationSeed"`
Expected: PASS. Если quiesce не сходится — диагностировать по сообщению таймаута (не снимать проверку).

- [ ] **Step 5: Добавить тесты изоляции и quiesce**

В `IntegrationPostgresServerTests.cs`:

```csharp
    [Fact]
    public async Task LatestDatabases_UseOneContainerAndIndependentState()
    {
        await using var first = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using var second = await IntegrationPostgresServer.CreateLatestDatabaseAsync();

        first.DatabaseName.Should().NotBe(second.DatabaseName);
        IntegrationPostgresServer.ContainerStartCount.Should().Be(1);
        IntegrationPostgresServer.TemplateInitializationCount.Should().Be(1);
        _output.WriteLine($"ContainerStartCount={IntegrationPostgresServer.ContainerStartCount}");
        _output.WriteLine($"TemplateInitializationCount={IntegrationPostgresServer.TemplateInitializationCount}");

        // Одинаковая начальная схема.
        async Task<int> TableCountAsync(IntegrationTestDatabase db)
        {
            await using var conn = new NpgsqlConnection(db.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public'", conn);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }
        (await TableCountAsync(first)).Should().Be(await TableCountAsync(second));

        // Изменение в первой копии не видно во второй.
        await using (var conn1 = new NpgsqlConnection(first.ConnectionString))
        {
            await conn1.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "UPDATE \"AspNetUsers\" SET \"FullName\" = 'Changed In First' WHERE \"UserName\" = 'test_manager'", conn1);
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var conn2 = new NpgsqlConnection(second.ConnectionString))
        {
            await conn2.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT \"FullName\" FROM \"AspNetUsers\" WHERE \"UserName\" = 'test_manager'", conn2);
            (await cmd.ExecuteScalarAsync()).Should().Be("Test Manager");
        }

        // И в следующей копии.
        await using var third = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using var conn3 = new NpgsqlConnection(third.ConnectionString);
        await conn3.OpenAsync();
        await using (var cmd = new NpgsqlCommand(
            "SELECT \"FullName\" FROM \"AspNetUsers\" WHERE \"UserName\" = 'test_manager'", conn3))
            (await cmd.ExecuteScalarAsync()).Should().Be("Test Manager");
    }

    [Fact]
    public async Task LatestTemplate_IsNotChangedByTestMutations()
    {
        await using (var first = await IntegrationPostgresServer.CreateLatestDatabaseAsync())
        {
            await using var conn = new NpgsqlConnection(first.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "DELETE FROM \"AspNetUsers\" WHERE \"UserName\" = 'test_observer'", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        await using var second = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using var conn2 = new NpgsqlConnection(second.ConnectionString);
        await conn2.OpenAsync();
        await using var check = new NpgsqlCommand(
            "SELECT COUNT(*) FROM \"AspNetUsers\" WHERE \"UserName\" = 'test_observer'", conn2);
        (await check.ExecuteScalarAsync()).Should().Be(1L, "эталонная БД не меняется мутациями копий");
    }

    [Fact]
    public async Task LatestTemplate_IsQuiescentBeforeCloning()
    {
        await using var probe = await IntegrationPostgresServer.CreateLatestDatabaseAsync();

        await using var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync();
        await using (var cmd = new NpgsqlCommand(
            "SELECT datallowconn FROM pg_database WHERE datname = @name", admin))
        {
            cmd.Parameters.AddWithValue("name", "wintime_it_template_latest");
            (await cmd.ExecuteScalarAsync()).Should().Be(false);
        }
        await using (var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM pg_stat_activity " +
            "WHERE datname = @name AND pid <> pg_backend_pid()", admin))
        {
            cmd.Parameters.AddWithValue("name", "wintime_it_template_latest");
            (await cmd.ExecuteScalarAsync()).Should().Be(0L);
        }

        // Параллельные клоны: ни один не падает с "source database is being accessed by other users".
        var clones = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => IntegrationPostgresServer.CreateLatestDatabaseAsync()));
        foreach (var clone in clones)
            await clone.DisposeAsync();
    }
```

- [ ] **Step 6: Прогнать все инфраструктурные тесты**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~IntegrationPostgresServerTests"`
Expected: 6 PASS (включая тесты Task 3).

- [ ] **Step 7: Commit**

```bash
git add Wintime.Control.Tests.Integration/Infrastructure/
git commit -m "test(infra): эталонная БД через MigrationRunner с quiesce и клонированием

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 5: `IntegrationTestFactory` на клоне эталонной БД

**Files:**
- Modify: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationTestFactory.cs`

**Interfaces:**
- Consumes: `IntegrationPostgresServer.CreateLatestDatabaseAsync` (Task 4), `IntegrationTestDatabase` (Task 2), `IntegrationTestHostConfiguration.Configure` + `TestUserSeed.SeedAsync` (Task 1).
- Produces: внешний интерфейс `IntegrationTestFactory` неизменен (IClassFixture 87 классов не трогаем); добавляются test-only точки расширения для fault injection Task 7:
  - `internal Func<Task>? BeforeHostStartForTesting { get; set; }`
  - `internal Func<ValueTask>? HostDisposeOverrideForTesting { get; set; }`
  - `internal Func<ValueTask>? LeaseDisposeOverrideForTesting { get; set; }`

- [ ] **Step 1: Переписать `IntegrationTestFactory.cs`**

```csharp
using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Entities;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Фабрика WebApplicationFactory на клоне эталонной БД общего PostgreSQL-сервера.
/// Разделяется между всеми тестами в классе через IClassFixture.
/// Схему не применяет: клон уже содержит последнюю схему эталонной БД.
/// </summary>
public class IntegrationTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private IntegrationTestDatabase? _database;

    // Идентификаторы тестовых данных, доступных во всех тестах
    public Guid TestImmId { get; } = Guid.NewGuid();
    public string TestAdjusterId { get; private set; } = string.Empty;
    public Guid TestMoldId { get; } = Guid.NewGuid();
    public Guid TestProductTypeId { get; } = Guid.NewGuid();
    public Guid TestProductId { get; } = Guid.NewGuid();   // изделие «0» типа TestProductTypeId (PZP-19)
    public Guid TestTemplateId { get; } = Guid.NewGuid();

    // Test-only точки расширения для fault injection (см. InfrastructureFaultInjectionTests).
    internal Func<Task>? BeforeHostStartForTesting { get; set; }
    internal Func<ValueTask>? HostDisposeOverrideForTesting { get; set; }
    internal Func<ValueTask>? LeaseDisposeOverrideForTesting { get; set; }

    private string ConnectionString => _database?.ConnectionString
        ?? throw new InvalidOperationException(
            "IntegrationTestFactory: обращение к Services до InitializeAsync — БД ещё не выдана.");

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        IntegrationTestHostConfiguration.Configure(builder, ConnectionString);

    public async Task InitializeAsync()
    {
        try
        {
            _database = await IntegrationPostgresServer.CreateLatestDatabaseAsync();

            if (BeforeHostStartForTesting != null)
                await BeforeHostStartForTesting();

            // Доступ к Services запускает хост: Program.cs выполняет только
            // прикладной сид; схему ни Program, ни фабрика не применяют.
            using var scope = Services.CreateScope();

            TestAdjusterId = await TestUserSeed.SeedAsync(scope.ServiceProvider);
            await SeedTestEntitiesAsync(scope.ServiceProvider);
        }
        catch (Exception primary)
        {
            // Не полагаемся на последующий DisposeAsync: предпринимаем обе
            // независимые попытки — освободить host и lease.
            var hostError = await TryDisposeHostAsync();
            var leaseError = await TryDisposeLeaseAsync();
            var cleanupErrors = new[] { hostError, leaseError }.Where(e => e != null).ToArray();
            if (cleanupErrors.Length == 0)
                ExceptionDispatchInfo.Throw(primary);
            throw new AggregateException(
                "Инициализация IntegrationTestFactory завершилась ошибкой; " +
                "компенсирующая очистка также дала сбой.",
                new[] { primary }.Concat(cleanupErrors)!);
        }
    }

    public new async Task DisposeAsync()
    {
        // Обе попытки независимы: ошибка host не отменяет освобождение lease.
        var hostError = await TryDisposeHostAsync();
        var leaseError = await TryDisposeLeaseAsync();

        if (hostError != null && leaseError != null)
            throw new AggregateException(hostError, leaseError);
        if (hostError != null)
            ExceptionDispatchInfo.Throw(hostError);
        if (leaseError != null)
            ExceptionDispatchInfo.Throw(leaseError);
    }

    private async Task<Exception?> TryDisposeHostAsync()
    {
        try
        {
            if (HostDisposeOverrideForTesting != null)
                await HostDisposeOverrideForTesting();
            else
                await base.DisposeAsync();
            return null;
        }
        catch (Exception ex) { return ex; }
    }

    private async Task<Exception?> TryDisposeLeaseAsync()
    {
        if (_database == null)
            return null;
        try
        {
            if (LeaseDisposeOverrideForTesting != null)
                await LeaseDisposeOverrideForTesting();
            else
                await _database.DisposeAsync();
            return null;
        }
        catch (Exception ex) { return ex; }
    }

    // ... SeedTestEntitiesAsync, CreateFreshImmAsync, CreateFreshMoldAsync,
    // CreateProductTypeAsync, TestTemplateJson — переносятся из текущей версии БЕЗ изменений.
}
```

Исполнитель переносит из текущего файла без изменений: `SeedTestEntitiesAsync`, `CreateFreshImmAsync`, `CreateFreshMoldAsync`, `CreateProductTypeAsync`, константу `TestTemplateJson`. Удаляются: поле `_postgres`, `SeedTestUsersAsync`, `EnsureUserAsync`, `RemoveHostedServicesByName`, блок `MigrationRunner` в `InitializeAsync`. `TestUserSeed.SeedAsync` идемпотентен — повторный сид на клоне (уже содержащем пользователей из эталона) только заполняет `TestAdjusterId`.

- [ ] **Step 2: Собрать и прогнать представительные классы**

Run:
```powershell
dotnet build Wintime.Control.Tests.Integration
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~AppInfoTests"
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~AuthControllerTests"
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~ShiftStaffingDefaultLeadApiTests"
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~UnplannedRunPersistenceTests"
```
Expected: все зелёные (AppInfoTests — сценарий `WithWebHostBuilder`; ShiftStaffingDefaultLeadApiTests — `ControlledFactoryClock`; UnplannedRunPersistenceTests — класс вне коллекции). Допускается, что одиночный класс не стал быстрее (однократная подготовка эталонной БД).

- [ ] **Step 3: Прогнать всю коллекцию Integration (без Migrations)**

Run: `dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName!~Migrations"`
Expected: зелёный; один контейнер на процесс. Migration-классы пока на собственных контейнерах и в фильтр не входят.

- [ ] **Step 4: Commit**

```bash
git add Wintime.Control.Tests.Integration/Infrastructure/IntegrationTestFactory.cs
git commit -m "test(infra): IntegrationTestFactory на клоне эталонной БД общего сервера

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 6: Migration-тесты на пустые БД общего сервера

**Files:**
- Modify: все 11 файлов `Wintime.Control.Tests.Integration/Migrations/*.cs`

**Interfaces:**
- Consumes: `IntegrationPostgresServer.CreateEmptyDatabaseAsync`, `IntegrationTestDatabase.ConnectionString` (Task 3).
- Produces: ни один файл в `Wintime.Control.Tests.Integration` вне `IntegrationPostgresServer.cs` не содержит `PostgreSqlBuilder`/`PostgreSqlContainer`.

Одинаковая трансформация каждого файла (пример — `AddProductsMigrationTests.cs`; в `MigrationRunnerTests.cs` поле называется `_postgres`):

- [ ] **Step 1: Трансформировать все 11 файлов**

В каждом файле:
1. Удалить `using Testcontainers.PostgreSql;` и поле контейнера; добавить `using Wintime.Control.Tests.Integration.Infrastructure;`.
2. Заменить жизненный цикл:

```csharp
    private IntegrationTestDatabase? _db;

    public async Task InitializeAsync() =>
        _db = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();

    public async Task DisposeAsync()
    {
        if (_db != null)
            await _db.DisposeAsync();
    }
```
3. Заменить все `_pg.GetConnectionString()` / `_postgres.GetConnectionString()` на `_db!.ConnectionString` (в файлах: `AddProductsMigrationTests` — 2 места, `EnforceSingleActiveTaskPerImmMigrationTests` — 2, `MigrationRunnerTests` — 6, `ProductRunnerWeightMigrationTests` — 3, `Pzp24ProductPartWeightMigrationTests` — 3, `Pzp31ActualOperatorIntervalsMigrationTests` — 4, `Pzp31ShiftClosuresMigrationTests` — 4, `Pzp32ShiftLeadStaffingMigrationTests` — 3, `Pzp36CavitiesMigrationTests` — 3, `ShiftDefaultLeadMigrationTests` — 3, `UserCreatedAtMigrationTests` — 3).

В `MigrationRunnerTests.cs`: тесты `MissingConnectionString_ReturnsNonZero` и `UnreachableDatabase_ReturnsNonZeroWithoutLongWait` и их утверждения **не меняются** (первый не трогает БД, второй строит недоступный адрес из `_db!.ConnectionString`).

SQL-сиды, проверки и ожидаемые ошибки миграций не переписываются — только получение строки подключения и освобождение ресурсов.

- [ ] **Step 2: Проверить отсутствие собственных контейнеров**

Run (Grep): `PostgreSqlBuilder|PostgreSqlContainer` в `Wintime.Control.Tests.Integration/**/*.cs`
Expected: совпадения только в `Infrastructure/IntegrationPostgresServer.cs`.

- [ ] **Step 3: Собрать и прогнать весь namespace Migrations**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~Migrations"`
Expected: все 32 migration-теста зелёные. Проверка `TemplateInitializationCount=0` в migration-only testhost здесь не выполняется — фильтр `~Migrations` не включает инфраструктурные тесты (namespace `Infrastructure`); эта приёмка — Task 8 Step 3.

- [ ] **Step 4: Commit**

```bash
git add Wintime.Control.Tests.Integration/Migrations/
git commit -m "test(migrations): перевести migration-тесты на пустые БД общего сервера

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 7: Fault-injection тесты очистки и ошибок

**Files:**
- Create: `Wintime.Control.Tests.Integration/Infrastructure/InfrastructureFaultInjectionTests.cs`

**Interfaces:**
- Consumes: `IntegrationTestFactory` + его test-only свойства (Task 5), `IntegrationPostgresServer` (Task 3–4).
- Produces: ничего нового для других задач.

Fault injection применяется только к отдельному экземпляру `IntegrationTestFactory`: общий сервер и эталонная БД остаются валидными, заглушки подменяют только границы host/lease конкретной фабрики.

- [ ] **Step 1: Создать `InfrastructureFaultInjectionTests.cs`**

```csharp
using FluentAssertions;
using Npgsql;
using Xunit;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Ошибки инициализации и очистки отдельной фабрики: компенсация lease,
/// сохранение первичного исключения, агрегация ошибок очистки.
/// Process-wide состояние IntegrationPostgresServer не затрагивается.
/// </summary>
[Collection("Integration")]
public class InfrastructureFaultInjectionTests
{
    [Fact]
    public async Task InitializationFailure_ReleasesAcquiredLease()
    {
        var factory = new IntegrationTestFactory();
        factory.BeforeHostStartForTesting = () =>
            throw new InvalidOperationException("boom before host start");

        var act = () => factory.InitializeAsync();

        var ex = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        ex.Message.Should().Be("boom before host start", "первичное исключение сохраняется");

        // Lease компенсирован без ожидания штатного DisposeAsync:
        // новых БД с неизвестными именами проверить нельзя, но сервер остаётся
        // консистентным — новые lease выдаются и удаляются.
        await using var lease = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using var conn = new NpgsqlConnection(lease.ConnectionString);
        await conn.OpenAsync();
    }

    [Fact]
    public async Task Cleanup_PreservesPrimaryExceptionAndAttemptsAllSteps()
    {
        var factory = new IntegrationTestFactory();
        var leaseCleanupAttempted = false;
        factory.BeforeHostStartForTesting = () =>
            throw new InvalidOperationException("primary init failure");
        factory.LeaseDisposeOverrideForTesting = () =>
        {
            leaseCleanupAttempted = true;
            throw new InvalidOperationException("lease cleanup failure");
        };

        var act = () => factory.InitializeAsync();

        var aggregate = (await act.Should().ThrowAsync<AggregateException>()).Which;
        aggregate.InnerExceptions.Should().Contain(e => e.Message == "primary init failure");
        aggregate.InnerExceptions.Should().Contain(e => e.Message == "lease cleanup failure");
        leaseCleanupAttempted.Should().BeTrue("ошибка host не отменяет очистку lease");
    }

    [Fact]
    public async Task Dispose_WithoutPrimaryError_AggregatesCleanupErrors()
    {
        var factory = new IntegrationTestFactory();
        await factory.InitializeAsync();

        factory.HostDisposeOverrideForTesting = () =>
            throw new InvalidOperationException("host cleanup failure");
        factory.LeaseDisposeOverrideForTesting = () =>
            throw new InvalidOperationException("lease cleanup failure");

        var act = () => factory.DisposeAsync();

        var aggregate = (await act.Should().ThrowAsync<AggregateException>()).Which;
        aggregate.InnerExceptions.Should().HaveCount(2);
        aggregate.InnerExceptions.Should().Contain(e => e.Message == "host cleanup failure");
        aggregate.InnerExceptions.Should().Contain(e => e.Message == "lease cleanup failure");
    }
}
```

Внимание: в третьем тесте подменённый `LeaseDisposeOverrideForTesting` НЕ удаляет реальную БД — осиротевшая БД класса останется в контейнере до конца процесса и будет удалена Reaper вместе с ним. Это допустимо (имена уникальны, на другие тесты не влияет); физическое удаление после подмены не требуется.

- [ ] **Step 2: Прогнать**

Run: `dotnet build Wintime.Control.Tests.Integration && dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~InfrastructureFaultInjectionTests"`
Expected: 3 PASS.

- [ ] **Step 3: Commit**

```bash
git add Wintime.Control.Tests.Integration/Infrastructure/InfrastructureFaultInjectionTests.cs
git commit -m "test(infra): fault-injection тесты компенсации lease и сохранения первичной ошибки

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 8: Ручная приёмка инфраструктурных сценариев (UC-8, UC-9)

Неавтоматизируемые проверки спеки; результаты фиксируются в perf-файле Task 0.

- [ ] **Step 1: `TESTCONTAINERS_RYUK_DISABLED=true`**

Run (PowerShell, отдельный процесс):
```powershell
$env:TESTCONTAINERS_RYUK_DISABLED = "true"
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~EmptyDatabases_StartWithoutApplicationSchema"
$env:TESTCONTAINERS_RYUK_DISABLED = $null
```
Expected: тест падает с `InvalidOperationException` этапа «проверка Resource Reaper»; `docker ps -a` не показывает нового контейнера `postgres:16-alpine` от этого прогона (частично созданного PostgreSQL-контейнера нет). Результат записать в `docs/superpowers/plans/integration-perf-baseline.md`.

- [ ] **Step 2: Два последовательных прогона — очистка контейнеров**

Run (PowerShell): полный прогон с TRX, затем сразу второй; после каждого, с ожиданием до 60 с для асинхронной работы Resource Reaper:
```powershell
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-cleanup-1.trx"
Start-Sleep -Seconds 60
docker ps -a --filter "label=org.testcontainers" # не должно быть контейнеров первого прогона
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-cleanup-2.trx"
Start-Sleep -Seconds 60
docker ps -a --filter "label=org.testcontainers"
```
Expected: после каждого прогона ни запущенных, ни остановленных созданных контейнеров; `ContainerId`/`ResourceReaperSessionId` прогонов различаются (из вывода инфраструктурных тестов в TRX). Зафиксировать в perf-файле.

- [ ] **Step 3: Migration-only testhost**

Run: `dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~Migrations|FullyQualifiedName~EmptyDatabases_StartWithoutApplicationSchema"`
Expected: зелёный; в TRX output теста `EmptyDatabases_StartWithoutApplicationSchema`: `ContainerStartCount=1`, `TemplateInitializationCount=0`. Зафиксировать.

- [ ] **Step 4: Ветка «сбой после частичного создания контейнера» — кодовая проверка**

Ручного сценария с падающим `StartAsync` в плане нет (воспроизвести детерминированно нельзя без изменения production-пути сервера). Приёмка спеки №7 по этой ветке закрывается код-ревью `IntegrationPostgresServer.StartServerAsync`: при исключении из `container.StartAsync()` выполняется явный `container.DisposeAsync()`; ошибка освобождения не заменяет первичный сбой (`AggregateException` с обоими); первичная ошибка оборачивается в `InvalidOperationException` этапа «запуск контейнера» с исходным inner exception. Рецензент фиксирует этот пункт в perf-файле отдельной строкой как «покрыто код-ревью, не ручным сценарием». Контейнер при таком сбое остаётся под меткой Resource Reaper той же session — очистка подтверждается Step 2 (отсутствие контейнеров после прогонов).

- [ ] **Step 5: Commit**

```bash
git add docs/superpowers/plans/integration-perf-baseline.md
git commit -m "docs: приёмка инфраструктурных сценариев этапа 1A (Reaper, очистка, migration-only)

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 9: Полная функциональная приёмка 1A

- [ ] **Step 1: Unit-тесты**

Run: `dotnet test Wintime.Control.Tests.Unit`
Expected: зелёный (проект не затрагивался — подтверждение).

- [ ] **Step 2: Полный прогон Integration**

Run: `dotnet build Wintime.Control.sln && dotnet test Wintime.Control.Tests.Integration --no-build`
Expected: полностью зелёный, включая новые инфраструктурные тесты. Предсуществующие падения из baseline-файла не маскируются; новых падений быть не должно.

- [ ] **Step 3: Точечные прогоны спеки**

Run:
```powershell
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~Migrations.AddProductsMigrationTests.AddProducts_MigratesExistingTypesOrdersAndTasks"
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~AppInfoTests"
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~ShiftStaffingDefaultLeadApiTests"
```
Expected: один migration-метод, класс с `WithWebHostBuilder`, класс с `ControlledFactoryClock` — зелёные.

- [ ] **Step 4: Проверка команд CI**

Run (Grep): `--parallel` в `.github/workflows/ci.yml` и скриптах запуска
Expected: отсутствует; команды Unit → Integration не изменились (diff задач 1–9 их не трогал).

- [ ] **Step 5: Commit**

Если есть изменения perf-файла — commit. Иначе шаг пропускается.

---

### Task 10: Замер 1A (3 прогона) и сравнение с baseline

- [ ] **Step 1: Три прогона 1A**

Run (PowerShell):
```powershell
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1a-1.trx"
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1a-2.trx"
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1a-3.trx"
```

- [ ] **Step 2: Анализ TRX и заполнение perf-файла**

Извлечь из TRX (тот же набор существующих тестов, что в baseline; новые инфраструктурные тесты — отдельной строкой): wall-clock, сумма длительностей методов, медианы, разброс; из output инфраструктурных тестов — `ContainerStartCount=1`, `TemplateInitializationCount=1`. Дописать таблицу сравнения в `docs/superpowers/plans/integration-perf-baseline.md`.

Критерий 1A: медиана полного прогона 1A ≤ 50 % медианы трёх базовых прогонов; отсутствуют новые flaky-ошибки в трёх прогонах. Если цель по времени не достигнута — сначала анализ TRX, переход к 1B допустим только после функциональной приёмки 1A, результаты подэтапов не смешивать.

- [ ] **Step 3: Commit**

```bash
git add docs/superpowers/plans/integration-perf-baseline.md
git commit -m "docs: замер 1A и сравнение с baseline

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 11: Подэтап 1B — tmpfs для каталога данных

**Files:**
- Modify: `Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServer.cs` (единственная строка конфигурации builder)

- [ ] **Step 1: Добавить tmpfs mount**

В `StartServerAsync` единая точка конфигурации становится:

```csharp
        var container = new PostgreSqlBuilder()
            .WithImage("postgres:16-alpine")
            .WithTmpfsMount("/var/lib/postgresql/data")
            .Build();
```

Если Docker не поддерживает tmpfs или память недоступна — запуск контейнера упадёт в этапе «запуск контейнера» явной ошибкой без fallback на диск (поведение уже реализовано в Task 3).

- [ ] **Step 2: Подтвердить tmpfs**

Run:
```powershell
dotnet build Wintime.Control.Tests.Integration
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~EmptyDatabases_StartWithoutApplicationSchema"
```
В отдельном окне во время прогона (или по логам контейнера до остановки): `docker inspect <ContainerId> --format "{{json .Mounts}}"` — содержит mount с `"Type":"tmpfs"` и `"Destination":"/var/lib/postgresql/data"`. ContainerId берётся из тестового output. На Docker Desktop поле `.HostConfig.Tmpfs` может быть `null` даже при активном tmpfs, поэтому проверяется фактический список `.Mounts`. Зафиксировать в perf-файле.

- [ ] **Step 3: Полный прогон и три замера 1B**

Run:
```powershell
dotnet test Wintime.Control.Tests.Integration --no-build   # функциональная приёмка 1B
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1b-1.trx"
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1b-2.trx"
dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1b-3.trx"
```
Expected: зелёный; нет OOM и ошибок записи; во время прогона `docker stats` не показывает роста памяти контейнера к лимиту Docker VM (≈16 ГБ). Зафиксировать фактическое потребление.

- [ ] **Step 4: Сравнение 1B с 1A**

Дописать в perf-файл медианы и разброс 1B, эффект в секундах и процентах относительно 1A. Если различие в пределах разброса — зафиксировать как «неподтверждённое ускорение».

- [ ] **Step 5: Commit**

```bash
git add Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServer.cs docs/superpowers/plans/integration-perf-baseline.md
git commit -m "test(infra): tmpfs для каталога данных общего PostgreSQL-сервера (1B)

Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

## Self-Review — соответствие спеке

| Требование спеки | Задача |
| --- | --- |
| UC-1, UC-2 (один контейнер, клоны, изоляция) | Task 3–5, тесты `LatestDatabases_*`, `LatestTemplate_IsNotChangedByTestMutations` |
| UC-3 (migration-only, `TemplateInitializationCount=0`) | Task 3 (empty без template), Task 6, Task 8 Step 3 |
| UC-4 (потокобезопасность, уникальные имена) | Task 3 (`ConcurrentCreateAndDispose_...`), Lazy ExecutionAndPublication |
| UC-5 (lease: ClearPool + DROP только своей БД) | Task 2 |
| UC-6 (без reuse, новый контейнер на процесс) | Task 8 Step 2 |
| UC-7 (одиночный класс/метод) | Task 5 Step 2, Task 9 Step 3 |
| UC-8 (faulted init, ненулевой runner, компенсация) | Task 3 `WrapWithCompensation`, Task 4, Task 7 |
| UC-9 (Reaper обязателен, аварийная очистка) | Task 3 Step 3 (этапы 1–2), Task 8 |
| UC-10 (порядок Unit → Integration) | Task 9 Steps 1, 4 |
| UC-11 (tmpfs, явная ошибка без fallback) | Task 11 |
| Обязательный quiesce + `IS_TEMPLATE` | Task 4 Step 3, тест `LatestTemplate_IsQuiescentBeforeCloning` |
| Диагностика `ContainerId`/`ResourceReaperSessionId`/счётчики + TRX output | Task 3, вывод `_output.WriteLine` в инфраструктурных тестах |
| Методика трёх прогонов baseline/1A/1B | Task 0, 10, 11 |
| Критерий «не остаётся PostgreSqlBuilder вне сервера» | Task 6 Step 2 |
| Приёмка RYUK_DISABLED | Task 8 Step 1 |

Открытые точки, которые исполнитель может уточнить без смены поведения: точные имена таблиц сидов в тестах Task 4 (`"Shifts"`, `"AspNetUsers"`, `"Templates"` — сверить с `ControlDbContext`), число записей дефолтной смены.
