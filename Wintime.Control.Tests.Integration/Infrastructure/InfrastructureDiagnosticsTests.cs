using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wintime.Control.Core.Entities;
using Xunit;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Диагностика и освобождение ресурсов на ошибочных путях тестовой инфраструктуры.
/// Process-wide сервер не переводится в faulted state.
/// </summary>
[Collection("Integration")]
public class InfrastructureDiagnosticsTests
{
    [Fact]
    public async Task TestUserSeed_WhenIdentityRejectsUser_ReportsIdentityErrors()
    {
        await using var db = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using (var connection = new NpgsqlConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "DELETE FROM \"Users\" WHERE \"UserName\" IN " +
                "('test_manager','test_adjuster','test_observer','test_inactive')", connection);
            await command.ExecuteNonQueryAsync();
        }

        await using var host = new RejectingPasswordHostFactory(db.ConnectionString);
        using var scope = host.Services.CreateScope();

        var act = async () => await TestUserSeed.SeedAsync(scope.ServiceProvider);

        var exception = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        exception.Message.Should().Contain("test_manager");
        exception.Message.Should().Contain("TestRejected");
        exception.Message.Should().Contain("Пароль отклонён тестовым валидатором");
    }

    [Fact]
    public async Task TemplateMigrations_WhenRunnerFails_WriteDetailedDiagnostics()
    {
        var connectionString = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 1,
            Database = "wintime_it_diagnostics",
            Username = "postgres",
            Password = "postgres",
            Timeout = 1,
            CommandTimeout = 1,
            Pooling = false
        }.ConnectionString;
        await using var diagnostics = new StringWriter();

        var result = await TemplateDatabaseInitializer.RunMigrationsAsync(connectionString, diagnostics);

        result.Should().NotBe(0);
        diagnostics.ToString().Should().Contain("EF Core migrations failed");
        diagnostics.ToString().Should().Contain("Npgsql");
    }

    [Fact]
    public async Task ResourceReaperCheck_WhenInvalidOperationFails_AddsInitializationStage()
    {
        var primary = new InvalidOperationException("docker endpoint unavailable");

        var act = async () => await IntegrationPostgresServer.ExecuteResourceReaperCheckAsync<object>(
            () => Task.FromException<object>(primary));

        var exception = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        exception.Message.Should().Contain("Этап 'проверка Resource Reaper'");
        exception.InnerException.Should().BeSameAs(primary);
    }

    [Fact]
    public async Task OpenConnection_WhenOpenFails_DisposesConnection()
    {
        var connection = new FailingDbConnection();

        var act = async () => await IntegrationPostgresServer.OpenConnectionAsync(connection);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Be("open failed");
        connection.DisposedForTesting.Should().BeTrue();
    }

    private sealed class RejectingPasswordHostFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;

        public RejectingPasswordHostFactory(string connectionString) =>
            _connectionString = connectionString;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            IntegrationTestHostConfiguration.Configure(builder, _connectionString);
            builder.ConfigureServices(services =>
                services.AddSingleton<IPasswordValidator<User>, RejectingPasswordValidator>());
        }
    }

    private sealed class RejectingPasswordValidator : IPasswordValidator<User>
    {
        public Task<IdentityResult> ValidateAsync(
            UserManager<User> manager, User user, string? password) =>
            Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "TestRejected",
                Description = "Пароль отклонён тестовым валидатором."
            }));
    }

    private sealed class FailingDbConnection : DbConnection
    {
        public bool DisposedForTesting { get; private set; }

        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "diagnostics";
        public override string DataSource => "diagnostics";
        public override string ServerVersion => "1";
        public override ConnectionState State => ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() => throw new InvalidOperationException("open failed");
        public override Task OpenAsync(CancellationToken cancellationToken) =>
            Task.FromException(new InvalidOperationException("open failed"));
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
            throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            DisposedForTesting = true;
            base.Dispose(disposing);
        }
    }
}
