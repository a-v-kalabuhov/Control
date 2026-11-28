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
        counts.Should().Equal(new long[] { 0, 0 }, "пустая БД не содержит ни таблиц приложения, ни __EFMigrationsHistory");

        _output.WriteLine($"ContainerStartCount={IntegrationPostgresServer.ContainerStartCount}");
        _output.WriteLine($"TemplateInitializationCount={IntegrationPostgresServer.TemplateInitializationCount}");
    }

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
}
