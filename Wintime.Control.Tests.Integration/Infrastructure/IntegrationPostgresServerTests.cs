using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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
        using var initializationGate =
            await IntegrationPostgresServer.LockTemplateInitializationForTestingAsync();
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
        counts.Should().Equal(new long[] { 0, 0 }, "пустая БД не содержит ни таблиц приложения, ни __EFMigrationsHistory");

        _output.WriteLine($"ContainerStartCount={IntegrationPostgresServer.ContainerStartCount}");
        _output.WriteLine($"TemplateInitializationCount={IntegrationPostgresServer.TemplateInitializationCount}");
    }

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
            "SELECT COUNT(*) FROM \"Users\" WHERE \"UserName\" IN " +
            "('test_manager','test_adjuster','test_observer','test_inactive')", conn))
            (await cmd.ExecuteScalarAsync()).Should().Be(4L);

        // Случайных сущностей конкретной фабрики в эталонной БД нет.
        await using (var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM \"Templates\" WHERE \"Name\" = 'Test Template'", conn))
            (await cmd.ExecuteScalarAsync()).Should().Be(0L);
    }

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
                "UPDATE \"Users\" SET \"FullName\" = 'Changed In First' WHERE \"UserName\" = 'test_manager'", conn1);
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var conn2 = new NpgsqlConnection(second.ConnectionString))
        {
            await conn2.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT \"FullName\" FROM \"Users\" WHERE \"UserName\" = 'test_manager'", conn2);
            (await cmd.ExecuteScalarAsync()).Should().Be("Test Manager");
        }

        // И в следующей копии.
        await using var third = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using var conn3 = new NpgsqlConnection(third.ConnectionString);
        await conn3.OpenAsync();
        await using (var cmd = new NpgsqlCommand(
            "SELECT \"FullName\" FROM \"Users\" WHERE \"UserName\" = 'test_manager'", conn3))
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
                "DELETE FROM \"Users\" WHERE \"UserName\" = 'test_observer'", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        await using var second = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using var conn2 = new NpgsqlConnection(second.ConnectionString);
        await conn2.OpenAsync();
        await using var check = new NpgsqlCommand(
            "SELECT COUNT(*) FROM \"Users\" WHERE \"UserName\" = 'test_observer'", conn2);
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

    [Fact]
    public async Task DisposedDatabase_IsRemoved()
    {
        var factories = new Func<Task<IntegrationTestDatabase>>[]
        {
            IntegrationPostgresServer.CreateLatestDatabaseAsync,
            IntegrationPostgresServer.CreateEmptyDatabaseAsync
        };

        foreach (var createDatabase in factories)
        {
            await using var db = await createDatabase();
            var name = db.DatabaseName;
            await using (var conn = new NpgsqlConnection(db.ConnectionString))
                await conn.OpenAsync();

            await db.DisposeAsync();

            await using var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT COUNT(*) FROM pg_database WHERE datname = @name", admin);
            cmd.Parameters.AddWithValue("name", name);
            (await cmd.ExecuteScalarAsync()).Should().Be(0L,
                $"удалённой БД '{name}' не должно быть в pg_database");

            // Повторный DisposeAsync безопасен.
            await db.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeAsync_DropFailureContainsDatabaseName()
    {
        await using var db = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();
        var attempts = 0;
        db.BeforeDropForTesting = () =>
        {
            attempts++;
            return attempts == 1
                ? Task.FromException(new InvalidOperationException("transient drop failure"))
                : Task.CompletedTask;
        };

        var act = async () => await db.DisposeAsync();

        var exception = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        exception.Message.Should().Contain(db.DatabaseName);
        exception.InnerException?.Message.Should().Be("transient drop failure");

        await db.DisposeAsync(); // удалить БД после восстановления transient-ошибки
    }

    [Fact]
    public async Task DisposeAsync_AfterTransientDropFailure_RetriesDrop()
    {
        await using var db = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();
        var attempts = 0;
        db.BeforeDropForTesting = () =>
        {
            attempts++;
            return attempts == 1
                ? Task.FromException(new InvalidOperationException("transient drop failure"))
                : Task.CompletedTask;
        };

        var firstDispose = async () => await db.DisposeAsync();
        await firstDispose.Should().ThrowAsync<InvalidOperationException>();

        await db.DisposeAsync();

        attempts.Should().Be(2, "после transient-ошибки DROP должен быть повторён");
        await using var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM pg_database WHERE datname = @name", admin);
        cmd.Parameters.AddWithValue("name", db.DatabaseName);
        (await cmd.ExecuteScalarAsync()).Should().Be(0L);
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
}
