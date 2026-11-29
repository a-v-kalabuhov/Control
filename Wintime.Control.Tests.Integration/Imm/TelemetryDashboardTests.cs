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
}
