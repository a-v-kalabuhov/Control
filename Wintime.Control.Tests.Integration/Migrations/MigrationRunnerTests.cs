using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Migrations;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Wintime.Control.Tests.Integration.Migrations;

public class MigrationRunnerTests : IAsyncLifetime
{
    private IntegrationTestDatabase? _db;

    public async Task InitializeAsync() =>
        _db = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();

    public async Task DisposeAsync()
    {
        if (_db != null)
            await _db.DisposeAsync();
    }

    [Fact]
    public async Task EmptyDatabase_AppliesAllMigrationsFromCurrentAssembly()
    {
        var result = await RunAsync(_db!.ConnectionString);

        result.Should().Be(0);
        await using var db = NewContext(_db!.ConnectionString);
        var expected = db.Database.GetMigrations().OrderBy(id => id).ToArray();
        var applied = await GetAppliedMigrationsAsync(_db!.ConnectionString);
        applied.Should().Equal(expected);
    }

    [Fact]
    public async Task SecondRun_SucceedsWithoutChangingMigrationHistory()
    {
        (await RunAsync(_db!.ConnectionString)).Should().Be(0);
        var before = await GetAppliedMigrationsAsync(_db!.ConnectionString);

        var result = await RunAsync(_db!.ConnectionString);

        result.Should().Be(0);
        var after = await GetAppliedMigrationsAsync(_db!.ConnectionString);
        after.Should().Equal(before);
    }

    [Fact]
    public async Task LongMigration_IgnoresConnectionStringCommandTimeout()
    {
        await using var db = NewContext(_db!.ConnectionString);
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith("_CompactTelemetryStreams"));
        await migrator.MigrateAsync(all[all.IndexOf(target) - 1]);

        var builder = new NpgsqlConnectionStringBuilder(_db!.ConnectionString)
        {
            CommandTimeout = 1,
            Pooling = false
        };
        await using var blocker = new NpgsqlConnection(_db!.ConnectionString);
        await blocker.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand(
            "LOCK TABLE \"Telemetry\" IN ACCESS EXCLUSIVE MODE", blocker, transaction))
        {
            await lockCommand.ExecuteNonQueryAsync();
        }

        var run = RunAsync(builder.ConnectionString);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            run.IsCompleted.Should().BeFalse(
                "DDL должна ждать снятия блокировки, а не завершаться по CommandTimeout=1");
        }
        finally
        {
            await transaction.CommitAsync();
        }

        (await run).Should().Be(0);
    }

    [Fact]
    public async Task EmptyDatabase_CreatesInstallationRow()
    {
        (await RunAsync(_db!.ConnectionString)).Should().Be(0);
        (await ReadInstallationIdAsync(_db!.ConnectionString)).Should().Be(Guid.Parse(TestInstallationId));
    }

    [Fact]
    public async Task SameId_SecondRun_Succeeds()
    {
        (await RunAsync(_db!.ConnectionString)).Should().Be(0);
        (await RunAsync(_db!.ConnectionString)).Should().Be(0);
    }

    [Fact]
    public async Task DifferentId_Fails_WithoutOverwrite()
    {
        (await RunAsync(_db!.ConnectionString)).Should().Be(0);
        (await RunAsync(_db!.ConnectionString, Guid.NewGuid().ToString())).Should().NotBe(0);
        (await ReadInstallationIdAsync(_db!.ConnectionString)).Should().Be(Guid.Parse(TestInstallationId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task MissingOrInvalidId_Fails(string? id)
    {
        (await RunAsync(_db!.ConnectionString, id)).Should().NotBe(0);
        // Невалидный ID отклоняется до миграций: схема не создаётся вовсе.
        (await GetMigrationsTableExistsAsync(_db!.ConnectionString)).Should().BeFalse();
    }

    [Fact]
    public async Task ExistingDatabaseWithoutRow_GetsRowOnUpgrade()
    {
        await using (var db = NewContext(_db!.ConnectionString))
            await db.Database.MigrateAsync();          // схема есть, строки нет — как при апгрейде
        (await RunAsync(_db!.ConnectionString)).Should().Be(0);
        (await ReadInstallationIdAsync(_db!.ConnectionString)).Should().Be(Guid.Parse(TestInstallationId));
    }

    [Fact]
    public async Task MissingConnectionString_ReturnsNonZero()
    {
        var configuration = new ConfigurationBuilder().Build();

        var result = await MigrationRunner.RunAsync(configuration, NullLogger.Instance);

        result.Should().NotBe(0);
    }

    [Fact]
    public async Task UnreachableDatabase_ReturnsNonZeroWithoutLongWait()
    {
        var builder = new NpgsqlConnectionStringBuilder(_db!.ConnectionString)
        {
            Host = "127.0.0.1",
            Port = 1,
            Timeout = 1,
            CommandTimeout = 1,
            Pooling = false
        };

        var result = await RunAsync(builder.ConnectionString);

        result.Should().NotBe(0);
    }

    internal const string TestInstallationId = "11111111-1111-1111-1111-111111111111";

    private static Task<int> RunAsync(string connectionString, string? installationId = TestInstallationId)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Installation:Id"] = installationId,
            })
            .Build();
        return MigrationRunner.RunAsync(configuration, NullLogger.Instance);
    }

    private static async Task<bool> GetMigrationsTableExistsAsync(string cs)
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL", conn);
        return (bool)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<Guid?> ReadInstallationIdAsync(string cs)
    {
        await using var db = NewContext(cs);
        return await db.InstallationSettings.Select(s => (Guid?)s.InstallationId).SingleOrDefaultAsync();
    }

    private static ControlDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<ControlDbContext>()
            .UseNpgsql(connectionString)
            .Options);

    private static async Task<IReadOnlyList<string>> GetAppliedMigrationsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<string>();
        while (await reader.ReadAsync())
            result.Add(reader.GetString(0));
        return result;
    }
}
