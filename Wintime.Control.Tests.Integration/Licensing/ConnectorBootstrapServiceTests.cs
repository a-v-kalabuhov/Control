using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Infrastructure.MQTT;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Wintime.Control.Tests.Integration.Licensing;

[Collection("Integration")]
public class ConnectorBootstrapServiceTests : IClassFixture<LicensingTestFactory>
{
    private readonly LicensingTestFactory _f;
    public ConnectorBootstrapServiceTests(LicensingTestFactory f) => _f = f;

    private async Task<JsonElement> Handle(string payload)
    {
        using var scope = _f.Services.CreateScope();
        var json = await scope.ServiceProvider.GetRequiredService<MqttConnectorRequestHandler>()
            .HandleRequestAsync(payload, CancellationToken.None);
        return JsonDocument.Parse(json!).RootElement;
    }

    [Fact]
    public async Task Response_ContainsInstallation_NullToken_AndAllActiveUsrModbusImms()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        var archived = await _f.CreateUsrModbusImmAsync();
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            db.ConnectorLicenses.RemoveRange(db.ConnectorLicenses);
            (await db.Imms.FindAsync(archived))!.IsActive = false;
            await db.SaveChangesAsync();
        }
        var requestId = Guid.NewGuid();

        var r = await Handle($$"""{ "requestId": "{{requestId}}" }""");

        r.GetProperty("requestId").GetGuid().Should().Be(requestId);
        r.GetProperty("installationId").GetGuid().Should().Be(TestLicenseSigner.InstallationId);
        r.GetProperty("token").ValueKind.Should().Be(JsonValueKind.Null);      // поле есть, значение null
        var ids = r.GetProperty("machines").EnumerateArray().Select(m => m.GetProperty("immId").GetGuid()).ToList();
        ids.Should().Contain(a).And.NotContain(archived).And.NotContain(_f.TestImmId); // TestImmId — не usr-modbus
        r.GetProperty("machines").EnumerateArray().First().TryGetProperty("connectorAlias", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Response_IncludesUnlicensedMachines_AndStoredToken()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        var token = TestLicenseSigner.Issue(_f.Time.GetUtcNow().AddDays(30), [Guid.NewGuid()]);
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            db.ConnectorLicenses.RemoveRange(db.ConnectorLicenses);
            db.ConnectorLicenses.Add(new() { ConnectorType = "usr-modbus", Token = token, UploadedAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var r = await Handle($$"""{ "requestId": "{{Guid.NewGuid()}}" }""");
        r.GetProperty("token").GetString().Should().Be(token);
        r.GetProperty("machines").EnumerateArray().Select(m => m.GetProperty("immId").GetGuid()).Should().Contain(a);
        r.TryGetProperty("allowed", out _).Should().BeFalse();                // рассчитанного разрешения нет
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "requestId": "nope" }""")]
    public async Task MalformedRequest_IsIgnored(string payload)
    {
        using var scope = _f.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<MqttConnectorRequestHandler>()
            .HandleRequestAsync(payload, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task RepeatedRequest_IsIdempotent()
    {
        var id = Guid.NewGuid();
        var r1 = await Handle($$"""{ "requestId": "{{id}}" }""");
        var r2 = await Handle($$"""{ "requestId": "{{id}}" }""");
        r1.GetRawText().Should().Be(r2.GetRawText());
    }
}
