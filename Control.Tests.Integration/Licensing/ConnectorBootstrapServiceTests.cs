using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Control.Core.Interfaces;
using Control.Infrastructure.Licensing;
using Microsoft.Extensions.Logging;
using Control.Core.Constants;
using Control.Infrastructure.Data;
using Control.Infrastructure.MQTT;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Licensing;

[Collection("Integration")]
public class ConnectorBootstrapServiceTests : IClassFixture<LicensingTestFactory>
{
    private readonly LicensingTestFactory _f;
    public ConnectorBootstrapServiceTests(LicensingTestFactory f) => _f = f;

    private async Task<JsonElement> Handle(string payload, string type = LicensedConnectorTypes.UsrModbus)
    {
        using var scope = _f.Services.CreateScope();
        var json = await scope.ServiceProvider.GetRequiredService<MqttConnectorRequestHandler>()
            .HandleRequestAsync(type, payload, CancellationToken.None);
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
            .HandleRequestAsync(LicensedConnectorTypes.UsrModbus, payload, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task RepeatedRequest_IsIdempotent()
    {
        var id = Guid.NewGuid();
        var r1 = await Handle($$"""{ "requestId": "{{id}}" }""");
        var r2 = await Handle($$"""{ "requestId": "{{id}}" }""");
        r1.GetRawText().Should().Be(r2.GetRawText());
    }

    private static string Request() => $$"""{ "requestId": "{{Guid.NewGuid()}}" }""";

    private static JsonElement Machine(JsonElement response, Guid immId) =>
        response.GetProperty("machines").EnumerateArray().Single(m => m.GetProperty("immId").GetGuid() == immId);

    [Theory]
    [InlineData(LicensedConnectorTypes.UsrModbus)]
    [InlineData(LicensedConnectorTypes.KemroOpc)]
    [InlineData(LicensedConnectorTypes.OpcUa)]
    public async Task Response_ContainsOnlyOwnTypeMachinesAndToken(string type)
    {
        var imms = new Dictionary<string, Guid>();
        var tokens = new Dictionary<string, string>();
        foreach (var t in LicensedConnectorTypes.All)
        {
            imms[t.Code] = await _f.CreateConnectorImmAsync(t.Code);
            tokens[t.Code] = TestLicenseSigner.Issue(_f.Time.GetUtcNow().AddDays(30), [imms[t.Code]],
                connectorType: t.Code);
        }
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            db.ConnectorLicenses.RemoveRange(db.ConnectorLicenses);
            await db.SaveChangesAsync();
            db.ConnectorLicenses.AddRange(tokens.Select(t => new Core.Entities.ConnectorLicense
                { ConnectorType = t.Key, Token = t.Value, UploadedAtUtc = DateTime.UtcNow }));
            await db.SaveChangesAsync();
        }

        var r = await Handle(Request(), type);

        r.GetProperty("token").GetString().Should().Be(tokens[type]);
        var ids = r.GetProperty("machines").EnumerateArray().Select(m => m.GetProperty("immId").GetGuid()).ToList();
        ids.Should().Contain(imms[type]).And.NotContain(imms.Where(i => i.Key != type).Select(i => i.Value));
    }

    [Fact]
    public async Task UsrModbus_HasNoTemplateConfigProperty()
    {
        await _f.CreateUsrModbusImmAsync();

        var r = await Handle(Request());

        var machines = r.GetProperty("machines").EnumerateArray().ToList();
        machines.Should().NotBeEmpty()
            .And.OnlyContain(m => !HasTemplateConfig(m));
    }

    private static bool HasTemplateConfig(JsonElement machine) => machine.TryGetProperty("templateConfig", out _);

    [Theory]
    [InlineData(LicensedConnectorTypes.KemroOpc)]
    [InlineData(LicensedConnectorTypes.OpcUa)]
    public async Task TemplateConfig_IsParsedObject(string type)
    {
        var id = await _f.CreateConnectorImmAsync(type, jsonConfig: """{"mode_opc_path":"SVs.x","sensors":[]}""");

        var config = Machine(await Handle(Request(), type), id).GetProperty("templateConfig");

        config.ValueKind.Should().Be(JsonValueKind.Object);
        config.GetProperty("mode_opc_path").GetString().Should().Be("SVs.x");
    }

    public static TheoryData<string> BrokenTemplates => new()
    {
        "{ broken", "", "[1]", "null",
        // объект с непарным суррогатом разбирается, но не записывается в ответ
        """{"a":"\ud800"}""", """{"\ud800":1}""",
        // объект, вложенный так глубоко, что в составе ответа он превысил бы предел глубины JSON (64)
        string.Concat(Enumerable.Repeat("{\"a\":", 63)) + "1" + new string('}', 63),
    };

    [Theory]
    [MemberData(nameof(BrokenTemplates))]
    public async Task BrokenTemplate_GivesNull_AndDoesNotAffectOthers(string jsonConfig)
    {
        const string type = LicensedConnectorTypes.KemroOpc;
        var bad = await _f.CreateConnectorImmAsync(type, jsonConfig: jsonConfig);
        var good = await _f.CreateConnectorImmAsync(type, jsonConfig: """{"sensors":[]}""");

        var r = await Handle(Request(), type);

        Machine(r, bad).GetProperty("templateConfig").ValueKind.Should().Be(JsonValueKind.Null);
        Machine(r, good).GetProperty("templateConfig").ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task BrokenTemplate_IsLoggedOnce_WithReason()
    {
        const string type = LicensedConnectorTypes.KemroOpc;
        var bad = await _f.CreateConnectorImmAsync(type, jsonConfig: "[\"secret-content\"]");
        var good = await _f.CreateConnectorImmAsync(type, jsonConfig: """{"sensors":[]}""");
        var logger = new RecordingLogger();
        using var scope = _f.Services.CreateScope();
        var services = scope.ServiceProvider;
        var service = new ConnectorBootstrapService(services.GetRequiredService<ControlDbContext>(),
            services.GetRequiredService<IInstallationContext>(), services.GetRequiredService<ILicensingService>(),
            new BrokenTemplateLog(logger));

        await service.BuildAsync(LicensedConnectorTypes.Find(type)!, Guid.NewGuid(), CancellationToken.None);
        await service.BuildAsync(LicensedConnectorTypes.Find(type)!, Guid.NewGuid(), CancellationToken.None);

        logger.Messages.Should().ContainSingle(m => m.Contains(bad.ToString()))
            .Which.Should().Contain("не объект JSON").And.NotContain("secret-content");
        logger.Messages.Should().NotContain(m => m.Contains(good.ToString()));
    }

    private sealed class RecordingLogger : ILogger<BrokenTemplateLog>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    [Theory]
    [InlineData("modbus")]
    [InlineData("KEMRO-OPC")]
    public async Task UnknownType_IsIgnored(string type)
    {
        using var scope = _f.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<MqttConnectorRequestHandler>()
            .HandleRequestAsync(type, Request(), CancellationToken.None)).Should().BeNull();
    }
}
