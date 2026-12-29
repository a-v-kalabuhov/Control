using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Constants;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Licensing;

[Collection("Integration")]
public class LicenseWarningApiTests : IClassFixture<LicensingTestFactory>, IAsyncLifetime
{
    private const string Url = "/api/dashboard/license-warning";
    private DateTimeOffset T0;   // FakeTimeProvider не идёт назад: база каждого теста — текущее время фабрики
    private readonly LicensingTestFactory _f;
    public LicenseWarningApiTests(LicensingTestFactory f) => _f = f;

    public async Task InitializeAsync()
    {
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        await db.ConnectorLicenses.ExecuteDeleteAsync();
        // Набор A каждого теста — только ТПА, созданные в нём.
        var licensed = LicensedConnectorTypes.All.Select(t => t.Code).ToList();
        await db.Imms.Where(i => i.Template.ConnectorType != null && licensed.Contains(i.Template.ConnectorType))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsActive, false));
        T0 = _f.Time.GetUtcNow();
    }
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task Store(string token, string connectorType = LicensedConnectorTypes.UsrModbus)
    {
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.ConnectorLicenses.Add(new() { ConnectorType = connectorType, Token = token, UploadedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private async Task SetActive(Guid immId, bool active)
    {
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        (await db.Imms.FindAsync(immId))!.IsActive = active;
        await db.SaveChangesAsync();
    }

    private static readonly Dictionary<string, (string Login, string Password)> Seeded = new()
    {
        ["admin"] = ("admin", "Admin123!"),
        ["manager"] = ("test_manager", "Manager123!"),
        ["adjuster"] = ("test_adjuster", "Adjuster123!"),
        ["observer"] = ("test_observer", "Observer123!"),
    };

    private async Task<HttpClient> Client(string user)
    {
        var (login, password) = Seeded.TryGetValue(user, out var s) ? s : await CreateUserAsync(user);
        var client = _f.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, login, password);
        token.Should().NotBeNull($"вход {login} должен удаться");
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    /// <summary>Operator/ShiftLead не засеяны: создаём пользователя с уникальным логином.</summary>
    private async Task<(string Login, string Password)> CreateUserAsync(string role)
    {
        var login = $"{role}_{Guid.NewGuid():N}";
        const string password = "Strong123!x";
        using var scope = _f.Services.CreateScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var result = await um.CreateAsync(new User
        {
            UserName = login, Email = $"{login}@test.local", FullName = "Тест " + role, IsActive = true,
            Role = role == "operator" ? UserRole.Operator : UserRole.ShiftLead,
        }, password);
        result.Succeeded.Should().BeTrue(string.Join("; ", result.Errors.Select(e => e.Description)));
        return (login, password);
    }

    private async Task<JsonElement> Get(string user = "admin")
    {
        var c = await Client(user);
        var r = await c.GetAsync(Url);
        r.StatusCode.Should().Be(HttpStatusCode.OK);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<List<JsonElement>> GetList() => (await Get()).EnumerateArray().ToList();
    private async Task<JsonElement> GetSingle() => (await GetList()).Should().ContainSingle().Subject;

    [Fact]
    public async Task NoActiveUsrModbus_ReturnsEmpty_ForMissingAndForValid()
    {
        (await GetList()).Should().BeEmpty();              // нет JWT
        await Store(TestLicenseSigner.Issue(T0.AddDays(3), [Guid.NewGuid()]));
        (await GetList()).Should().BeEmpty();              // действующий, скоро истекает
        _ = _f.TestImmId;                                                     // не-usr-modbus ТПА в A не входит
    }

    [Fact]
    public async Task Missing_IsCritical()
    {
        await _f.CreateUsrModbusImmAsync();
        var w = await GetSingle();
        w.GetProperty("severity").GetString().Should().Be("Critical");
        w.GetProperty("reason").GetString().Should().Be("Missing");
        w.GetProperty("configuredImmCount").GetInt32().Should().Be(1);
        w.GetProperty("unlicensedImmCount").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Invalid_Tampered_UntrustedClaimsNotExposed()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        var parts = TestLicenseSigner.Issue(T0.AddDays(60), [a]).Split('.');
        await Store(parts[0] + "." + parts[1] + "." + parts[2][..^4] + "AAAA");
        var w = await GetSingle();
        w.GetProperty("reason").GetString().Should().Be("Invalid");
        w.GetProperty("expiresOn").ValueKind.Should().Be(JsonValueKind.Null);
        w.GetProperty("maxImms").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Invalid_ForeignInstallation_IsCritical()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(60), [a], installationId: Guid.NewGuid()));
        var w = await GetSingle();
        w.GetProperty("reason").GetString().Should().Be("Invalid");
        w.GetProperty("unlicensedImmCount").GetInt32().Should().Be(0);       // подлинная подпись — признак есть
    }

    [Fact]
    public async Task Expired_AtExactlyExp_IsCritical()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(1), [a]));
        _f.Time.SetUtcNow(T0.AddDays(1));
        var w = await GetSingle();
        w.GetProperty("severity").GetString().Should().Be("Critical");
        w.GetProperty("reason").GetString().Should().Be("Expired");
    }

    [Fact]
    public async Task Valid_AllListed_FarExpiry_ReturnsEmpty()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(60), [a, Guid.NewGuid()])); // лишний ID баннер не создаёт
        (await GetList()).Should().BeEmpty();
    }

    [Fact]
    public async Task ExpiringSoon_AtExactly14Days_ReturnsWarning()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(14), [a]));
        var w = await GetSingle();
        w.GetProperty("severity").GetString().Should().Be("Warning");
        w.GetProperty("reason").GetString().Should().Be("ExpiringSoon");
        w.GetProperty("daysRemaining").GetInt32().Should().Be(14);
        w.GetProperty("expiresOn").GetString().Should().Be("2026-12-31");
        w.GetProperty("timeZone").GetString().Should().Be("Europe/Moscow");
    }

    [Fact]
    public async Task ExpiringSoon_UnderOneDay_DaysRemainingIsOne()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddHours(5), [a]));
        (await GetSingle()).GetProperty("daysRemaining").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task UnlicensedImms_Partial_Full_AndCombinedWithExpiringSoon()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        var b = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(60), [a]));
        var partial = await GetSingle();
        partial.GetProperty("reason").GetString().Should().Be("UnlicensedImms");
        partial.GetProperty("unlicensedImmCount").GetInt32().Should().Be(1);
        partial.GetProperty("expiringSoon").GetBoolean().Should().BeFalse();

        await InitializeAsync();
        var c = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(5), [Guid.NewGuid()]));
        var full = await GetSingle();
        full.GetProperty("severity").GetString().Should().Be("Warning");
        full.GetProperty("unlicensedImmCount").GetInt32().Should().Be(1);
        full.GetProperty("configuredImmCount").GetInt32().Should().Be(1);
        full.GetProperty("expiringSoon").GetBoolean().Should().BeTrue();
        full.GetProperty("daysRemaining").GetInt32().Should().Be(5);
        _ = (b, c);
    }

    [Fact]
    public async Task ArchiveAndReactivate_TogglesWarning()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        (await GetSingle()).GetProperty("reason").GetString().Should().Be("Missing");
        await SetActive(a, false);
        (await GetList()).Should().BeEmpty();
        await SetActive(a, true);
        (await GetSingle()).GetProperty("reason").GetString().Should().Be("Missing");
    }

    [Theory]
    [InlineData(LicensedConnectorTypes.UsrModbus)]
    [InlineData(LicensedConnectorTypes.KemroOpc)]
    [InlineData(LicensedConnectorTypes.OpcUa)]
    public async Task Missing_IsCritical_ForType(string connectorType)
    {
        await _f.CreateConnectorImmAsync(connectorType);
        var w = await GetSingle();
        w.GetProperty("connectorType").GetString().Should().Be(connectorType);
        w.GetProperty("severity").GetString().Should().Be("Critical");
        w.GetProperty("reason").GetString().Should().Be("Missing");
    }

    [Fact]
    public async Task Problems_OfSeveralTypes_AreIndependentAndOrdered()
    {
        var usr = await _f.CreateUsrModbusImmAsync();
        await _f.CreateUsrModbusImmAsync();
        var keba = await _f.CreateConnectorImmAsync(LicensedConnectorTypes.KemroOpc);
        var opcUa = await _f.CreateConnectorImmAsync(LicensedConnectorTypes.OpcUa);
        await Store(TestLicenseSigner.Issue(T0.AddDays(60), [usr]));
        await Store(TestLicenseSigner.Issue(T0.AddDays(-1), [keba], connectorType: LicensedConnectorTypes.KemroOpc),
            LicensedConnectorTypes.KemroOpc);
        await Store(TestLicenseSigner.Issue(T0.AddDays(60), [opcUa], connectorType: LicensedConnectorTypes.OpcUa),
            LicensedConnectorTypes.OpcUa);

        var list = await GetList();

        list.Select(w => (w.GetProperty("connectorType").GetString(), w.GetProperty("severity").GetString(),
                w.GetProperty("reason").GetString()))
            .Should().Equal((LicensedConnectorTypes.KemroOpc, "Critical", "Expired"),
                (LicensedConnectorTypes.UsrModbus, "Warning", "UnlicensedImms"));
    }

    [Fact]
    public async Task TypeWithoutActiveImms_HasNoWarning_EvenIfExpired()
    {
        await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(-1), [Guid.NewGuid()], connectorType: LicensedConnectorTypes.KemroOpc),
            LicensedConnectorTypes.KemroOpc);
        (await GetSingle()).GetProperty("connectorType").GetString().Should().Be(LicensedConnectorTypes.UsrModbus);
    }

    [Fact]
    public async Task Dto_DoesNotLeakTokenInstallationOrIds()
    {
        var a = await _f.CreateUsrModbusImmAsync();
        await Store(TestLicenseSigner.Issue(T0.AddDays(3), [a]));
        var raw = (await Get()).GetRawText();
        raw.Should().NotContain(TestLicenseSigner.InstallationId.ToString())
            .And.NotContain(a.ToString())
            .And.NotContain("token");
    }

    [Theory]
    [InlineData("admin", HttpStatusCode.OK)]
    [InlineData("manager", HttpStatusCode.OK)]
    [InlineData("adjuster", HttpStatusCode.OK)]
    [InlineData("observer", HttpStatusCode.OK)]
    [InlineData("operator", HttpStatusCode.OK)]
    [InlineData("shiftlead", HttpStatusCode.Forbidden)]
    public async Task Roles(string user, HttpStatusCode expected)
    {
        var c = await Client(user);
        (await c.GetAsync(Url)).StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task Anonymous_Is401()
    {
        (await _f.CreateClient().GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
