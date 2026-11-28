using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;
using Wintime.Control.Core.Entities;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Migrations;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Фабрика WebApplicationFactory, поднимающая реальный PostgreSQL через Testcontainers.
/// Разделяется между всеми тестами в классе через IClassFixture.
/// </summary>
public class IntegrationTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .Build();

    // Идентификаторы тестовых данных, доступных во всех тестах
    public Guid TestImmId { get; } = Guid.NewGuid();
    public string TestAdjusterId { get; private set; } = string.Empty;
    public Guid TestMoldId { get; } = Guid.NewGuid();
    public Guid TestProductTypeId { get; } = Guid.NewGuid();
    public Guid TestProductId { get; } = Guid.NewGuid();   // изделие «0» типа TestProductTypeId (PZP-19)
    public Guid TestTemplateId { get; } = Guid.NewGuid();

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        IntegrationTestHostConfiguration.Configure(builder, _postgres.GetConnectionString());

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _postgres.GetConnectionString()
            })
            .Build();
        var migrationResult = await MigrationRunner.RunAsync(configuration, NullLogger.Instance);
        Assert.Equal(0, migrationResult);

        // Доступ к Services запускает хост только после успешного runner:
        // Program.cs выполняет прикладной сид, но не меняет схему.
        using var scope = Services.CreateScope();

        TestAdjusterId = await TestUserSeed.SeedAsync(scope.ServiceProvider);
        await SeedTestEntitiesAsync(scope.ServiceProvider);
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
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
