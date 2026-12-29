using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Control.Core.Entities;
using Control.Core.Enums;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Control.Infrastructure.Data;
using Control.Infrastructure.Licensing;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Licensing;

[Collection("Integration")]
public class LicensingApiTests : IClassFixture<LicensingTestFactory>, IAsyncLifetime
{
    private readonly LicensingTestFactory _f;
    private DateTimeOffset Now => _f.Time.GetUtcNow();
    public LicensingApiTests(LicensingTestFactory f) => _f = f;

    public async Task InitializeAsync()
    {
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        await db.ConnectorLicenses.ExecuteDeleteAsync();   // каждый тест с чистой лицензией
        // FakeTimeProvider не идёт назад: тесты берут Now динамически, время только растёт.
    }
    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly Dictionary<string, (string Login, string Password)> Seeded = new()
    {
        ["admin"] = ("admin", "Admin123!"),
        ["manager"] = ("test_manager", "Manager123!"),
        ["adjuster"] = ("test_adjuster", "Adjuster123!"),
        ["observer"] = ("test_observer", "Observer123!"),
    };

    private async Task<HttpClient> Client(string user = "admin")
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

    private static MultipartFormDataContent Form(string token, string? candidate = null, string? @base = null, bool sendBase = false)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(token));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "license.jwt");
        if (candidate is not null) form.Add(new StringContent(candidate), "candidateTokenSha256");
        if (sendBase || @base is not null) form.Add(new StringContent(@base ?? ""), "baseTokenSha256");
        return form;
    }

    private static string Sha(string t) => LicenseTokenNormalizer.Sha256Hex(LicenseTokenNormalizer.Normalize(t));

    private async Task<JsonElement> Preview(HttpClient c, string token, string type = "usr-modbus")
    {
        var r = await c.PostAsync($"/api/settings/licensing/{type}/preview", Form(token));
        r.StatusCode.Should().Be(HttpStatusCode.OK);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpResponseMessage> Confirm(HttpClient c, string token, string? baseSha, string type = "usr-modbus") =>
        await c.PutAsync($"/api/settings/licensing/{type}", Form(token, Sha(token), baseSha, sendBase: true));

    /// <summary>Элемент connectors нужного типа из GET.</summary>
    private static async Task<JsonElement> State(HttpClient c, string type = "usr-modbus")
    {
        var r = await c.GetFromJsonAsync<JsonElement>("/api/settings/licensing");
        return r.GetProperty("connectors").EnumerateArray().Single(e => e.GetProperty("connectorType").GetString() == type);
    }

    private static IEnumerable<Guid> Ids(JsonElement state, string property) =>
        state.GetProperty(property).EnumerateArray().Select(e => e.GetProperty("id").GetGuid());

    private async Task<string?> StoredToken(string type = "usr-modbus")
    {
        using var scope = _f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ControlDbContext>().ConnectorLicenses
            .Where(l => l.ConnectorType == type).Select(l => l.Token).SingleOrDefaultAsync();
    }

    private string Valid(params Guid[] ids) => TestLicenseSigner.Issue(Now.AddDays(60), ids.Length == 0 ? [_f.TestImmId] : ids);

    [Fact]
    public async Task Get_Manager_IsAllowed()
    {
        var r = await (await Client("manager")).GetAsync("/api/settings/licensing");
        r.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Get_NoLicense_IsBlockedMissing_WithInstallationId()
    {
        var c = await Client();
        (await c.GetFromJsonAsync<JsonElement>("/api/settings/licensing"))
            .GetProperty("installationId").GetGuid().Should().Be(TestLicenseSigner.InstallationId);
        var r = await State(c);
        r.GetProperty("state").GetString().Should().Be("Blocked");
        r.GetProperty("reason").GetString().Should().Be("Missing");
    }

    [Fact]
    public async Task PreviewValidLicense_DoesNotChangeCurrent()
    {
        var p = await Preview(await Client(), Valid());
        p.GetProperty("status").GetString().Should().Be("Valid");
        p.GetProperty("claims").GetProperty("jti").GetString().Should().Be("lic-it");
        p.GetProperty("baseTokenSha256").ValueKind.Should().Be(JsonValueKind.Null);
        (await StoredToken()).Should().BeNull();
    }

    [Fact]
    public async Task PreviewInvalidLicense_DoesNotChangeCurrent()
    {
        var p = await Preview(await Client(), "garbage");
        p.GetProperty("status").GetString().Should().Be("Invalid");
        p.GetProperty("claims").ValueKind.Should().Be(JsonValueKind.Null);
        (await StoredToken()).Should().BeNull();
    }

    [Fact]
    public async Task PreviewExpired_ShowsClaims_StatusExpired()
    {
        var p = await Preview(await Client(), TestLicenseSigner.Issue(Now.AddSeconds(-1), [_f.TestImmId]));
        p.GetProperty("status").GetString().Should().Be("Expired");
        p.GetProperty("claims").ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task PreviewForeignInstallation_Invalid_ButClaimsShown()
    {
        var p = await Preview(await Client(), TestLicenseSigner.Issue(Now.AddDays(30), [_f.TestImmId], installationId: Guid.NewGuid()));
        p.GetProperty("status").GetString().Should().Be("Invalid");
        p.GetProperty("claims").ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task ConfirmValidLicense_ReplacesCurrent()
    {
        var c = await Client();
        var token = Valid();
        var r = await Confirm(c, token, null);
        r.StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredToken()).Should().Be(token);
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().Should().Be("Valid");

        var next = TestLicenseSigner.Issue(Now.AddDays(90), [_f.TestImmId], jti: "lic-2");
        (await Confirm(c, next, Sha(token))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredToken()).Should().Be(next);
    }

    [Fact]
    public async Task Normalization_BomAndWhitespace_SameHashAndStoredNormalized()
    {
        var token = Valid();
        var p = await Preview(await Client(), "\uFEFF  " + token + "\r\n");
        p.GetProperty("candidateTokenSha256").GetString().Should().Be(Sha(token));
        (await Confirm(await Client(), "\uFEFF" + token + "\n", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredToken()).Should().Be(token);
    }

    [Fact]
    public async Task ConfirmExpiredLicense_DoesNotChangeCurrent()
    {
        var r = await Confirm(await Client(), TestLicenseSigner.Issue(Now.AddSeconds(-1), [_f.TestImmId]), null);
        r.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StoredToken()).Should().BeNull();
    }

    [Fact]
    public async Task ConfirmInvalid_Returns400()
    {
        (await Confirm(await Client(), "garbage", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CancelledPreview_DoesNotChangeCurrent()
    {
        var c = await Client();
        var token = Valid();
        (await Confirm(c, token, null)).EnsureSuccessStatusCode();
        await Preview(c, TestLicenseSigner.Issue(Now.AddDays(10), [_f.TestImmId], jti: "other")); // предпросмотр без подтверждения
        (await StoredToken()).Should().Be(token);
    }

    [Fact]
    public async Task CandidateHashMismatch_Returns409PreviewMismatch()
    {
        var token = Valid();
        var r = await (await Client()).PutAsync("/api/settings/licensing/usr-modbus", Form(token, Sha("other"), null, sendBase: true));
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("licensePreviewMismatch");
    }

    [Fact]
    public async Task ChangedBaseLicense_ReturnsConflict()
    {
        var c = await Client();
        var first = Valid();
        (await Confirm(c, first, null)).EnsureSuccessStatusCode();
        var r = await Confirm(c, TestLicenseSigner.Issue(Now.AddDays(90), [_f.TestImmId], jti: "x"), null); // устаревший base=null
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await StoredToken()).Should().Be(first);
    }

    [Fact]
    public async Task ConcurrentReplacement_SameBase_OnlyOneSucceedsOther409()
    {
        var c = await Client();
        var first = Valid();
        (await Confirm(c, first, null)).EnsureSuccessStatusCode();
        var a = TestLicenseSigner.Issue(Now.AddDays(70), [_f.TestImmId], jti: "a");
        var b = TestLicenseSigner.Issue(Now.AddDays(80), [_f.TestImmId], jti: "b");
        var results = await Task.WhenAll(Confirm(c, a, Sha(first)), Confirm(c, b, Sha(first)));
        results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
    }

    [Fact]
    public async Task ConcurrentFirstUpload_NullBase_OnlyOneInsertOther409()
    {
        var c = await Client();
        var results = await Task.WhenAll(
            Confirm(c, TestLicenseSigner.Issue(Now.AddDays(70), [_f.TestImmId], jti: "a"), null),
            Confirm(c, TestLicenseSigner.Issue(Now.AddDays(80), [_f.TestImmId], jti: "b"), null));
        results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        using var scope = _f.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ControlDbContext>().ConnectorLicenses.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task CandidateExpiresWhileWaitingForMutex_IsRejected()
    {
        var token = TestLicenseSigner.Issue(Now.AddMinutes(5), [_f.TestImmId]);
        await using var blocker = new NpgsqlConnection(_f.Services.CreateScope().ServiceProvider
            .GetRequiredService<ControlDbContext>().Database.GetConnectionString());
        await blocker.OpenAsync();
        await using var tx = await blocker.BeginTransactionAsync();
        await new NpgsqlCommand("""SELECT 1 FROM "InstallationSettings" WHERE "Id" = 1 FOR UPDATE""", blocker, tx).ExecuteNonQueryAsync();

        var confirm = Confirm(await Client(), token, null);
        await Task.Delay(500);
        confirm.IsCompleted.Should().BeFalse("PUT ждёт mutex");
        _f.Time.Advance(TimeSpan.FromMinutes(10));             // кандидат истёк во время ожидания
        await tx.CommitAsync();

        (await confirm).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StoredToken()).Should().BeNull();
    }

    [Fact]
    public async Task OversizedFile_Returns400()
    {
        var big = new string('a', LicensingConstants.MaxUploadBytes + 1);
        (await (await Client()).PostAsync("/api/settings/licensing/usr-modbus/preview", Form(big))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await Confirm(await Client(), big, null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task NoFile_Returns400() =>
        (await (await Client()).PostAsync("/api/settings/licensing/usr-modbus/preview", new MultipartFormDataContent()))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

    [Theory]
    [InlineData("adjuster")]
    [InlineData("observer")]
    [InlineData("operator")]
    [InlineData("shiftlead")]
    public async Task NonManagerRoles_Forbidden(string user)
    {
        var c = await Client(user);
        (await c.GetAsync("/api/settings/licensing")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await c.PostAsync("/api/settings/licensing/usr-modbus/preview", Form(Valid()))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Confirm(c, Valid(), null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_ComputesUnlicensedAndInactiveSets()
    {
        // TestImmId нужен ТПА с шаблоном usr-modbus: создать свежий через API c шаблоном ConnectorType=usr-modbus.
        var c = await Client();
        var usrImm = await _f.CreateUsrModbusImmAsync();
        var ghost = Guid.NewGuid();
        (await Confirm(c, TestLicenseSigner.Issue(Now.AddDays(10), [ghost]), null)).EnsureSuccessStatusCode();

        var s = await State(c);
        s.GetProperty("state").GetString().Should().Be("Valid");
        s.GetProperty("claims").GetProperty("maxImms").GetInt32().Should().Be(1);
        s.GetProperty("unlicensedImms").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).Should().Contain(usrImm);
        s.GetProperty("inactiveLicensedImmIds").EnumerateArray().Select(e => e.GetGuid()).Should().Contain(ghost);
        s.GetProperty("expiringSoon").GetBoolean().Should().BeTrue();
        s.GetProperty("daysRemaining").GetInt32().Should().Be(10);
    }

    [Fact]
    public async Task Preview_DiffNames_IncludeArchivedAndNonUsrModbusImms()
    {
        // Спека 9.1: в отличиях — названия всех известных ТПА, а не только активных usr-modbus.
        var c = await Client();
        var archived = await _f.CreateUsrModbusImmAsync();
        string archivedName, otherName;
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var imm = await db.Imms.SingleAsync(i => i.Id == archived);
            imm.IsActive = false;
            await db.SaveChangesAsync();
            archivedName = imm.Name;
            otherName = (await db.Imms.SingleAsync(i => i.Id == _f.TestImmId)).Name;   // шаблон не usr-modbus
        }
        var current = TestLicenseSigner.Issue(Now.AddDays(30), [archived]);
        (await Confirm(c, current, null)).EnsureSuccessStatusCode();

        var p = await Preview(c, TestLicenseSigner.Issue(Now.AddDays(30), [_f.TestImmId], jti: "lic-names"));
        var diff = p.GetProperty("diff");
        diff.GetProperty("removedImms").EnumerateArray().Single().GetProperty("name").GetString().Should().Be(archivedName);
        diff.GetProperty("addedImms").EnumerateArray().Single().GetProperty("name").GetString().Should().Be(otherName);
    }

    [Fact]
    public async Task LateControlConnectionWithOriginalImmIds_AcceptsExistingJwt()
    {
        var c = await Client();
        var originalId = Guid.NewGuid();                        // GUID, на который JWT выпущен в Source=file
        var jwt = TestLicenseSigner.Issue(Now.AddDays(100), [originalId]);
        await _f.CreateUsrModbusImmAsync(originalId);           // ТПА создаётся с исходным ID (UC-12)
        (await Confirm(c, jwt, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var s = await State(c);
        s.GetProperty("unlicensedImms").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).Should().NotContain(originalId);
    }

    [Fact]
    public async Task BlockedLicense_DoesNotRestrictApplicationData()
    {
        var c = await Client();
        (await c.GetAsync("/api/imm")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await c.GetAsync("/api/tasks")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await c.GetAsync($"/api/imm/{_f.TestImmId}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ---------- CONN-07: три типа коннекторов ----------

    [Fact]
    public async Task Get_ReturnsAllTypesInOrder_WhenNothingUploaded()
    {
        var r = await (await Client()).GetFromJsonAsync<JsonElement>("/api/settings/licensing");
        var connectors = r.GetProperty("connectors").EnumerateArray().ToList();
        connectors.Select(e => e.GetProperty("connectorType").GetString())
            .Should().Equal("usr-modbus", "kemro-opc", "opc-ua");
        foreach (var e in connectors)
        {
            e.GetProperty("state").GetString().Should().Be("Blocked");
            e.GetProperty("reason").GetString().Should().Be("Missing");
            e.TryGetProperty("installationId", out _).Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("usr-modbus")]
    [InlineData("kemro-opc")]
    [InlineData("opc-ua")]
    public async Task ConfirmValid_StoresOnlyOwnType(string type)
    {
        var c = await Client();
        var imm = await _f.CreateConnectorImmAsync(type);
        var token = TestLicenseSigner.Issue(Now.AddDays(60), [imm], connectorType: type);

        var r = await Confirm(c, token, null, type);

        r.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("connectorType").GetString().Should().Be(type);
        body.GetProperty("state").GetString().Should().Be("Valid");
        (await StoredToken(type)).Should().Be(token);
        foreach (var other in new[] { "usr-modbus", "kemro-opc", "opc-ua" }.Where(t => t != type))
            (await State(c, other)).GetProperty("reason").GetString().Should().Be("Missing");
    }

    [Theory]
    [InlineData("usr-modbus")]
    [InlineData("kemro-opc")]
    [InlineData("opc-ua")]
    public async Task PendingConfiguration_LicenseBeforeImm(string type)
    {
        // UC-3: лицензия на ID, для которого ТПА ещё не заведён.
        var future = Guid.NewGuid();
        var r = await Confirm(await Client(), TestLicenseSigner.Issue(Now.AddDays(60), [future], connectorType: type), null, type);

        r.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("inactiveLicensedImmIds").EnumerateArray().Select(e => e.GetGuid()).Should().Contain(future);
    }

    [Theory]
    [InlineData("usr-modbus", "kemro-opc", "Лицензия для коннектора «KEBA», ожидается «USR-Modbus».")]
    [InlineData("opc-ua", "usr-modbus", "Лицензия для коннектора «USR-Modbus», ожидается «OPC UA».")]
    public async Task ForeignTypeFile_IsInvalid_WithBothNames_AndNoDiff(string type, string licenseType, string reason)
    {
        var c = await Client();
        var imm = await _f.CreateConnectorImmAsync(type);
        var token = TestLicenseSigner.Issue(Now.AddDays(60), [Guid.NewGuid(), imm], connectorType: licenseType);

        var p = await Preview(c, token, type);

        p.GetProperty("status").GetString().Should().Be("Invalid");
        p.GetProperty("reason").GetString().Should().Be(reason);
        p.GetProperty("diff").ValueKind.Should().Be(JsonValueKind.Null);
        p.GetProperty("claims").ValueKind.Should().Be(JsonValueKind.Object);
        p.GetProperty("unlicensedImms").GetArrayLength().Should().Be(0);
        p.GetProperty("unlicensedImmCount").ValueKind.Should().Be(JsonValueKind.Null);
        p.GetProperty("inactiveLicensedImmIds").GetArrayLength().Should().Be(0);

        var r = await Confirm(c, token, null, type);
        r.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString().Should().Contain(reason);
        (await StoredToken(type)).Should().BeNull();
    }

    [Fact]
    public async Task KeyOfAnotherType_IsInvalid_WithoutClaims()
    {
        var token = TestLicenseSigner.Issue(Now.AddDays(60), [_f.TestImmId], connectorType: "kemro-opc", keyType: "usr-modbus");
        var p = await Preview(await Client(), token, "kemro-opc");
        p.GetProperty("status").GetString().Should().Be("Invalid");
        p.GetProperty("claims").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("modbus")]
    [InlineData("KEMRO-OPC")]
    public async Task UnknownType_Returns404(string type)
    {
        var admin = await Client();
        (await admin.PostAsync($"/api/settings/licensing/{type}/preview", Form(Valid()))).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        (await Confirm(admin, Valid(), null, type)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var observer = await Client("observer");
        (await observer.PostAsync($"/api/settings/licensing/{type}/preview", Form(Valid()))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await Confirm(observer, Valid(), null, type)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ConcurrentConfirm_DifferentTypes_BothSucceed()
    {
        var c = await Client();
        var results = await Task.WhenAll(
            Confirm(c, TestLicenseSigner.Issue(Now.AddDays(70), [_f.TestImmId], connectorType: "kemro-opc"), null, "kemro-opc"),
            Confirm(c, TestLicenseSigner.Issue(Now.AddDays(70), [_f.TestImmId], connectorType: "opc-ua"), null, "opc-ua"));

        results.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
        using var scope = _f.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ControlDbContext>().ConnectorLicenses.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task ImmMovedToAnotherType_ShownInBothBlocks()
    {
        var c = await Client();
        var moved = await _f.CreateConnectorImmAsync("kemro-opc");
        var opcImm = await _f.CreateConnectorImmAsync("opc-ua");
        (await Confirm(c, TestLicenseSigner.Issue(Now.AddDays(60), [moved], connectorType: "kemro-opc"), null, "kemro-opc"))
            .EnsureSuccessStatusCode();
        (await Confirm(c, TestLicenseSigner.Issue(Now.AddDays(60), [opcImm], connectorType: "opc-ua"), null, "opc-ua"))
            .EnsureSuccessStatusCode();

        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var imm = await db.Imms.SingleAsync(i => i.Id == moved);
            imm.TemplateId = (await db.Imms.SingleAsync(i => i.Id == opcImm)).TemplateId;
            await db.SaveChangesAsync();
        }

        (await State(c, "kemro-opc")).GetProperty("inactiveLicensedImmIds").EnumerateArray()
            .Select(e => e.GetGuid()).Should().Contain(moved);
        Ids(await State(c, "opc-ua"), "unlicensedImms").Should().Contain(moved);
    }
}
