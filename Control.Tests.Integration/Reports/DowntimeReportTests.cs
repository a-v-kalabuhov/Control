using System.Net;
using System.Net.Http.Json;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Report;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Reports;

[Collection("Integration")]
public class DowntimeReportTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public DowntimeReportTests(IntegrationTestFactory factory) => _factory = factory;

    private static readonly DateTime Day = DateTime.UtcNow.Date.AddDays(-10);

    // ---------- Сид и клиент ----------

    private async Task<T> WithDbAsync<T>(Func<ControlDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ControlDbContext>());
    }

    private Task<TimeZoneInfo> FactoryZoneAsync() => WithDbAsync(async db =>
    {
        var id = await db.Shifts.OrderBy(s => s.StartMinutes).Select(s => s.TimeZoneId).FirstOrDefaultAsync();
        return TimeZoneInfo.FindSystemTimeZoneById(id ?? "Europe/Moscow");
    });

    /// <summary>Момент по времени завода: сутки <paramref name="day"/> плюс смещение, в UTC.</summary>
    private static DateTime At(TimeZoneInfo tz, DateTime day, int hours, int minutes = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(day.Date.AddHours(hours).AddMinutes(minutes), DateTimeKind.Unspecified), tz);

    private Task<Guid> SeedImmAsync(bool isActive = true) => WithDbAsync(async db =>
    {
        var imm = new Core.Entities.Imm
            { Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = isActive };
        db.Imms.Add(imm);
        await db.SaveChangesAsync();
        return imm.Id;
    });

    private Task<Guid> SeedReasonAsync(string name, bool isActive = true) => WithDbAsync(async db =>
    {
        var reason = new DowntimeReason { Name = name, IsActive = isActive };
        db.DowntimeReasons.Add(reason);
        await db.SaveChangesAsync();
        return reason.Id;
    });

    private Task<Guid> SeedDowntimeAsync(Guid immId, DateTime start, DateTime? end, Guid? reasonId = null,
        string? reasonName = null) => WithDbAsync(async db =>
    {
        var downtime = new Event
        {
            ImmId = immId, EventType = EventType.Downtime, StartTime = start, EndTime = end,
            ReasonId = reasonId, ReasonName = reasonName
        };
        db.Events.Add(downtime);
        await db.SaveChangesAsync();
        return downtime.Id;
    });

    private async Task<HttpClient> ClientAsync(string login = "test_manager", string password = "Manager123!")
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, login, password);
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private static string Query(DateTime from, DateTime to, IEnumerable<Guid> immIds, string? archive = null) =>
        $"dateFrom={from:yyyy-MM-dd}&dateTo={to:yyyy-MM-dd}"
        + string.Concat(immIds.Select(id => $"&immIds={id}"))
        + (archive != null ? $"&archive={archive}" : "");

    private static string SummaryUrl(string query) => $"/api/reports/downtimes?{query}";

    private static string DetailsUrl(string query, DateTime asOf, Guid? reasonId) =>
        $"/api/reports/downtimes/details?{query}&asOf={Uri.EscapeDataString(asOf.ToString("O"))}"
        + (reasonId.HasValue ? $"&reasonId={reasonId}" : "&withoutReason=true");

    private static async Task<DowntimeReportDto> SummaryAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<DowntimeReportDto>(SummaryUrl(query)))!;

    private static async Task<DowntimeReportDetailsDto> DetailsAsync(HttpClient client, string query,
        DateTime asOf, Guid? reasonId) =>
        (await client.GetFromJsonAsync<DowntimeReportDetailsDto>(DetailsUrl(query, asOf, reasonId)))!;

    // ---------- Расчёт ----------

    [Fact]
    public async Task Summary_ControlExample()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var noMaterial = await SeedReasonAsync("Нет материала");
        var moldBroken = await SeedReasonAsync("Поломка ПФ");
        await SeedDowntimeAsync(imm, At(tz, Day.AddDays(-1), 22), At(tz, Day, 4));                  // E1
        await SeedDowntimeAsync(imm, At(tz, Day, 3), At(tz, Day, 5), noMaterial);                   // E2
        await SeedDowntimeAsync(imm, At(tz, Day, 3, 30), At(tz, Day, 4, 30), moldBroken);           // E3
        await SeedDowntimeAsync(imm, At(tz, Day, 3, 10), At(tz, Day, 3, 20));                       // E4
        var client = await ClientAsync();

        var report = await SummaryAsync(client, Query(Day, Day, new[] { imm }));

        report.Seconds.Should().Be(18000);
        report.EventCount.Should().Be(3);
        report.Reasons.Select(r => (r.ReasonId, r.Seconds, r.EventCount)).Should().Equal(
            (noMaterial, 3600L, 1), (moldBroken, 3600L, 1), ((Guid?)null, 10800L, 1));
        report.Reasons[2].ReasonName.Should().BeNull();
    }

    [Fact]
    public async Task Summary_UsesFactoryDay_NotUtc()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var midnight = At(tz, Day, 0);
        await SeedDowntimeAsync(imm, midnight.AddMinutes(-30), midnight.AddMinutes(30));
        var client = await ClientAsync();

        var report = await SummaryAsync(client, Query(Day, Day, new[] { imm }));

        report.Seconds.Should().Be(1800);
    }

    [Fact]
    public async Task Details_OfAllReasons_EqualSummary()
    {
        var tz = await FactoryZoneAsync();
        var first = await SeedImmAsync();
        var second = await SeedImmAsync();
        var reasonA = await SeedReasonAsync("A");
        var reasonB = await SeedReasonAsync("B");
        var now = DateTime.UtcNow;
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, tz).Date;
        await SeedDowntimeAsync(first, now.AddHours(-8), now.AddHours(-5));
        await SeedDowntimeAsync(first, now.AddHours(-7), now.AddHours(-6), reasonA);
        await SeedDowntimeAsync(first, now.AddHours(-6.5), now.AddHours(-4), reasonB);
        await SeedDowntimeAsync(first, now.AddHours(-2), null, reasonA);
        await SeedDowntimeAsync(second, now.AddHours(-9), now.AddHours(-7), reasonA);
        await SeedDowntimeAsync(second, now.AddHours(-3), now.AddHours(-1));
        var client = await ClientAsync();
        var query = Query(today.AddDays(-1), today.AddDays(1), new[] { first, second });

        var summary = await SummaryAsync(client, query);

        summary.Reasons.Should().HaveCount(3);
        summary.Seconds.Should().Be(summary.Reasons.Sum(r => r.Seconds));
        summary.EventCount.Should().Be(summary.Reasons.Sum(r => r.EventCount));
        foreach (var reason in summary.Reasons)
        {
            var details = await DetailsAsync(client, query, summary.AsOf, reason.ReasonId);

            details.ReasonId.Should().Be(reason.ReasonId);
            details.Seconds.Should().Be(reason.Seconds);
            details.EventCount.Should().Be(reason.EventCount);
            details.Seconds.Should().Be(details.Imms.Sum(i => i.Seconds));
            details.EventCount.Should().Be(details.Imms.Sum(i => i.EventCount));
            details.Imms.Should().OnlyContain(i =>
                i.Seconds == i.Events.Sum(e => e.Seconds) && i.EventCount == i.Events.Count);
            details.Imms.Select(i => i.Seconds).Should().BeInDescendingOrder();
            details.Imms.Should().OnlyContain(i => i.Events.SequenceEqual(i.Events.OrderBy(e => e.StartTime)));
        }
    }

    [Fact]
    public async Task Details_RespectAsOf()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var now = DateTime.UtcNow;
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, tz).Date;
        await SeedDowntimeAsync(imm, now.AddHours(-2), null);
        var client = await ClientAsync();
        var query = Query(today.AddDays(-1), today.AddDays(1), new[] { imm });
        var summary = await SummaryAsync(client, query);

        var earlier = await DetailsAsync(client, query, summary.AsOf.AddMinutes(-10), null);
        var future = await DetailsAsync(client, query, summary.AsOf.AddDays(1), null);

        earlier.Seconds.Should().Be(summary.Seconds - 600);
        future.Seconds.Should().BeInRange(summary.Seconds, summary.Seconds + 60);
        future.Imms.Single().Events.Single().EndTime.Should().BeNull();
    }

    [Fact]
    public async Task Details_EndedAfterAsOf_ShowsRealEnd()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var now = DateTime.UtcNow;
        var today = TimeZoneInfo.ConvertTimeFromUtc(now, tz).Date;
        var id = await SeedDowntimeAsync(imm, now.AddHours(-2), null);
        var client = await ClientAsync();
        var query = Query(today.AddDays(-1), today.AddDays(1), new[] { imm });
        var summary = await SummaryAsync(client, query);
        var end = new DateTime(now.AddHours(1).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        await WithDbAsync(db => db.Events.Where(e => e.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.EndTime, end)));

        var details = await DetailsAsync(client, query, summary.AsOf, null);

        details.Seconds.Should().Be(summary.Seconds);
        details.Imms.Single().Events.Single().EndTime.Should().Be(end);
    }

    [Fact]
    public async Task Reasons_GroupById_CurrentName()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var renamed = await SeedReasonAsync("Новое имя");
        var sameOne = await SeedReasonAsync("Двойник");
        var sameTwo = await SeedReasonAsync("Двойник");
        var archived = await SeedReasonAsync("Архивная", isActive: false);
        await SeedDowntimeAsync(imm, At(tz, Day, 1), At(tz, Day, 2), renamed, "Старое имя");
        await SeedDowntimeAsync(imm, At(tz, Day, 3), At(tz, Day, 4), renamed, "Новое имя");
        await SeedDowntimeAsync(imm, At(tz, Day, 5), At(tz, Day, 6), sameOne);
        await SeedDowntimeAsync(imm, At(tz, Day, 7), At(tz, Day, 8), sameTwo);
        await SeedDowntimeAsync(imm, At(tz, Day, 9), At(tz, Day, 10), archived);
        var client = await ClientAsync();

        var report = await SummaryAsync(client, Query(Day, Day, new[] { imm }));

        report.Reasons.Should().HaveCount(4);
        report.Reasons.Single(r => r.ReasonId == renamed).Should()
            .BeEquivalentTo(new { ReasonName = "Новое имя", Seconds = 7200L, EventCount = 2 });
        report.Reasons.Where(r => r.ReasonName == "Двойник").Select(r => r.ReasonId)
            .Should().BeEquivalentTo(new Guid?[] { sameOne, sameTwo });
        report.Reasons.Should().Contain(r => r.ReasonId == archived && r.ReasonName == "Архивная");
    }

    [Fact]
    public async Task Details_WithReason_ExcludesOverlappedTime()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var reason = await SeedReasonAsync("Перекрывающая");
        var plain = await SeedDowntimeAsync(imm, At(tz, Day, 1), At(tz, Day, 4));
        await SeedDowntimeAsync(imm, At(tz, Day, 2), At(tz, Day, 3), reason);
        var client = await ClientAsync();
        var query = Query(Day, Day, new[] { imm });
        var summary = await SummaryAsync(client, query);

        var details = await DetailsAsync(client, query, summary.AsOf, null);

        details.Seconds.Should().Be(7200);
        var item = details.Imms.Single().Events.Single();
        item.Id.Should().Be(plain);
        item.Seconds.Should().Be(7200);
        item.StartTime.Should().Be(At(tz, Day, 1));
        item.EndTime.Should().Be(At(tz, Day, 4));
    }

    [Fact]
    public async Task Details_Operators()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var otherImm = await SeedImmAsync();
        await SeedDowntimeAsync(imm, At(tz, Day, 9), At(tz, Day, 12));
        await SeedDowntimeAsync(otherImm, At(tz, Day, 9), At(tz, Day, 10));
        var login = $"op-{Guid.NewGuid():N}";
        await WithDbAsync(async db =>
        {
            var second = new User { FullName = "Алексеев А. А.", UserName = login + "-2", Role = UserRole.Operator };
            var first = new User { FullName = "Яковлев Я. Я.", UserName = login + "-1", Role = UserRole.Operator };
            db.Users.AddRange(first, second);
            var item = new ShiftPlanItem { Position = 1, StartAtUtc = At(tz, Day, 8), EndAtUtc = At(tz, Day, 20) };
            item.OperatorAssignments.Add(new ShiftImmOperatorAssignment
            {
                ImmId = imm, OperatorId = first.Id, Slot = 1, AssignedAt = At(tz, Day, 8),
                CreatedById = _factory.TestAdjusterId
            });
            item.OperatorAssignments.Add(new ShiftImmOperatorAssignment
            {
                ImmId = imm, OperatorId = second.Id, Slot = 2, AssignedAt = At(tz, Day, 11),
                CreatedById = _factory.TestAdjusterId
            });
            db.ShiftPlanDays.Add(new ShiftPlanDay { ShiftDate = DateOnly.FromDateTime(Day), Items = [item] });
            return await db.SaveChangesAsync();
        });
        var client = await ClientAsync();
        var query = Query(Day, Day, new[] { imm, otherImm });
        var summary = await SummaryAsync(client, query);

        var response = await client.GetAsync(DetailsUrl(query, summary.AsOf, null));
        var json = await response.Content.ReadAsStringAsync();
        var details = (await response.Content.ReadFromJsonAsync<DowntimeReportDetailsDto>())!;

        details.Imms.Single(i => i.ImmId == imm).Events.Single().Operators
            .Should().Equal("Яковлев Я. Я.", "Алексеев А. А.");
        details.Imms.Single(i => i.ImmId == otherImm).Events.Single().Operators.Should().BeEmpty();
        json.Should().NotContain(login);
    }

    /// <summary>Простой 09:00–12:00: первый литейщик до 10:00, оба до 11:00, дальше никого.</summary>
    [Fact]
    public async Task Filters_Operators()
    {
        var tz = await FactoryZoneAsync();
        var day = Day.AddDays(-1);
        var imm = await SeedImmAsync();
        await SeedDowntimeAsync(imm, At(tz, day, 9), At(tz, day, 12));
        var suffix = Guid.NewGuid().ToString("N");
        var first = new User { FullName = "Первый " + suffix, UserName = "f-" + suffix, Role = UserRole.Operator, IsActive = false };
        var second = new User { FullName = "Второй " + suffix, UserName = "s-" + suffix, Role = UserRole.Operator };
        await WithDbAsync(async db =>
        {
            db.Users.AddRange(first, second);
            var item = new ShiftPlanItem { Position = 1, StartAtUtc = At(tz, day, 8), EndAtUtc = At(tz, day, 20) };
            item.OperatorAssignments.Add(new ShiftImmOperatorAssignment
            {
                ImmId = imm, OperatorId = first.Id, Slot = 1, AssignedAt = At(tz, day, 8), UnassignedAt = At(tz, day, 11),
                CreatedById = _factory.TestAdjusterId
            });
            item.OperatorAssignments.Add(new ShiftImmOperatorAssignment
            {
                ImmId = imm, OperatorId = second.Id, Slot = 2, AssignedAt = At(tz, day, 10), UnassignedAt = At(tz, day, 11),
                CreatedById = _factory.TestAdjusterId
            });
            db.ShiftPlanDays.Add(new ShiftPlanDay { ShiftDate = DateOnly.FromDateTime(day), Items = [item] });
            return await db.SaveChangesAsync();
        });
        var client = await ClientAsync();
        var query = Query(day, day, new[] { imm });
        async Task<long> Seconds(string operators) => (await SummaryAsync(client, query + operators)).Seconds;

        (await Seconds("")).Should().Be(3 * 3600);
        (await Seconds($"&operatorIds={first.Id}")).Should().Be(2 * 3600);
        (await Seconds($"&operatorIds={second.Id}")).Should().Be(3600);
        (await Seconds($"&operatorIds={first.Id}&operatorIds={second.Id}")).Should().Be(2 * 3600);
        (await Seconds("&withoutOperator=true")).Should().Be(3600);
        (await Seconds($"&operatorIds={second.Id}&withoutOperator=true")).Should().Be(2 * 3600);
        (await Seconds("&operatorIds=unknown")).Should().Be(0);

        var bySecond = query + $"&operatorIds={second.Id}";
        var summary = await SummaryAsync(client, bySecond);
        var details = await DetailsAsync(client, bySecond, summary.AsOf, null);
        details.Imms.Single().Events.Single().Seconds.Should().Be(3600);

        var operators = await client.GetFromJsonAsync<List<DowntimeReportOperatorDto>>("/api/reports/downtimes/operators");
        operators!.Single(o => o.Id == first.Id).IsActive.Should().BeFalse();
        operators!.Single(o => o.Id == second.Id).FullName.Should().Be(second.FullName);

        var export = await client.PostAsJsonAsync("/api/reports/export/excel", new
        {
            reportType = "downtimes", dateFrom = day, dateTo = day, immIds = new[] { imm }, operatorIds = new[] { second.Id }
        });
        using var book = new XLWorkbook(new MemoryStream(await export.Content.ReadAsByteArrayAsync()));
        book.Worksheet("По причинам").LastRowUsed()!.Cell(2).GetDouble().Should().Be(1);
        book.Worksheet("По причинам").Cell(5, 1).GetString().Should().Be("Литейщики: " + second.FullName);
    }

    [Theory]
    [InlineData(null,      true,  false)]
    [InlineData("include", true,  true)]
    [InlineData("only",    false, true)]
    [InlineData("Only",    false, true)]
    public async Task Filters_ArchiveAndImmIds(string? archive, bool expectActive, bool expectArchived)
    {
        var tz = await FactoryZoneAsync();
        var active = await SeedImmAsync();
        var archived = await SeedImmAsync(isActive: false);
        var notSelected = await SeedImmAsync();
        foreach (var imm in new[] { active, archived, notSelected })
            await SeedDowntimeAsync(imm, At(tz, Day, 13), At(tz, Day, 14));
        var client = await ClientAsync();
        var query = Query(Day, Day, new[] { active, archived }, archive);
        var summary = await SummaryAsync(client, query);

        var details = await DetailsAsync(client, query, summary.AsOf, null);

        var expected = new List<Guid>();
        if (expectActive) expected.Add(active);
        if (expectArchived) expected.Add(archived);
        details.Imms.Select(i => i.ImmId).Should().BeEquivalentTo(expected);
        details.Imms.Should().OnlyContain(i => i.IsActive == (i.ImmId == active));
        summary.EventCount.Should().Be(expected.Count);
    }

    [Fact]
    public async Task FuturePeriod_ReturnsEmpty()
    {
        var imm = await SeedImmAsync();
        await SeedDowntimeAsync(imm, DateTime.UtcNow.AddHours(-1), null);
        var client = await ClientAsync();

        var response = await client.GetAsync(SummaryUrl(Query(Day.AddDays(100), Day.AddDays(101), new[] { imm })));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var report = (await response.Content.ReadFromJsonAsync<DowntimeReportDto>())!;
        report.Reasons.Should().BeEmpty();
        report.Seconds.Should().Be(0);
    }

    [Fact]
    public async Task UnknownReason_ReturnsEmpty()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        await SeedDowntimeAsync(imm, At(tz, Day, 15), At(tz, Day, 16));
        var client = await ClientAsync();

        var response = await client.GetAsync(
            DetailsUrl(Query(Day, Day, new[] { imm }), DateTime.UtcNow, Guid.NewGuid()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<DowntimeReportDetailsDto>())!.Imms.Should().BeEmpty();
    }

    [Theory]
    [InlineData("downtimes?dateFrom=2026-01-02&dateTo=2026-01-01")]
    [InlineData("downtimes/details?dateFrom=2026-01-02&dateTo=2026-01-01&asOf=2026-01-03T00:00:00Z&withoutReason=true")]
    [InlineData("downtimes?dateTo=2026-01-01")]
    [InlineData("downtimes/details?dateFrom=2026-01-01&dateTo=2026-01-01&withoutReason=true")]
    [InlineData("downtimes/details?dateFrom=2026-01-01&dateTo=2026-01-01&asOf=2026-01-02T00:00:00Z&withoutReason=true&reasonId=11111111-1111-1111-1111-111111111111")]
    [InlineData("downtimes/details?dateFrom=2026-01-01&dateTo=2026-01-01&asOf=2026-01-02T00:00:00Z")]
    [InlineData("downtimes/details?dateFrom=2026-01-01&dateTo=2026-01-01&asOf=2026-01-02T00:00:00Z&withoutReason=false")]
    public async Task BadRequests(string path)
    {
        var client = await ClientAsync();

        var response = await client.GetAsync($"/api/reports/{path}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("downtimes?dateFrom=2026-01-01&dateTo=2026-01-01")]
    [InlineData("downtimes/details?dateFrom=2026-01-01&dateTo=2026-01-01&asOf=2026-01-02T00:00:00Z&withoutReason=true")]
    [InlineData("downtimes/operators")]
    public async Task Adjuster_Gets403(string path)
    {
        var client = await ClientAsync("test_adjuster", "Adjuster123!");

        var response = await client.GetAsync($"/api/reports/{path}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---------- Excel ----------

    private static Task<HttpResponseMessage> ExportAsync(HttpClient client, DateTime from, DateTime to,
        params Guid[] immIds) =>
        client.PostAsJsonAsync("/api/reports/export/excel",
            new { reportType = "downtimes", dateFrom = from, dateTo = to, immIds });

    [Fact]
    public async Task Excel_ContainsReasonsAndEvents()
    {
        var tz = await FactoryZoneAsync();
        var imm = await SeedImmAsync();
        var reason = await SeedReasonAsync("Для выгрузки");
        await SeedDowntimeAsync(imm, At(tz, Day, 17), At(tz, Day, 18), reason);
        await SeedDowntimeAsync(imm, At(tz, Day, 19), At(tz, Day, 19, 30));
        var client = await ClientAsync();
        var summary = await SummaryAsync(client, Query(Day, Day, new[] { imm }));

        var response = await ExportAsync(client, Day, Day, imm);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var book = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        book.Worksheets.Select(w => w.Name).Should().Equal("По причинам", "Простои");

        var reasons = book.Worksheet("По причинам");
        var total = reasons.LastRowUsed()!;
        total.Cell(1).GetString().Should().Be("Итого");
        total.Cell(2).GetDouble().Should().BeApproximately(summary.Seconds / 3600.0, 1e-9);
        total.Cell(4).GetDouble().Should().Be(summary.EventCount);

        var downtimes = book.Worksheet("Простои");
        Enumerable.Range(7, downtimes.LastRowUsed()!.RowNumber() - 6)
            .Select(r => downtimes.Cell(r, 1).GetString())
            .Should().Equal("Для выгрузки", "Причина не указана");
    }

    [Fact]
    public async Task Excel_BadPeriod_400()
    {
        var client = await ClientAsync();

        var response = await ExportAsync(client, Day, Day.AddDays(-1));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Excel_Adjuster_403()
    {
        var client = await ClientAsync("test_adjuster", "Adjuster123!");

        var response = await ExportAsync(client, Day, Day);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
