using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Control.Core.DTOs.Personnel;
using Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Control.Tests.Integration.Auth;

/// <summary>PZP-07a, BL-43: Observer видит планирование, отчёты, журналы и мониторинг, но только на чтение.</summary>
[Collection("Integration")]
public class ObserverReadOnlyAccessTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public ObserverReadOnlyAccessTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<HttpClient> ObserverClientAsync()
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_observer", "Observer123!");
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    [Theory]
    [InlineData("/api/orders")]
    [InlineData("/api/molds")]
    [InlineData("/api/producttypes")]
    [InlineData("/api/personnel?isActive=true&role=Adjuster")]
    [InlineData("/api/reports/daily?date=2026-01-01")]
    [InlineData("/api/reports/equipment?dateFrom=2026-01-01&dateTo=2026-01-01")]
    [InlineData("/api/reports/assets?dateFrom=2026-01-01&dateTo=2026-01-01&reportType=Molds")]
    [InlineData("/api/reports/materials?dateFrom=2026-01-01&dateTo=2026-01-01")]
    [InlineData("/api/reports/downtimes?dateFrom=2026-01-01&dateTo=2026-01-01")]
    [InlineData("/api/reports/downtimes/details?dateFrom=2026-01-01&dateTo=2026-01-01&asOf=2026-01-02T00:00:00Z&withoutReason=true")]
    [InlineData("/api/downtime/events?eventType=Downtime&from=2026-01-01&to=2026-01-02")]
    [InlineData("/api/unplanned-runs?from=2026-01-01&to=2026-01-02")]
    public async Task Observer_can_read_lists(string url)
    {
        var client = await ObserverClientAsync();

        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("signals")]
    [InlineData("telemetry-dashboard?from=2026-01-01T00:00:00Z&to=2026-01-01T01:00:00Z&parameters=temp")]
    public async Task Observer_can_read_monitoring(string path)
    {
        var client = await ObserverClientAsync();

        var response = await client.GetAsync($"/api/imm/{_factory.TestImmId}/{path}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Observer_can_export_report_to_excel()
    {
        var client = await ObserverClientAsync();

        var response = await client.PostAsJsonAsync("/api/reports/export/excel",
            new { reportType = "daily", dateFrom = "2026-01-01T00:00:00Z", dateTo = "2026-01-01T00:00:00Z" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>Проверяется только доступ: сама генерация PDF этого отчёта сейчас не работает ни для одной роли.</summary>
    [Fact]
    public async Task Observer_is_not_forbidden_to_export_pdf()
    {
        var client = await ObserverClientAsync();

        var response = await client.PostAsJsonAsync("/api/reports/export/pdf",
            new { reportType = "daily", dateFrom = "2026-01-01T00:00:00Z", dateTo = "2026-01-01T00:00:00Z" });

        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Observer_cannot_change_downtimes()
    {
        var client = await ObserverClientAsync();

        var patch = await client.PatchAsJsonAsync($"/api/downtime/events/{Guid.NewGuid()}", new { comment = "x" });
        var start = await client.PostAsJsonAsync("/api/downtime/events/downtime/start", new { immId = _factory.TestImmId });
        var stop = await client.PostAsJsonAsync("/api/downtime/events/downtime/stop", new { immId = _factory.TestImmId });

        patch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        start.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        stop.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Observer_cannot_assign_task_to_unplanned_run()
    {
        var client = await ObserverClientAsync();

        var candidates = await client.GetAsync($"/api/unplanned-runs/{Guid.NewGuid()}/candidates");
        var assign = await client.PostAsJsonAsync($"/api/unplanned-runs/{Guid.NewGuid()}/assign", new { taskId = Guid.NewGuid() });

        candidates.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        assign.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/api/settings/planning-defaults")]
    [InlineData("/api/shift-plan")]
    public async Task Observer_cannot_read_manager_tools(string url)
    {
        var client = await ObserverClientAsync();

        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>Фильтру «Наладчик» нужны только id и ФИО — логины Observer не видит.</summary>
    [Fact]
    public async Task Observer_gets_personnel_without_logins()
    {
        var client = await ObserverClientAsync();

        var list = await client.GetFromJsonAsync<List<PersonnelDto>>("/api/personnel");

        list.Should().NotBeEmpty();
        list!.Should().OnlyContain(p => p.Login == null);
        list.Should().OnlyContain(p => !string.IsNullOrEmpty(p.FullName));
    }

    [Fact]
    public async Task Manager_gets_personnel_with_logins()
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);

        var list = await client.GetFromJsonAsync<List<PersonnelDto>>("/api/personnel");

        list!.Should().Contain(p => p.Login == "test_observer");
    }

    [Theory]
    [InlineData("/api/orders/{0}")]
    [InlineData("/api/tasks/{0}")]
    [InlineData("/api/molds/{0}")]
    [InlineData("/api/producttypes/{0}")]
    public async Task Observer_reads_by_id_gets_404_not_403(string urlFormat)
    {
        var client = await ObserverClientAsync();

        var response = await client.GetAsync(string.Format(urlFormat, Guid.NewGuid()));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Observer_cannot_create_order()
    {
        var client = await ObserverClientAsync();

        var response = await client.PostAsJsonAsync("/api/orders", new { number = "ORD-OBS", quantity = 1 });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/api/orders/{0}/complete")]
    [InlineData("/api/orders/{0}/cancel")]
    [InlineData("/api/orders/{0}/reopen")]
    public async Task Observer_cannot_change_order_status(string urlFormat)
    {
        var client = await ObserverClientAsync();

        var response = await client.PostAsync(string.Format(urlFormat, Guid.NewGuid()), null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Observer_cannot_detach_task_from_order()
    {
        var client = await ObserverClientAsync();

        var response = await client.DeleteAsync($"/api/orders/{Guid.NewGuid()}/tasks/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
