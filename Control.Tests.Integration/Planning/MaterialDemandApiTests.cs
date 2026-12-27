using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Planning;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Planning;

/// <summary>
/// Потребность в сырье (BL-54). У каждого теста свои ТПА и материал. Задание: 400 шт, 4 гнезда, деталь 98 г,
/// литник 8 г, цикл 60 с, наладка 30 мин → 100 смыканий по 400 г, 40 кг пластика.
/// </summary>
[Collection("Integration")]
public class MaterialDemandApiTests : IClassFixture<IntegrationTestFactory>
{
    private const string Url = "/api/planning/material-demand";
    private readonly IntegrationTestFactory _factory;

    public MaterialDemandApiTests(IntegrationTestFactory factory) => _factory = factory;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<HttpClient> ClientAsync(string login = "test_manager", string password = "Manager123!")
    {
        var client = _factory.CreateClient();
        AuthHelper.SetBearerToken(client, (await AuthHelper.GetTokenAsync(client, login, password))!);
        return client;
    }

    private static string Period(DateOnly from, DateOnly to) => $"?dateFrom={from:yyyy-MM-dd}&dateTo={to:yyyy-MM-dd}";

    private async Task<MaterialDemandDto> GetAsync(DateOnly from, DateOnly to)
    {
        var response = await (await ClientAsync()).GetAsync(Url + Period(from, to));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MaterialDemandDto>())!;
    }

    private async Task<(Guid TaskId, Guid ImmId, Guid MaterialId)> SeedAsync(Action<ShiftTask> setup)
    {
        var immId = await _factory.CreateFreshImmAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var suffix = Guid.NewGuid().ToString("N");
        var mold = new Mold
        {
            Name = "BL54", FormId = $"BL54-{suffix}", Cavities = 4, IsActive = true,
            ProductTypeId = _factory.TestProductTypeId
        };
        var material = new Material
        {
            Type = MaterialType.Plastic, Article = $"BL54-{suffix}", Name = $"BL54 {suffix}", IsActive = true
        };
        var task = new ShiftTask
        {
            ImmId = immId, MoldId = mold.Id, ProductId = _factory.TestProductId, PlanQuantity = 400, Cavities = 4,
            PartWeightGrams = 98, RunnerWeightGrams = 8, PackagingUnit = 20, PlannedFullCycleSeconds = 60,
            PlannedSetupMinutes = 30, Status = TaskStatus.Planned, PlannedDate = Today.AddDays(5)
        };
        setup(task);
        db.AddRange(mold, material, task);
        db.ShiftTaskRecipeIngredients.Add(new ShiftTaskRecipeIngredient
        {
            ShiftTaskId = task.Id, MaterialId = material.Id, OriginalMaterialId = material.Id, Percent = 100, SortOrder = 1
        });
        await db.SaveChangesAsync();
        return (task.Id, immId, material.Id);
    }

    private static MaterialDemandRowDto? Row(IEnumerable<MaterialDemandGroupDto> groups, Guid materialId) =>
        groups.SelectMany(g => g.Materials).SingleOrDefault(m => m.MaterialId == materialId);

    [Fact]
    public async Task Planned_task_demand_falls_on_its_date_overall_and_by_imm()
    {
        var (_, immId, materialId) = await SeedAsync(_ => { });

        var demand = await GetAsync(Today.AddDays(4), Today.AddDays(6));

        var row = Row(demand.Groups, materialId)!;
        row.TotalGrams.Should().Be(40000);
        demand.Columns.Where((_, i) => row.Grams[i] > 0).Should().OnlyContain(c => c.ShiftDate == Today.AddDays(5));
        Row(demand.Imms.Single(i => i.ImmId == immId).Groups, materialId)!.Grams.Should().Equal(row.Grams);
        Row((await GetAsync(Today.AddDays(7), Today.AddDays(8))).Groups, materialId).Should().BeNull();
    }

    [Fact]
    public async Task InProgress_task_needs_only_remainder()
    {
        var (_, _, materialId) = await SeedAsync(t =>
        {
            t.Status = TaskStatus.InProgress;
            t.PlannedDate = Today.AddDays(-1);
            t.SetupStartedAt = DateTime.UtcNow.AddHours(-3);
            t.StartedAt = DateTime.UtcNow.AddHours(-2);
            t.ActualQuantity = 300;
        });

        var demand = await GetAsync(Today.AddDays(-1), Today.AddDays(2));

        Row(demand.Groups, materialId)!.TotalGrams.Should().Be(10000);
        demand.Columns[0].IsCurrent.Should().BeTrue("прошедшие смены не показываются");
        demand.Columns.Skip(1).Should().OnlyContain(c => !c.IsCurrent);
    }

    [Theory]
    [InlineData(TaskStatus.Planned, true)]
    [InlineData(TaskStatus.Issued, false)]
    public async Task Overdue_task_is_not_lost(TaskStatus status, bool warned)
    {
        var (taskId, _, materialId) = await SeedAsync(t =>
        {
            t.Status = status;
            t.PlannedDate = Today.AddDays(-10);
            t.PersonnelId = status == TaskStatus.Issued ? _factory.TestAdjusterId : null;
        });

        var demand = await GetAsync(Today.AddDays(-1), Today.AddDays(3));

        Row(demand.Groups, materialId)!.TotalGrams.Should().Be(40000);
        demand.Warnings.Any(w => w.TaskId == taskId && w.Kind == MaterialDemandWarningKinds.OverdueNotIssued)
            .Should().Be(warned);
    }

    [Fact]
    public async Task Completed_task_needs_nothing()
    {
        var (_, _, materialId) = await SeedAsync(t =>
        {
            t.Status = TaskStatus.Completed;
            t.SetupStartedAt = DateTime.UtcNow.AddHours(-3);
            t.StartedAt = DateTime.UtcNow.AddHours(-2);
            t.CompletedAt = DateTime.UtcNow.AddHours(-1);
        });

        Row((await GetAsync(Today.AddDays(-1), Today.AddDays(8))).Groups, materialId).Should().BeNull();
    }

    [Fact]
    public async Task Without_dates_seven_days_from_current_shift()
    {
        var demand = (await (await ClientAsync()).GetFromJsonAsync<MaterialDemandDto>(Url))!;

        demand.DateTo.Should().Be(demand.DateFrom.AddDays(6));
        demand.Columns[0].IsCurrent.Should().BeTrue();
        demand.Columns[0].ShiftDate.Should().Be(demand.DateFrom);
        demand.Columns[^1].ShiftDate.Should().Be(demand.DateTo);
    }

    [Fact]
    public async Task Invalid_period_is_400()
    {
        var client = await ClientAsync();

        (await client.GetAsync(Url + Period(Today, Today.AddDays(-1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync(Url + Period(Today, Today.AddDays(62)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync(Url + Period(Today, Today.AddDays(61)))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("", "application/json")]
    [InlineData("/excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("/pdf", "application/pdf")]
    public async Task Observer_reads_adjuster_is_forbidden(string path, string mediaType)
    {
        await SeedAsync(_ => { });
        var url = Url + path + Period(Today, Today.AddDays(6));

        var allowed = await (await ClientAsync("test_observer", "Observer123!")).GetAsync(url);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        allowed.Content.Headers.ContentType!.MediaType.Should().Be(mediaType);
        (await allowed.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();

        (await (await ClientAsync("test_adjuster", "Adjuster123!")).GetAsync(url))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
