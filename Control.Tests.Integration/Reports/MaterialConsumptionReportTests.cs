using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Reports;

/// <summary>
/// Отчёт о расходе материалов (BL-57). У каждого теста своя дата смен <c>D</c> и свои материалы;
/// смены: дневная <c>D 05:00–17:00Z</c>, ночная <c>D 17:00Z – D+1 05:00Z</c>.
/// Задание: 4 гнезда, деталь 98 г, литник 8 г, цикл 60 с, пластик 100 % и краситель 2 %,
/// поэтому смыкание — 400 г пластика.
/// </summary>
[Collection("Integration")]
public class MaterialConsumptionReportTests : IClassFixture<IntegrationTestFactory>
{
    private static int _dateIndex;
    private readonly IntegrationTestFactory _factory;

    public MaterialConsumptionReportTests(IntegrationTestFactory factory) => _factory = factory;

    private sealed record Days(DateOnly Date, ShiftPlanItem Day, ShiftPlanItem Night);

    private sealed record SeededTask(ShiftTask Task, Guid PlasticId);

    [Fact]
    public async System.Threading.Tasks.Task NightShift_BelongsToItsDate()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 22), At(days, 23, 10));
        await SeedCycleAsync(seeded.Task, At(days, 23));
        var client = await ManagerAsync();

        var row = Row(await ReportAsync(client, days.Date), seeded.PlasticId)!.Value;
        Number(row, "factGrams").Should().Be(400);
        Number(row, "preliminaryGrams").Should().Be(400);
        Row(await ReportAsync(client, days.Date.AddDays(1)), seeded.PlasticId).Should().BeNull();
    }

    [Fact]
    public async System.Threading.Tasks.Task ClosedAndOpenShifts_Together()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 16), At(days, 18));
        await SeedCycleAsync(seeded.Task, At(days, 16, 10));
        await SeedCycleAsync(seeded.Task, At(days, 16, 20));
        await SeedCycleAsync(seeded.Task, At(days, 17, 30));
        await SeedClosureAsync(days.Day, days.Day.EndAtUtc, (seeded.Task, 8));

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        var row = Row(report, seeded.PlasticId)!.Value;
        Number(row, "factGrams").Should().Be(1216);
        Number(row, "preliminaryGrams").Should().Be(400);
        // Весь выпуск 16–18 ч: 480 шт и 120 смыканий.
        Number(row, "planGrams").Should().Be(480 * 98 + 120 * 8);
        report.GetProperty("unclosedShiftCount").GetInt32().Should().Be(1);

        var deviation = Deviation(report, seeded.PlasticId);
        Number(deviation, "overrunGrams").Should().Be(16);
        var task = DeviationTask(deviation);
        task.GetProperty("factQuantity").GetInt64().Should().Be(8);
        // Только окно закрытой дневной смены: 16–17 ч.
        task.GetProperty("planQuantity").GetInt64().Should().Be(240);
        report.GetProperty("warnings").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async System.Threading.Tasks.Task EarlyClose_NoLossNoDoubleCount()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 9), At(days, 12));
        await SeedCycleAsync(seeded.Task, At(days, 9, 59));
        await SeedCycleAsync(seeded.Task, At(days, 10));
        await SeedCycleAsync(seeded.Task, At(days, 11));
        await SeedClosureAsync(days.Day, At(days, 10), (seeded.Task, 4));

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        var row = Row(report, seeded.PlasticId)!.Value;
        Number(row, "factGrams").Should().Be(408 + 800);
        Number(row, "preliminaryGrams").Should().Be(800);
        // План закрытой части обрезан по ClosedAt: выпуск 09:00–10:00.
        DeviationTask(Deviation(report, seeded.PlasticId)).GetProperty("planQuantity").GetInt64()
            .Should().Be(240);
        report.GetProperty("warnings").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async System.Threading.Tasks.Task ClosedShiftReachingNextDate_NotCountedTwice()
    {
        // График поменяли: закрытая ночная смена D заходит на дневную смену D+1.
        var days = await SeedDaysAsync(nightHours: 14);
        var seeded = await SeedTaskAsync(days, At(days, 18), At(days, 28, 50));
        await SeedCycleAsync(seeded.Task, At(days, 30));
        await SeedClosureAsync(days.Night, days.Night.EndAtUtc, (seeded.Task, 4));
        var client = await ManagerAsync();

        var row = Row(await ReportAsync(client, days.Date), seeded.PlasticId)!.Value;
        Number(row, "factGrams").Should().Be(408);
        Number(row, "preliminaryGrams").Should().Be(0);
        Row(await ReportAsync(client, days.Date.AddDays(1)), seeded.PlasticId).Should().BeNull();
    }

    [Fact]
    public async System.Threading.Tasks.Task TaskWithoutEntryInClosedReport_IsPreliminary()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        await SeedCycleAsync(seeded.Task, At(days, 6, 30));
        await SeedClosureAsync(days.Day, days.Day.EndAtUtc);

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        Number(Row(report, seeded.PlasticId)!.Value, "preliminaryGrams").Should().Be(400);
    }

    [Fact]
    public async System.Threading.Tasks.Task CycleReboundAfterClose_Warns()
    {
        var days = await SeedDaysAsync();
        var a = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        var b = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        await SeedCycleAsync(a.Task, At(days, 6, 10));
        // Второй цикл, посчитанный в рапорте A, после закрытия перепривязан на B.
        await SeedCycleAsync(b.Task, At(days, 6, 20));
        await SeedClosureAsync(days.Day, days.Day.EndAtUtc, (a.Task, 8));

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        var warning = report.GetProperty("warnings").EnumerateArray().Single();
        warning.GetProperty("kind").GetString().Should().Be("closedOutputMismatch");
        warning.GetProperty("taskId").GetGuid().Should().Be(a.Task.Id);
        warning.GetProperty("reportQuantity").GetInt32().Should().Be(8);
        warning.GetProperty("cyclesQuantity").GetInt32().Should().Be(4);
        warning.GetProperty("shiftDate").GetString().Should().Be(Iso(days.Date));
        warning.GetProperty("shiftNumber").GetInt32().Should().Be(1);
        Number(Row(report, a.PlasticId)!.Value, "factGrams").Should().Be(816);
        Number(Row(report, b.PlasticId)!.Value, "preliminaryGrams").Should().Be(400);
    }

    [Fact]
    public async System.Threading.Tasks.Task Correction_ChangesNextReport()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        var client = await ManagerAsync();
        var closed = await CloseViaApiAsync(client, days.Day, seeded.Task);

        (await client.PatchAsJsonAsync(
            $"/api/shift-closures/{closed.GetProperty("id").GetGuid()}/corrections", new
            {
                reason = "Выпуск по акту",
                entries = new[] { Manual(seeded.Task.Id, good: 10, defect: 2) }
            })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var report = await ReportAsync(client, days.Date);

        Number(Row(report, seeded.PlasticId)!.Value, "factGrams").Should().Be(1224);
        var task = DeviationTask(Deviation(report, seeded.PlasticId));
        task.GetProperty("hasManualOutput").GetBoolean().Should().BeTrue();
        task.GetProperty("factQuantity").GetInt64().Should().Be(12);
        task.GetProperty("automaticQuantity").GetInt64().Should().Be(8);
    }

    [Fact]
    public async System.Threading.Tasks.Task ClosedViaApi_OutputEqualsReport()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        var client = await ManagerAsync();
        var closed = await CloseViaApiAsync(client, days.Day, seeded.Task);

        var report = await ReportAsync(client, days.Date);

        var entry = closed.GetProperty("entries").EnumerateArray()
            .Single(e => e.GetProperty("taskId").GetGuid() == seeded.Task.Id);
        DeviationTask(Deviation(report, seeded.PlasticId)).GetProperty("factQuantity").GetInt64()
            .Should().Be(entry.GetProperty("automaticOutputQuantity").GetInt32());
        report.GetProperty("warnings").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async System.Threading.Tasks.Task ReplacedMaterial_TakesWholeConsumption()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 6, 10), planQuantity: 8);
        await SeedCycleAsync(seeded.Task, At(days, 6, 5));
        var replacement = NewMaterial(MaterialType.Plastic);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            db.Materials.Add(replacement);
            var ingredient = await db.ShiftTaskRecipeIngredients
                .SingleAsync(i => i.ShiftTaskId == seeded.Task.Id && i.MaterialId == seeded.PlasticId);
            ingredient.MaterialId = replacement.Id;
            await db.SaveChangesAsync();
        }

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        Row(report, seeded.PlasticId).Should().BeNull();
        var row = Row(report, replacement.Id)!.Value;
        Number(row, "planGrams").Should().Be(800);
        Number(row, "factGrams").Should().Be(400);
    }

    [Fact]
    public async System.Threading.Tasks.Task ZeroCavitiesCycle_UsesMold()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        await SeedCycleAsync(seeded.Task, At(days, 6, 30), cavities: 0);

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        Number(Row(report, seeded.PlasticId)!.Value, "preliminaryGrams").Should().Be(400);
    }

    [Fact]
    public async System.Threading.Tasks.Task IgnoresOpenFailedAndTasklessCycles()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        await SeedCycleAsync(seeded.Task, At(days, 6, 10));
        await SeedCycleAsync(seeded.Task, At(days, 6, 20), open: true);
        await SeedCycleAsync(seeded.Task, At(days, 6, 30), successful: false);
        await SeedCycleAsync(seeded.Task, At(days, 6, 40), taskless: true);

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        Number(Row(report, seeded.PlasticId)!.Value, "preliminaryGrams").Should().Be(400);
    }

    [Fact]
    public async System.Threading.Tasks.Task SetupInClosedShift_AllPartsAndRunnersCounted()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        // Пять наладочных циклов по 4 гнезда, годных 11.
        var good = new[] { 4, 4, 3, 0, 0 };
        for (var i = 0; i < good.Length; i++)
            await SeedCycleAsync(seeded.Task, At(days, 6, 10 + i), setupGood: good[i]);
        await SeedClosureAsync(days.Day, days.Day.EndAtUtc, (seeded.Task, 11));

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        var row = Row(report, seeded.PlasticId)!.Value;
        Number(row, "factGrams").Should().Be(20 * 100 + 5 * 8);
        Number(row, "preliminaryGrams").Should().Be(0);
        // Норма — те же 20 деталей и 5 литников по весу задания.
        Number(Deviation(report, seeded.PlasticId), "overrunGrams")
            .Should().Be(20 * 100 + 5 * 8 - (20 * 98 + 5 * 8));
        DeviationTask(Deviation(report, seeded.PlasticId)).GetProperty("factQuantity").GetInt64().Should().Be(11);
        report.GetProperty("warnings").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async System.Threading.Tasks.Task SetupWithoutGoodParts_TaskStaysInReport()
    {
        var days = await SeedDaysAsync();
        // Не начинало выпуск: плана нет, в отчёт задание приводит только масса наладки.
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7), status: TaskStatus.Issued);
        await SeedCycleAsync(seeded.Task, At(days, 6, 10), setupGood: 0);
        await SeedCycleAsync(seeded.Task, At(days, 6, 20), setupGood: 0);
        await SeedClosureAsync(days.Day, days.Day.EndAtUtc, (seeded.Task, 0));

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        Number(Row(report, seeded.PlasticId)!.Value, "factGrams").Should().Be(8 * 100 + 2 * 8);
        report.GetProperty("deviations").EnumerateArray().Where(m => HasId(m, seeded.PlasticId))
            .Should().BeEmpty();
        report.GetProperty("warnings").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async System.Threading.Tasks.Task SetupInOpenShift_PreliminaryCountsAllParts()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        await SeedCycleAsync(seeded.Task, At(days, 6, 10), setupGood: 3);
        await SeedCycleAsync(seeded.Task, At(days, 6, 20), setupGood: 0);

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        Number(Row(report, seeded.PlasticId)!.Value, "preliminaryGrams").Should().Be(8 * 98 + 2 * 8);
    }

    [Fact]
    public async System.Threading.Tasks.Task NotStartedTask_HasNoPlan()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7), status: TaskStatus.Issued);

        var report = await ReportAsync(await ManagerAsync(), days.Date);

        Row(report, seeded.PlasticId).Should().BeNull();
    }

    [Fact]
    public async System.Threading.Tasks.Task NoRecipe_MassGoesToUnspecified()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7), withRecipe: false);
        await SeedCycleAsync(seeded.Task, At(days, 6, 30));

        var report = await ReportAsync(await ManagerAsync(), days.Date);
        var productFullArticle = await ProductFullArticleAsync();

        report.GetProperty("warnings").EnumerateArray().Should().ContainSingle(w =>
            w.GetProperty("kind").GetString() == "noRecipe"
            && w.GetProperty("taskId").GetGuid() == seeded.Task.Id
            && w.GetProperty("productFullArticle").GetString() == productFullArticle);
        var group = report.GetProperty("groups").EnumerateArray()
            .Single(g => g.GetProperty("type").GetString() == "unspecified");
        Number(group.GetProperty("total"), "factGrams").Should().BeGreaterThanOrEqualTo(400);
    }

    [Fact]
    public async System.Threading.Tasks.Task DateFromAfterDateTo_400()
    {
        var response = await (await ManagerAsync())
            .GetAsync("/api/reports/materials?dateFrom=2025-01-02&dateTo=2025-01-01");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()
            .Should().Be("Дата начала периода позже даты окончания");
    }

    [Theory]
    [InlineData("?dateFrom=2025-01-01")]
    [InlineData("?dateTo=2025-01-01")]
    public async System.Threading.Tasks.Task MissingDate_400(string query)
    {
        var response = await (await ManagerAsync()).GetAsync("/api/reports/materials" + query);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async System.Threading.Tasks.Task FuturePeriod_200_Empty()
    {
        var report = await ReportAsync(await ManagerAsync(), new DateOnly(2099, 1, 1));

        report.GetProperty("groups").EnumerateArray().Should().BeEmpty();
        report.GetProperty("deviations").EnumerateArray().Should().BeEmpty();
        report.GetProperty("warnings").EnumerateArray().Should().BeEmpty();
        report.GetProperty("unclosedShiftCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async System.Threading.Tasks.Task Adjuster_403()
    {
        var client = await ClientAsync("test_adjuster", "Adjuster123!");

        var response = await client.GetAsync("/api/reports/materials?dateFrom=2025-01-01&dateTo=2025-01-01");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async System.Threading.Tasks.Task ExportExcel_ReturnsTwoSheets()
    {
        var days = await SeedDaysAsync();
        var seeded = await SeedTaskAsync(days, At(days, 6), At(days, 7));
        await SeedCycleAsync(seeded.Task, At(days, 6, 30));
        var client = await ClientAsync("test_observer", "Observer123!");

        var response = await ExportAsync(client, days.Date, days.Date);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var book = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        book.Worksheets.Select(w => w.Name).Should().Equal("Расход", "Отклонение от нормы");
    }

    [Fact]
    public async System.Threading.Tasks.Task ExportExcel_DateFromAfterDateTo_400()
    {
        var response = await ExportAsync(await ManagerAsync(), new DateOnly(2025, 1, 2), new DateOnly(2025, 1, 1));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async System.Threading.Tasks.Task ExportExcel_Adjuster_403()
    {
        var client = await ClientAsync("test_adjuster", "Adjuster123!");

        var response = await ExportAsync(client, new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 1));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── Запросы и разбор ответа ──

    private Task<HttpClient> ManagerAsync() => ClientAsync("test_manager", "Manager123!");

    private async Task<HttpClient> ClientAsync(string login, string password)
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, login, password);
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static Task<HttpResponseMessage> ExportAsync(HttpClient client, DateOnly from, DateOnly to) =>
        client.PostAsJsonAsync("/api/reports/export/excel",
            new { reportType = "materials", dateFrom = Iso(from), dateTo = Iso(to) });

    private static async Task<JsonElement> ReportAsync(HttpClient client, DateOnly date)
    {
        var response = await client.GetAsync($"/api/reports/materials?dateFrom={Iso(date)}&dateTo={Iso(date)}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement? Row(JsonElement report, Guid materialId) =>
        report.GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("materials").EnumerateArray())
            .Where(m => HasId(m, materialId))
            .Select(m => (JsonElement?)m)
            .SingleOrDefault();

    private static JsonElement Deviation(JsonElement report, Guid materialId) =>
        report.GetProperty("deviations").EnumerateArray().Single(m => HasId(m, materialId));

    private static JsonElement DeviationTask(JsonElement deviation) =>
        deviation.GetProperty("products").EnumerateArray().Single()
            .GetProperty("tasks").EnumerateArray().Single();

    private static bool HasId(JsonElement row, Guid materialId) =>
        row.GetProperty("materialId").ValueKind == JsonValueKind.String
        && row.GetProperty("materialId").GetGuid() == materialId;

    private static decimal Number(JsonElement element, string property) =>
        element.GetProperty(property).GetDecimal();

    // ── Сид ──

    /// <summary>Момент через <paramref name="hours"/> часов от начала даты D по UTC (больше 23 — уже D+1).</summary>
    private static DateTime At(Days days, int hours, int minutes = 0) =>
        days.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(hours).AddMinutes(minutes);

    private async Task<string> ProductFullArticleAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        return await db.Products.Where(p => p.Id == _factory.TestProductId).Select(p => p.FullArticle).SingleAsync();
    }

    private async Task<Days> SeedDaysAsync(int nightHours = 12)
    {
        var date = new DateOnly(2025, 1, 1).AddDays(10 * Interlocked.Increment(ref _dateIndex));
        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        static ShiftPlanItem Item(int position, DateTime from, int hours) =>
            new() { Position = position, StartAtUtc = from, EndAtUtc = from.AddHours(hours) };

        var first = new ShiftPlanDay
        {
            ShiftDate = date,
            Items = { Item(1, start.AddHours(5), 12), Item(2, start.AddHours(17), nightHours) }
        };
        var next = new ShiftPlanDay
        {
            ShiftDate = date.AddDays(1),
            Items = { Item(1, start.AddHours(29), 12), Item(2, start.AddHours(41), 12) }
        };

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.ShiftPlanDays.AddRange(first, next);
        await db.SaveChangesAsync();
        return new Days(date, first.Items[0], first.Items[1]);
    }

    private static Material NewMaterial(MaterialType type)
    {
        var suffix = Guid.NewGuid().ToString("N");
        return new Material
        {
            Type = type,
            Article = $"BL57-{suffix}",
            Name = $"BL57 {type} {suffix}",
            ColorName = type == MaterialType.Colorant ? "Red" : null,
            IsActive = true
        };
    }

    private async Task<SeededTask> SeedTaskAsync(Days days, DateTime startedAt, DateTime completedAt,
        int planQuantity = 1000, TaskStatus status = TaskStatus.Completed, bool withRecipe = true)
    {
        var immId = await _factory.CreateFreshImmAsync();
        var started = status == TaskStatus.Completed;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var mold = new Mold
        {
            Name = $"BL57-{Guid.NewGuid():N}", FormId = $"BL57-{Guid.NewGuid():N}", Cavities = 4,
            IsActive = true, ProductTypeId = _factory.TestProductTypeId
        };
        var task = new ShiftTask
        {
            ImmId = immId,
            MoldId = mold.Id,
            ProductId = _factory.TestProductId,
            PlanQuantity = planQuantity,
            Cavities = 4,
            PartWeightGrams = 98,
            RunnerWeightGrams = 8,
            PackagingUnit = 20,
            Status = status,
            PlannedDate = days.Date,
            PlannedSetupMinutes = 15,
            PlannedFullCycleSeconds = 60,
            SetupStartedAt = started ? startedAt : null,
            StartedAt = started ? startedAt : null,
            CompletedAt = started ? completedAt : null
        };
        var plastic = NewMaterial(MaterialType.Plastic);
        var colorant = NewMaterial(MaterialType.Colorant);
        db.Molds.Add(mold);
        db.ShiftTasks.Add(task);
        if (withRecipe)
        {
            db.Materials.AddRange(plastic, colorant);
            db.ShiftTaskRecipeIngredients.AddRange(
                new ShiftTaskRecipeIngredient
                {
                    ShiftTaskId = task.Id, MaterialId = plastic.Id, OriginalMaterialId = plastic.Id,
                    Percent = 100, SortOrder = 1
                },
                new ShiftTaskRecipeIngredient
                {
                    ShiftTaskId = task.Id, MaterialId = colorant.Id, OriginalMaterialId = colorant.Id,
                    Percent = 2, SortOrder = 2
                });
        }
        await db.SaveChangesAsync();
        return new SeededTask(task, plastic.Id);
    }

    private async System.Threading.Tasks.Task SeedCycleAsync(ShiftTask task, DateTime endTime, int cavities = 4,
        bool open = false, bool successful = true, bool taskless = false, int? setupGood = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.ImmCycles.Add(new ImmCycle
        {
            ImmId = task.ImmId,
            TaskId = taskless ? null : task.Id,
            MoldId = task.MoldId,
            StartTime = endTime.AddSeconds(-60),
            EndTime = open ? null : endTime,
            DurationSeconds = 60,
            Cavities = cavities,
            IsSuccessful = successful,
            SetupGoodQuantity = setupGood
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Закрытый рапорт напрямую в БД: автоматический выпуск строк и фактический вес 100 г.</summary>
    private async System.Threading.Tasks.Task SeedClosureAsync(ShiftPlanItem item, DateTime closedAt,
        params (ShiftTask Task, int Automatic)[] entries)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var userId = await db.Users.Where(u => u.UserName == "test_manager").Select(u => u.Id).SingleAsync();
        db.ShiftClosures.Add(new ShiftClosure
        {
            ShiftPlanItemId = item.Id,
            State = ShiftClosureState.Closed,
            CreatedById = userId,
            ClosedById = userId,
            ClosedAt = closedAt,
            Entries = entries.Select(e => new ShiftClosureEntry
            {
                ShiftTaskId = e.Task.Id,
                ImmId = e.Task.ImmId,
                Cavities = e.Task.Cavities,
                NormPartWeightGrams = e.Task.PartWeightGrams,
                ActualPartWeightGrams = 100,
                AutomaticOutputQuantity = e.Automatic
            }).ToList()
        });
        await db.SaveChangesAsync();
    }

    private static object Manual(Guid taskId, int? good = null, int? defect = null) => new
    {
        shiftTaskId = taskId,
        actualPartWeightGrams = 100m,
        actualPackagingUnit = 20,
        manualGoodQuantity = good,
        manualDefectQuantity = defect
    };

    /// <summary>Два цикла по 4 гнезда в смене и закрытие рапорта через API; возвращает рапорт.</summary>
    private async Task<JsonElement> CloseViaApiAsync(HttpClient client, ShiftPlanItem item, ShiftTask task)
    {
        await SeedCycleAsync(task, item.StartAtUtc.AddMinutes(70));
        await SeedCycleAsync(task, item.StartAtUtc.AddMinutes(80));

        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var name = $"bl57_{Guid.NewGuid():N}";
            var user = new User
            {
                UserName = name, Email = $"{name}@test.local", FullName = name,
                Role = UserRole.Operator, IsActive = true
            };
            (await users.CreateAsync(user, "Passw0rd!")).Succeeded.Should().BeTrue();

            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            db.ShiftImmOperatorAssignments.Add(new ShiftImmOperatorAssignment
            {
                ShiftPlanItemId = item.Id, ImmId = task.ImmId, OperatorId = user.Id, Slot = 1,
                AssignedAt = item.StartAtUtc, CreatedById = user.Id
            });
            await db.SaveChangesAsync();
        }

        var draft = await client.PutAsJsonAsync($"/api/shift-closures/items/{item.Id}/draft",
            new { entries = new[] { Manual(task.Id) } });
        draft.IsSuccessStatusCode.Should().BeTrue(await draft.Content.ReadAsStringAsync());
        var close = await client.PostAsJsonAsync($"/api/shift-closures/items/{item.Id}/close",
            new { confirmEarlyClose = false });
        close.StatusCode.Should().Be(HttpStatusCode.OK, await close.Content.ReadAsStringAsync());
        return await close.Content.ReadFromJsonAsync<JsonElement>();
    }
}
