using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Constants;
using Wintime.Control.Core.DTOs.Imm;
using Wintime.Control.Core.Entities;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Wintime.Control.Tests.Integration.Imm;

[Collection("Integration")]
public class TelemetryDashboardTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public TelemetryDashboardTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<Guid> SeedImmWithTelemetryAsync(DateTime from)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm
        {
            Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true
        };
        db.Imms.Add(imm);
        await db.SaveChangesAsync();

        // Шаблон TestTemplate содержит датчик "temp" типа float.
        var stream = new TelemetryStream { ImmId = imm.Id, ParameterName = "temp" };
        db.TelemetryStreams.Add(stream);
        await db.SaveChangesAsync();

        db.Telemetry.Add(new Telemetry { StreamId = stream.Id, Timestamp = from.AddMinutes(1), ValueNumeric = 218.4m });
        db.Telemetry.Add(new Telemetry { StreamId = stream.Id, Timestamp = from.AddMinutes(2), ValueNumeric = 219.1m });
        db.ImmCycles.Add(new ImmCycle
        {
            ImmId = imm.Id, StartTime = from.AddMinutes(1), EndTime = from.AddMinutes(2),
            DurationSeconds = 60, IsSuccessful = true, Cavities = 1, Cushion = 412.5m
        });
        await db.SaveChangesAsync();
        return imm.Id;
    }

    private async Task<HttpClient> ManagerClientAsync()
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    [Fact]
    public async Task Returns_Signals_Cycles_And_StatusSegments()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var to   = from.AddHours(1);
        var immId = await SeedImmWithTelemetryAsync(from);

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={to:O}&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto.Should().NotBeNull();
        dto!.Signals.Should().ContainSingle();
        dto.Signals[0].ParameterName.Should().Be("temp");
        dto.Signals[0].Type.Should().Be("float");
        dto.Signals[0].Points.Should().HaveCount(2);
        dto.Cycles.Should().ContainSingle();
        dto.Cycles[0].Cushion.Should().Be(412.5m);
        dto.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task Empty_Parameters_Returns_400()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var immId = await SeedImmWithTelemetryAsync(from);

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task NonExistent_Imm_Returns_404()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var immId = Guid.NewGuid();

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Window_Over_4h_Returns_400()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var immId = await SeedImmWithTelemetryAsync(from);

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={from.AddHours(5):O}&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Adjuster_Is_Forbidden()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var immId = await SeedImmWithTelemetryAsync(from);

        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_adjuster", "Adjuster123!");
        AuthHelper.SetBearerToken(client, token!);

        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Signals_Endpoint_Returns_Template_Sensors()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var immId = await SeedImmWithTelemetryAsync(from);

        var client = await ManagerClientAsync();
        var resp = await client.GetAsync($"/api/imm/{immId}/signals");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var signals = await resp.Content.ReadFromJsonAsync<List<TelemetrySignalMetaDto>>();
        signals.Should().NotBeNull();
        signals!.Should().Contain(s => s.ParameterName == "temp" && s.Type == "float");
    }

    [Fact]
    public async Task PointsFrom_Narrows_Telemetry_But_Keeps_FullWindow_Cycles()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var to   = from.AddHours(1);
        // Точки на +1 и +2 мин, цикл на +1..+2 мин.
        var immId = await SeedImmWithTelemetryAsync(from);

        var client = await ManagerClientAsync();
        // pointsFrom на +90 c — первая точка (+1 мин) должна отсеяться, вторая (+2 мин) остаться.
        var pointsFrom = from.AddSeconds(90);
        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={to:O}&parameters=temp&pointsFrom={pointsFrom:O}";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Signals[0].Points.Should().ContainSingle("точки сужены pointsFrom");
        dto.Cycles.Should().ContainSingle("циклы всегда за полное окно, pointsFrom их не трогает");
    }

    [Fact]
    public async Task Seed_Point_Prepended_When_Row_Before_Window()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var to   = from.AddHours(1);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm
        {
            Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true
        };
        db.Imms.Add(imm);
        await db.SaveChangesAsync();

        // Точка ДО окна (seed-кандидат) и точка внутри окна.
        var stream = new TelemetryStream { ImmId = imm.Id, ParameterName = "temp" };
        db.TelemetryStreams.Add(stream);
        db.Telemetry.Add(new Telemetry { Stream = stream, Timestamp = from.AddMinutes(-1), ValueNumeric = 200m });
        db.Telemetry.Add(new Telemetry { Stream = stream, Timestamp = from.AddMinutes(1), ValueNumeric = 210m });
        await db.SaveChangesAsync();

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{imm.Id}/telemetry-dashboard?from={from:O}&to={to:O}&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Signals[0].Points.Should().HaveCount(2, "seed-точка (до окна) + точка внутри окна");
        dto.Signals[0].Points[0].T.Should().BeBefore(from, "seed сохраняет реальный timestamp, не подрезается к from");
        dto.Signals[0].Points[0].Num.Should().Be(200m);
    }

    [Fact]
    public async Task Seed_Point_Not_Added_On_Delta_Fetch()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var to   = from.AddHours(1);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm
        {
            Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true
        };
        db.Imms.Add(imm);
        await db.SaveChangesAsync();

        var stream = new TelemetryStream { ImmId = imm.Id, ParameterName = "temp" };
        db.TelemetryStreams.Add(stream);
        db.Telemetry.Add(new Telemetry { Stream = stream, Timestamp = from.AddMinutes(-1), ValueNumeric = 200m });
        db.Telemetry.Add(new Telemetry { Stream = stream, Timestamp = from.AddMinutes(1), ValueNumeric = 210m });
        await db.SaveChangesAsync();

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{imm.Id}/telemetry-dashboard?from={from:O}&to={to:O}&parameters=temp&pointsFrom={from:O}";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Signals[0].Points.Should().ContainSingle("на дельта-запросе seed не добавляется, только точка внутри окна");
        dto.Signals[0].Points[0].Num.Should().Be(210m);
    }

    [Fact]
    public async Task MissingStreams_ReturnsEmptySignals_WithoutTouchingTelemetry()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var immId = await SeedImmWithTelemetryAsync(from); // есть только поток "temp"

        var client = await ManagerClientAsync();
        TelemetryTableSqlProbe.Reset();
        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}&parameters=unknown1&parameters=unknown2";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Signals.Should().HaveCount(2);
        dto.Signals.Should().OnlyContain(s => s.Points.Count == 0);
        TelemetryTableSqlProbe.CommandsOnTelemetry.Should().Be(0,
            "если ни один поток не разрешён, ни оконный SQL, ни carry-in к Telemetry не выполняются");
    }

    [Fact]
    public async Task DuplicateParameters_DoNotDuplicatePoints()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        var immId = await SeedImmWithTelemetryAsync(from);

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{immId}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}&parameters=temp&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Signals.Should().HaveCount(2, "исходный список parameters сохраняется в ответе");
        dto.Signals.Should().OnlyContain(s => s.Points.Count == 2,
            "повторное имя не дублирует строки через CROSS JOIN LATERAL");
    }

    [Fact]
    public async Task DuplicateParameters_ShareSeedOnlyPoints()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm
        {
            Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true
        };
        db.Imms.Add(imm);
        var stream = new TelemetryStream { ImmId = imm.Id, ParameterName = "temp" };
        db.TelemetryStreams.Add(stream);
        db.Telemetry.Add(new Telemetry
        {
            Stream = stream, Timestamp = from.AddMinutes(-5), ValueNumeric = 200m
        });
        await db.SaveChangesAsync();

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{imm.Id}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}&parameters=temp&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Signals.Should().HaveCount(2);
        foreach (var signal in dto.Signals)
        {
            signal.ParameterName.Should().Be("temp");
            var point = signal.Points.Should().ContainSingle(
                "каждый дубликат получает ровно одну общую seed-точку даже без оконных строк").Which;
            point.T.Should().Be(from.AddMinutes(-5));
            point.Num.Should().Be(200m);
        }
    }

    [Fact]
    public async Task Truncated_GlobalLimitAcrossStreams()
    {
        // В тестовой фабрике MaxPoints = 3.
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm
        {
            Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true
        };
        db.Imms.Add(imm);
        var streamA = new TelemetryStream { ImmId = imm.Id, ParameterName = "temp" };
        var streamB = new TelemetryStream { ImmId = imm.Id, ParameterName = "pressure" };
        db.TelemetryStreams.AddRange(streamA, streamB);
        await db.SaveChangesAsync();
        // Чередующиеся по времени точки двух потоков: A1 B1 A2 B2 A3
        db.Telemetry.AddRange(
            new Telemetry { StreamId = streamA.Id, Timestamp = from.AddMinutes(1), ValueNumeric = 1m },
            new Telemetry { StreamId = streamB.Id, Timestamp = from.AddMinutes(2), ValueNumeric = 2m },
            new Telemetry { StreamId = streamA.Id, Timestamp = from.AddMinutes(3), ValueNumeric = 3m },
            new Telemetry { StreamId = streamB.Id, Timestamp = from.AddMinutes(4), ValueNumeric = 4m },
            new Telemetry { StreamId = streamA.Id, Timestamp = from.AddMinutes(5), ValueNumeric = 5m });
        await db.SaveChangesAsync();

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{imm.Id}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}&parameters=temp&parameters=pressure";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Truncated.Should().BeTrue();
        var allPoints = dto.Signals.SelectMany(s => s.Points).OrderBy(p => p.T).ToList();
        allPoints.Should().HaveCount(3, "глобальный лимит MaxPoints применяется к объединённому окну");
        allPoints.Select(p => p.T).Should().Equal(
            from.AddMinutes(1), from.AddMinutes(2), from.AddMinutes(3));
    }

    [Fact]
    public async Task FutureTo_ClampedToEffectiveTo()
    {
        var now = DateTime.UtcNow;
        var from = now.AddHours(-1);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm
        {
            Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true
        };
        db.Imms.Add(imm);
        var stream = new TelemetryStream { ImmId = imm.Id, ParameterName = "temp" };
        db.TelemetryStreams.Add(stream);
        await db.SaveChangesAsync();
        db.Telemetry.AddRange(
            new Telemetry { StreamId = stream.Id, Timestamp = now.AddMinutes(-10), ValueNumeric = 1m },
            new Telemetry { StreamId = stream.Id, Timestamp = now.AddMinutes(10), ValueNumeric = 2m }); // «будущее»
        await db.SaveChangesAsync();

        var client = await ManagerClientAsync();
        var url = $"/api/imm/{imm.Id}/telemetry-dashboard?from={from:O}&to={now.AddHours(1):O}&parameters=temp";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        dto!.Signals[0].Points.Should().ContainSingle().Which.Num.Should().Be(1m,
            "точка после effectiveTo = min(toUtc, nowUtc) не возвращается");
    }

    [Fact]
    public async Task CarryIn_BatchedPerStream_OnlyBeforeWindow()
    {
        var from = new DateTime(2026, 7, 27, 8, 0, 0, DateTimeKind.Utc);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm
        {
            Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true
        };
        db.Imms.Add(imm);
        var withSeed = new TelemetryStream { ImmId = imm.Id, ParameterName = "temp" };
        var withoutSeed = new TelemetryStream { ImmId = imm.Id, ParameterName = "pressure" };
        db.TelemetryStreams.AddRange(withSeed, withoutSeed);
        await db.SaveChangesAsync();
        db.Telemetry.AddRange(
            // Последняя из двух pre-window точек обязана стать seed (DESC LIMIT 1).
            new Telemetry { StreamId = withSeed.Id, Timestamp = from.AddMinutes(-10), ValueNumeric = 90m },
            new Telemetry { StreamId = withSeed.Id, Timestamp = from.AddMinutes(-5), ValueNumeric = 100m },
            // Точка ровно на левой границе — оконная (>=), а не carry-in (<).
            // Одна дополнительная внутренняя точка оставляет temp + pressure в пределах MaxPoints = 3.
            new Telemetry { StreamId = withSeed.Id, Timestamp = from, ValueNumeric = 99m },
            new Telemetry { StreamId = withSeed.Id, Timestamp = from.AddMinutes(1), ValueNumeric = 101m },
            // У pressure точка только внутри окна — seed-точки быть не должно.
            new Telemetry { StreamId = withoutSeed.Id, Timestamp = from.AddMinutes(1), ValueNumeric = 5m });
        await db.SaveChangesAsync();

        var client = await ManagerClientAsync();
        TelemetryTableSqlProbe.Reset();
        var url = $"/api/imm/{imm.Id}/telemetry-dashboard?from={from:O}&to={from.AddHours(1):O}&parameters=temp&parameters=pressure";
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var dto = await resp.Content.ReadFromJsonAsync<TelemetryDashboardDto>();
        var temp = dto!.Signals.Single(s => s.ParameterName == "temp");
        temp.Points.Should().HaveCount(3);
        temp.Points.Select(p => p.T).Should().Equal(
            from.AddMinutes(-5), from, from.AddMinutes(1));
        temp.Points.Select(p => p.Num).Should().Equal(100m, 99m, 101m);
        var pressure = dto.Signals.Single(s => s.ParameterName == "pressure");
        pressure.Points.Should().ContainSingle().Which.Num.Should().Be(5m);
        TelemetryTableSqlProbe.CommandsOnTelemetry.Should().Be(2,
            "один оконный запрос + один пакетный carry-in");
    }
}
