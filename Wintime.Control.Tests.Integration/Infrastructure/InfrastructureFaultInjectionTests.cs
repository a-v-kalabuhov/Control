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

        factory.AcquiredDatabaseNameForTesting.Should().NotBeNull(
            "lease выдаётся до инжектируемой ошибки запуска host");
        await using var admin = await IntegrationPostgresServer.OpenAdminConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM pg_database WHERE datname = @name", admin);
        cmd.Parameters.AddWithValue("name", factory.AcquiredDatabaseNameForTesting!);
        (await cmd.ExecuteScalarAsync()).Should().Be(0L,
            "компенсирующая очистка должна удалить выданную БД");

        // Сервер остаётся консистентным: новые lease выдаются и удаляются.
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
