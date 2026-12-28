using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Planning;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Planning;

/// <summary>PZP-07a: доска план-графика цеха — отбор заданий по окну, строки ТПА, роли.</summary>
[Collection("Integration")]
public class PlanningBoardTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public PlanningBoardTests(IntegrationTestFactory factory) => _factory = factory;

    // Enum-статусы приходят строками (JsonStringEnumConverter в Program.cs)
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private async Task<HttpClient> ClientAsync(string login = "test_manager", string password = "Manager123!")
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, login, password);
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private static string BoardUrl(DateTime from, DateTime to) =>
        $"/api/planning/board?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";

    private async Task<PlanningBoardDto> GetBoardAsync(DateTime from, DateTime to)
    {
        var client = await ClientAsync();
        var response = await client.GetAsync(BoardUrl(from, to));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PlanningBoardDto>(JsonOptions))!;
    }

    private async Task<Guid> SeedMoldAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var mold = new Mold
        {
            Name = "M-07a", FormId = $"FORM-{Guid.NewGuid():N}", Cavities = 2, IsActive = true,
            ProductTypeId = _factory.TestProductTypeId
        };
        db.Molds.Add(mold);
        await db.SaveChangesAsync();
        return mold.Id;
    }

    // План 100 шт, 2 гнезда, эталон 60 с → выпуск 50 × 60 = 3000 с; наладка 30 мин; буфер 0
    private async Task<Guid> SeedTaskAsync(Guid immId, Guid moldId, Action<ShiftTask> setup)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var task = new ShiftTask
        {
            ImmId = immId, MoldId = moldId, ProductId = _factory.TestProductId, PlanQuantity = 100, Cavities = 2, PlannedFullCycleSeconds = 60,
            PlannedSetupMinutes = 30, Status = TaskStatus.Planned,
            PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow), PlannedSetupStartTime = new TimeOnly(10, 0)
        };
        setup(task);
        db.ShiftTasks.Add(task);
        await db.SaveChangesAsync();
        return task.Id;
    }

    private async Task ArchiveImmAsync(Guid immId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = await db.Imms.SingleAsync(i => i.Id == immId);
        imm.IsActive = false;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Planned_task_in_window_is_on_board_with_plan_segments()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await SeedMoldAsync();
        var taskId = await SeedTaskAsync(immId, moldId,
            t => t.PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1));

        var board = await GetBoardAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(6));

        var row = board.Rows.Single(r => r.Imm.Id == immId);
        row.Imm.IsActive.Should().BeTrue();
        var item = row.Tasks.Single(t => t.Task.Id == taskId);
        (item.Plan.SetupEnd - item.Plan.SetupStart).Should().Be(TimeSpan.FromMinutes(30));
        (item.Plan.ReleaseEnd!.Value - item.Plan.SetupEnd).Should().Be(TimeSpan.FromSeconds(3000));
        item.Plan.BufferEnd.Should().Be(item.Task.PlannedEndAt);
        item.ProductArticle.Should().NotBeNullOrEmpty();
        item.OverdueNotStartedSeconds.Should().BeNull();
    }

    [Fact]
    public async Task Overdue_issued_planned_before_window_is_on_board_when_its_forecast_is_in_window()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        void Overdue(ShiftTask t, int daysAgo)
        {
            t.PlannedDate = today.AddDays(-daysAgo);
            t.Status = TaskStatus.Issued;
            t.PersonnelId = _factory.TestAdjusterId;
        }
        var old = await SeedTaskAsync(immId, await SeedMoldAsync(), t => Overdue(t, 20));
        var recent = await SeedTaskAsync(immId, await SeedMoldAsync(), t => Overdue(t, 2));

        var board = await GetBoardAsync(DateTime.UtcNow.AddDays(-4), DateTime.UtcNow.AddDays(3));

        var row = board.Rows.Single(r => r.Imm.Id == immId);
        // План — 20 суток назад, но первое место в очереди сейчас: +10 мин задержки, 80 мин наладки с выпуском
        var oldFact = row.Tasks.Single(t => t.Task.Id == old).Fact;
        oldFact.ForecastStart.Should().BeCloseTo(board.Now.AddMinutes(10), TimeSpan.FromSeconds(1));
        oldFact.ForecastEnd.Should().BeCloseTo(board.Now.AddMinutes(90), TimeSpan.FromSeconds(1));
        var recentFact = row.Tasks.Single(t => t.Task.Id == recent).Fact;
        recentFact.ForecastStart.Should().BeCloseTo(board.Now.AddMinutes(90), TimeSpan.FromSeconds(1));
        recentFact.ForecastEnd.Should().BeCloseTo(board.Now.AddMinutes(170), TimeSpan.FromSeconds(1));

        // Ни план, ни прогноз не попадают в окно — заданий на доске нет
        var later = await GetBoardAsync(DateTime.UtcNow.AddDays(3), DateTime.UtcNow.AddDays(5));
        later.Rows.Single(r => r.Imm.Id == immId).Tasks.Should().BeEmpty();
    }

    [Fact]
    public async Task Both_tasks_of_queue_conflict_are_on_board_when_overdue_one_is_planned_before_window()
    {
        DateTime plannedLocal;
        using (var scope = _factory.Services.CreateScope())
        {
            var schedule = await scope.ServiceProvider.GetRequiredService<IFactoryClock>().GetScheduleAsync(default);
            plannedLocal = schedule.ToLocal(DateTime.UtcNow.AddMinutes(30));
        }
        var immId = await _factory.CreateFreshImmAsync();
        var overdue = await SeedTaskAsync(immId, await SeedMoldAsync(), t =>
        {
            t.PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10);
            t.Status = TaskStatus.Issued;
            t.PersonnelId = _factory.TestAdjusterId;
        });
        var planned = await SeedTaskAsync(immId, await SeedMoldAsync(), t =>
        {
            t.PlannedDate = DateOnly.FromDateTime(plannedLocal);
            t.PlannedSetupStartTime = TimeOnly.FromDateTime(plannedLocal);
        });

        var board = await GetBoardAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddDays(1));

        var row = board.Rows.Single(r => r.Imm.Id == immId);
        row.Tasks.Select(t => t.Task.Id).Should().BeEquivalentTo(new[] { overdue, planned });
        row.Tasks.Should().OnlyContain(t => t.Conflicts.Count == 1);
    }

    [Fact]
    public async Task Task_planned_beyond_window_is_not_on_board()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await SeedMoldAsync();
        await SeedTaskAsync(immId, moldId,
            t => t.PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(20));

        var board = await GetBoardAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(6));

        board.Rows.Single(r => r.Imm.Id == immId).Tasks.Should().BeEmpty();
    }

    [Fact]
    public async Task Planned_task_passing_date_prefilter_but_ending_before_window_is_not_on_board()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await SeedMoldAsync();
        var taskId = await SeedTaskAsync(immId, moldId, _ => { });
        var wide = await GetBoardAsync(DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(3));
        var plan = wide.Rows.Single(r => r.Imm.Id == immId).Tasks.Single(t => t.Task.Id == taskId).Plan;
        var from = plan.BufferEnd!.Value.AddHours(1);

        var board = await GetBoardAsync(from, from.AddDays(1));

        board.Rows.Single(r => r.Imm.Id == immId).Tasks.Should().BeEmpty();
    }

    [Fact]
    public async Task InProgress_task_planned_before_window_is_on_board_by_activity_with_forecast()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await SeedMoldAsync();
        var started = DateTime.UtcNow.AddDays(-5);
        var taskId = await SeedTaskAsync(immId, moldId, t =>
        {
            t.PlannedDate = DateOnly.FromDateTime(started);
            t.Status = TaskStatus.InProgress;
            t.SetupStartedAt = started;
            t.StartedAt = started.AddHours(1);
            t.ActualQuantity = 10;
        });

        var board = await GetBoardAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(6));

        var item = board.Rows.Single(r => r.Imm.Id == immId).Tasks.Single(t => t.Task.Id == taskId);
        // Циклов нет → эталон: остаток 90 шт = 45 смыканий × 60 с
        item.Fact.ForecastEnd.Should().NotBeNull();
        item.Fact.ForecastEnd!.Value.Should().BeCloseTo(DateTime.UtcNow.AddSeconds(2700), TimeSpan.FromSeconds(60));
        item.BufferRemainingSeconds.Should().BeNegative(); // плановое окончание 5 суток назад
    }

    [Fact]
    public async Task Archived_imm_is_shown_only_with_tasks_in_window()
    {
        var withTask = await _factory.CreateFreshImmAsync();
        var withoutTask = await _factory.CreateFreshImmAsync();
        var moldId = await SeedMoldAsync();
        await SeedTaskAsync(withTask, moldId, _ => { });
        await ArchiveImmAsync(withTask);
        await ArchiveImmAsync(withoutTask);

        var board = await GetBoardAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(6));

        board.Rows.Single(r => r.Imm.Id == withTask).Imm.IsActive.Should().BeFalse();
        board.Rows.Should().NotContain(r => r.Imm.Id == withoutTask);
    }

    [Fact]
    public async Task Board_task_carries_product_type_company_for_detail_card()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await SeedMoldAsync();
        var taskId = await SeedTaskAsync(immId, moldId, _ => { });
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var type = await db.ProductTypes.SingleAsync(t => t.Id == _factory.TestProductTypeId);
            type.Company = "ООО Заказчик";
            await db.SaveChangesAsync();
        }

        var board = await GetBoardAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));

        var item = board.Rows.Single(r => r.Imm.Id == immId).Tasks.Single(t => t.Task.Id == taskId);
        item.Task.ProductTypeCompany.Should().Be("ООО Заказчик");
    }

    [Fact]
    public async Task Observer_gets_board()
    {
        var client = await ClientAsync("test_observer", "Observer123!");

        var response = await client.GetAsync(BoardUrl(DateTime.UtcNow, DateTime.UtcNow.AddDays(7)));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Adjuster_is_forbidden()
    {
        var client = await ClientAsync("test_adjuster", "Adjuster123!");

        var response = await client.GetAsync(BoardUrl(DateTime.UtcNow, DateTime.UtcNow.AddDays(7)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(0)]   // to == from
    [InlineData(63)]  // длиннее 62 суток
    public async Task Invalid_window_is_bad_request(int days)
    {
        var client = await ClientAsync();
        var from = DateTime.UtcNow;

        var response = await client.GetAsync(BoardUrl(from, from.AddDays(days)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Board_items_carry_conflicts_of_the_task()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        var a = await SeedTaskAsync(immId, await SeedMoldAsync(), t => t.PlannedDate = day);
        var b = await SeedTaskAsync(immId, await SeedMoldAsync(), t =>
        {
            t.PlannedDate = day;
            t.PlannedSetupStartTime = new TimeOnly(10, 30);
        });

        var board = await GetBoardAsync(DateTime.UtcNow, DateTime.UtcNow.AddDays(5));

        var row = board.Rows.Single(r => r.Imm.Id == immId);
        row.Tasks.Single(t => t.Task.Id == a).Conflicts.Should().ContainSingle(c => c.Other.Id == b || c.Task.Id == b);
        row.Tasks.Single(t => t.Task.Id == b).Conflicts.Should().ContainSingle();
    }

    [Fact]
    public async Task Setup_task_has_forecast_on_board()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var taskId = await SeedTaskAsync(immId, await SeedMoldAsync(), t =>
        {
            t.Status = TaskStatus.Setup;
            t.SetupStartedAt = DateTime.UtcNow.AddMinutes(-10);
        });

        var board = await GetBoardAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));

        var item = board.Rows.Single(r => r.Imm.Id == immId).Tasks.Single(t => t.Task.Id == taskId);
        item.Fact.ForecastEnd.Should().BeCloseTo(item.Fact.SetupStart!.Value.AddMinutes(30 + 50), TimeSpan.FromSeconds(1));
    }
}
