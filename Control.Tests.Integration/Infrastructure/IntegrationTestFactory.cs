using System.Data.Common;
using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Constants;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Infrastructure;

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
    internal string? AcquiredDatabaseNameForTesting { get; private set; }

    private string ConnectionString => _database?.ConnectionString
        ?? throw new InvalidOperationException(
            "IntegrationTestFactory: обращение к Services до InitializeAsync — БД ещё не выдана.");

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        IntegrationTestHostConfiguration.Configure(builder, ConnectionString);

    public virtual async Task InitializeAsync()
    {
        try
        {
            _database = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
            AcquiredDatabaseNameForTesting = _database.DatabaseName;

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

    public new virtual async Task DisposeAsync()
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

    // JSON шаблона с датчиком temp (float) — используется pipeline-тестами
    public const string TestTemplateJson =
        """{"device_timeout_seconds": 30, "sensors": [{"name": "Temperature", "field": "temp", "type": "float", "threshold": 0}]}""";

    private async Task SeedTestEntitiesAsync(IServiceProvider sp)
    {
        var db            = sp.GetRequiredService<ControlDbContext>();
        var templateCache = sp.GetRequiredService<ITemplateCache>();

        Template template;
        if (!db.Templates.Any(t => t.Id == TestTemplateId))
        {
            template = new Template
            {
                Id         = TestTemplateId,
                Name       = "Test Template",
                JsonConfig = TestTemplateJson,
                IsActive   = true,
                UpdatedAt  = DateTime.UtcNow
            };
            db.Templates.Add(template);
            await db.SaveChangesAsync();
        }
        else
        {
            template = db.Templates.First(t => t.Id == TestTemplateId);
        }

        // DecodeTelemetryDataHandler ищет шаблон в ITemplateCache (singleton),
        // TemplateCacheStartupService запускается до нашего сида — добавляем вручную.
        templateCache.Upsert(template);

        if (!db.Imms.Any(i => i.Id == TestImmId))
        {
            db.Imms.Add(new Core.Entities.Imm
            {
                Id         = TestImmId,
                Name       = "ТПА-TEST",
                TemplateId = TestTemplateId,
                IsActive   = true
            });
        }

        if (!db.ProductTypes.Any(p => p.Id == TestProductTypeId))
        {
            db.ProductTypes.Add(new ProductType
            {
                Id       = TestProductTypeId,
                Article  = "TYPE-TEST",
                Name     = "Test Product",
                IsActive = true
            });
        }

        if (!db.Products.Any(p => p.Id == TestProductId))
        {
            db.Products.Add(new Product
            {
                Id            = TestProductId,
                ProductTypeId = TestProductTypeId,
                Article       = "0",
                Name          = "По умолчанию",
                FullArticle   = "TYPE-TEST.0",
                IsActive      = true
            });
        }

        if (!db.Molds.Any(m => m.Id == TestMoldId))
        {
            db.Molds.Add(new Mold
            {
                Id            = TestMoldId,
                Name          = "Test Mold",
                FormId        = "TEST-001",
                Cavities      = 1,
                IsActive      = true,
                ProductTypeId = TestProductTypeId
            });
        }

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Создаёт новый ТПА с уникальным Id, привязанный к тестовому шаблону.
    /// Используется в pipeline-тестах для обеспечения изоляции: каждый тест
    /// получает собственный ImmId, чтобы записи в Telemetry и ImmStatusHistory
    /// не пересекались между тестами.
    /// </summary>
    public async Task<Guid> CreateFreshImmAsync()
    {
        var immId = Guid.NewGuid();
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.Imms.Add(new Core.Entities.Imm
        {
            Id         = immId,
            Name       = $"ТПА-{immId:N}",
            TemplateId = TestTemplateId,
            IsActive   = true
        });
        await db.SaveChangesAsync();
        return immId;
    }

    /// <summary>Активный ТПА с шаблоном Template.ConnectorType = usr-modbus (CONN-04).</summary>
    public Task<Guid> CreateUsrModbusImmAsync(Guid? id = null) =>
        CreateConnectorImmAsync(LicensedConnectorTypes.UsrModbus, id);

    /// <summary>
    /// Активный ТПА с шаблоном заданного типа коннектора. С <paramref name="jsonConfig"/> создаётся отдельный шаблон,
    /// без него ТПА одного типа делят общий шаблон.
    /// </summary>
    public async Task<Guid> CreateConnectorImmAsync(string connectorType, Guid? id = null, string? alias = null,
        string? jsonConfig = null)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var sharedName = connectorType + " test";
        var template = jsonConfig is null
            ? await db.Templates.FirstOrDefaultAsync(t => t.Name == sharedName)
            : null;
        if (template is null)
        {
            template = new Template { Id = Guid.NewGuid(),
                Name = jsonConfig is null ? sharedName : $"{connectorType} test {Guid.NewGuid():N}",
                JsonConfig = jsonConfig ?? TestTemplateJson,
                ConnectorType = connectorType, IsActive = true, UpdatedAt = DateTime.UtcNow };
            db.Templates.Add(template);
        }
        var imm = new Core.Entities.Imm { Id = id ?? Guid.NewGuid(), Name = "ТПА " + Guid.NewGuid().ToString("N")[..6],
            TemplateId = template.Id, ConnectorAlias = alias, IsActive = true };
        db.Imms.Add(imm);
        await db.SaveChangesAsync();
        return imm.Id;
    }

    /// <summary>
    /// Создаёт новую ПФ с уникальным Id. Нужна тестам, которые доводят задания до Setup/InProgress:
    /// общая <see cref="TestMoldId"/> иначе «занята» заданием другого теста (PZP-07b, 409 moldBusy).
    /// </summary>
    public async Task<Guid> CreateFreshMoldAsync()
    {
        var moldId = Guid.NewGuid();
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.Molds.Add(new Mold
        {
            Id = moldId, Name = $"Mold-{moldId:N}", FormId = $"FORM-{moldId:N}",
            Cavities = 1, IsActive = true, ProductTypeId = TestProductTypeId
        });
        await db.SaveChangesAsync();
        return moldId;
    }

    /// <summary>Тип изделия + изделие по умолчанию напрямую в БД (минуя API). Возвращает (typeId, productId).</summary>
    public async Task<(Guid TypeId, Guid ProductId)> CreateProductTypeAsync(string? article = null, bool isActive = true)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var a = article ?? $"PT-{Guid.NewGuid():N}".ToUpperInvariant();
        var pt = new ProductType { Article = a, Name = "Тип " + a, IsActive = isActive };
        var p = new Product { ProductTypeId = pt.Id, Article = "0", Name = "По умолчанию", FullArticle = a + ".0" };
        pt.Products.Add(p);
        db.ProductTypes.Add(pt);
        await db.SaveChangesAsync();
        return (pt.Id, p.Id);
    }
}

/// <summary>
/// Считает SQL-команды, обращающиеся к таблице "Telemetry" (точное имя в кавычках;
/// "TelemetryStreams" не совпадает). Тесты одной xUnit-коллекции последовательны,
/// поэтому статический счётчик безопасен при Reset() в начале теста.
/// </summary>
public static class TelemetryTableSqlProbe
{
    public static int CommandsOnTelemetry;

    public static void Reset() => CommandsOnTelemetry = 0;

    public sealed class Interceptor : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private static void Count(DbCommand command)
        {
            if (command.CommandText.Contains("\"Telemetry\""))
                Interlocked.Increment(ref CommandsOnTelemetry);
        }
    }
}
