using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Control.Core.DTOs.MobileDevices;
using Control.Core.Enums;
using Control.Core.MobileDevices;
using Control.Tests.Integration.Infrastructure;
using Control.Tests.Integration.Notifications;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

/// <summary>BL-86: управление мобильными устройствами руководителем.</summary>
[Collection("Integration")]
public class MobileDevicesApiTests : IClassFixture<IntegrationTestFactory>
{
    private const string Url = "/api/mobile-devices";
    private const string ProbeUrl = "/api/notifications/poll";

    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly IntegrationTestFactory _factory;

    public MobileDevicesApiTests(IntegrationTestFactory factory) => _factory = factory;

    /// <summary>Руководитель; FullName совпадает с логином.</summary>
    private async Task<(string Name, HttpClient Client)> ManagerAsync()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Manager);
        var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        me.GetProperty("id").GetString().Should().Be(userId);
        return (me.GetProperty("fullName").GetString()!, client);
    }

    /// <summary>Вход с нового устройства: запись Pending.</summary>
    private async Task<(MobileUser User, string Key, Guid Id)> NewDeviceAsync()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        (await _factory.CreateClient().MobileLoginAsync(key, user)).EnsureSuccessStatusCode();
        return (user, key, (await _factory.FindDeviceAsync(key))!.Id);
    }

    private static async Task<MobileDeviceDto> ItemAsync(HttpClient manager, Guid id) =>
        (await manager.GetFromJsonAsync<List<MobileDeviceDto>>(Url, Json))!.Single(d => d.Id == id);

    private static async Task<int> PendingCountAsync(HttpClient manager) =>
        (await manager.GetFromJsonAsync<MobileDevicesPendingCountDto>($"{Url}/pending-count"))!.Count;

    private static async Task<HttpStatusCode> ApproveAsync(HttpClient manager, Guid id) =>
        (await manager.PostAsync($"{Url}/{id}/approve", null)).StatusCode;

    private static async Task<HttpStatusCode> BlockAsync(HttpClient manager, Guid id) =>
        (await manager.PostAsync($"{Url}/{id}/block", null)).StatusCode;

    private static async Task<HttpStatusCode> NoteAsync(HttpClient manager, Guid id, string? note) =>
        (await manager.PutAsJsonAsync($"{Url}/{id}/note", new { note })).StatusCode;

    private static async Task<HttpStatusCode> DeleteAsync(HttpClient manager, Guid id) =>
        (await manager.DeleteAsync($"{Url}/{id}")).StatusCode;

    private async Task<JsonElement> LoginJsonAsync(string key, MobileUser user)
    {
        var response = await _factory.CreateClient().MobileLoginAsync(key, user);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<string> TokenAsync(string key)
    {
        var response = await _factory.CreateClient().MobileTokenAsync(key);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
    }

    private async Task<HttpStatusCode> ProbeAsync(string token)
    {
        var client = _factory.CreateClient();
        AuthHelper.SetBearerToken(client, token);
        return (await client.GetAsync(ProbeUrl)).StatusCode;
    }

    private async Task<HttpStatusCode> TokenStatusAsync(string key) =>
        (await _factory.CreateClient().MobileTokenAsync(key)).StatusCode;

    [Fact]
    public async Task Login_approve_and_work()
    {
        var (managerName, manager) = await ManagerAsync();
        var before = await PendingCountAsync(manager);

        var (user, key, id) = await NewDeviceAsync();

        var pending = await ItemAsync(manager, id);
        pending.Status.Should().Be(MobileDeviceStatus.Pending);
        pending.Name.Should().Be("Планшет 1");
        pending.Model.Should().Be("Samsung Galaxy Tab A8");
        pending.OsVersion.Should().Be("14");
        pending.AppVersion.Should().Be("1.0.0");
        pending.Note.Should().BeEmpty();
        pending.RequestedBy.Should().Be("Мобильный Сотрудник");
        pending.LastUser.Should().Be("Мобильный Сотрудник");
        pending.IsSignedIn.Should().BeTrue();
        pending.StatusChangedBy.Should().BeNull();
        pending.StatusChangedAt.Should().BeNull();
        (await PendingCountAsync(manager)).Should().Be(before + 1);

        (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await ProbeAsync(await TokenAsync(key))).Should().Be(HttpStatusCode.OK);
        var approved = await ItemAsync(manager, id);
        approved.Status.Should().Be(MobileDeviceStatus.Approved);
        approved.StatusChangedBy.Should().Be(managerName);
        approved.StatusChangedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        (await PendingCountAsync(manager)).Should().Be(before);
    }

    [Fact]
    public async Task List_is_ordered_by_last_seen_descending()
    {
        var (_, manager) = await ManagerAsync();
        var first = await NewDeviceAsync();
        var second = await NewDeviceAsync();

        var list = await manager.GetFromJsonAsync<List<MobileDeviceDto>>(Url, Json);

        list!.Select(d => d.LastSeenAt).Should().BeInDescendingOrder();
        list!.FindIndex(d => d.Id == second.Id).Should().BeLessThan(list.FindIndex(d => d.Id == first.Id));
    }

    [Fact]
    public async Task Approval_after_logout_applies_to_next_login()
    {
        var (_, manager) = await ManagerAsync();
        var (user, key, id) = await NewDeviceAsync();
        (await _factory.CreateClient().MobileLogoutAsync(key)).EnsureSuccessStatusCode();

        (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await ItemAsync(manager, id)).IsSignedIn.Should().BeFalse();
        (await LoginJsonAsync(key, user)).GetProperty("status").GetString().Should().Be("Approved");
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("block")]
    public async Task Repeated_action_keeps_first_author_and_time(string action)
    {
        var (firstName, first) = await ManagerAsync();
        var (_, second) = await ManagerAsync();
        var (_, _, id) = await NewDeviceAsync();
        Func<HttpClient, Task<HttpStatusCode>> act = action == "approve"
            ? c => ApproveAsync(c, id)
            : c => BlockAsync(c, id);
        (await act(first)).Should().Be(HttpStatusCode.NoContent);
        var changedAt = (await ItemAsync(first, id)).StatusChangedAt;

        (await act(second)).Should().Be(HttpStatusCode.NoContent);

        var item = await ItemAsync(first, id);
        item.StatusChangedBy.Should().Be(firstName);
        item.StatusChangedAt.Should().Be(changedAt);
    }

    [Fact]
    public async Task Block_ends_session_immediately()
    {
        var (_, manager) = await ManagerAsync();
        var (_, key, id) = await NewDeviceAsync();
        (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);
        var token = await TokenAsync(key);
        (await ProbeAsync(token)).Should().Be(HttpStatusCode.OK);

        (await BlockAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.Unauthorized);
        var item = await ItemAsync(manager, id);
        item.Status.Should().Be(MobileDeviceStatus.Blocked);
        item.IsSignedIn.Should().BeFalse();
        item.LastUser.Should().Be("Мобильный Сотрудник");
    }

    [Fact]
    public async Task Pending_device_can_be_blocked()
    {
        var (_, manager) = await ManagerAsync();
        var (_, _, id) = await NewDeviceAsync();

        (await BlockAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await ItemAsync(manager, id)).Status.Should().Be(MobileDeviceStatus.Blocked);
    }

    [Fact]
    public async Task Unblocked_device_requires_new_login()
    {
        var (_, manager) = await ManagerAsync();
        var (user, key, id) = await NewDeviceAsync();
        (await BlockAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await TokenStatusAsync(key)).Should().Be(HttpStatusCode.Unauthorized);
        (await LoginJsonAsync(key, user)).GetProperty("status").GetString().Should().Be("Approved");
    }

    [Theory]
    [InlineData(MobileDeviceStatus.Pending)]
    [InlineData(MobileDeviceStatus.Approved)]
    [InlineData(MobileDeviceStatus.Blocked)]
    public async Task Delete_removes_device_and_next_login_starts_over(MobileDeviceStatus status)
    {
        var (_, manager) = await ManagerAsync();
        var (user, key, id) = await NewDeviceAsync();
        if (status == MobileDeviceStatus.Approved)
            (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);
        if (status == MobileDeviceStatus.Blocked)
            (await BlockAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await DeleteAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await TokenStatusAsync(key)).Should().Be(HttpStatusCode.Unauthorized);
        (await LoginJsonAsync(key, user)).GetProperty("status").GetString().Should().Be("Pending");
        (await _factory.FindDeviceAsync(key))!.Id.Should().NotBe(id);
    }

    [Fact]
    public async Task Deleted_device_token_stops_working()
    {
        var (_, manager) = await ManagerAsync();
        var (_, key, id) = await NewDeviceAsync();
        (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);
        var token = await TokenAsync(key);

        (await DeleteAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(MobileDeviceStatus.Pending)]
    [InlineData(MobileDeviceStatus.Approved)]
    [InlineData(MobileDeviceStatus.Blocked)]
    public async Task Note_is_saved_in_any_status_without_touching_status_author(MobileDeviceStatus status)
    {
        var (managerName, manager) = await ManagerAsync();
        var (_, _, id) = await NewDeviceAsync();
        if (status == MobileDeviceStatus.Approved)
            (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);
        if (status == MobileDeviceStatus.Blocked)
            (await BlockAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);
        var before = await ItemAsync(manager, id);
        var (_, other) = await ManagerAsync();

        (await NoteAsync(other, id, " инв. 1042 ")).Should().Be(HttpStatusCode.NoContent);

        var after = await ItemAsync(manager, id);
        after.Note.Should().Be("инв. 1042");
        after.Status.Should().Be(status);
        after.StatusChangedBy.Should().Be(before.StatusChangedBy);
        after.StatusChangedAt.Should().Be(before.StatusChangedAt);
        if (status != MobileDeviceStatus.Pending)
            after.StatusChangedBy.Should().Be(managerName);
    }

    [Fact]
    public async Task Note_survives_actions_and_login_and_is_not_sent_to_app()
    {
        const string note = "инв. 7781";
        var (_, manager) = await ManagerAsync();
        var (user, key, id) = await NewDeviceAsync();
        (await NoteAsync(manager, id, note)).Should().Be(HttpStatusCode.NoContent);

        (await BlockAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);
        (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NoContent);
        var login = await LoginJsonAsync(key, user);
        var token = await (await _factory.CreateClient().MobileTokenAsync(key)).Content.ReadAsStringAsync();

        (await ItemAsync(manager, id)).Note.Should().Be(note);
        login.TryGetProperty("note", out _).Should().BeFalse();
        login.GetRawText().Should().NotContain("7781");
        token.Should().NotContain("\"note\"").And.NotContain("7781");
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task Empty_note_clears_it(string? value)
    {
        var (_, manager) = await ManagerAsync();
        var (_, _, id) = await NewDeviceAsync();
        (await NoteAsync(manager, id, "старое")).Should().Be(HttpStatusCode.NoContent);

        (await NoteAsync(manager, id, value)).Should().Be(HttpStatusCode.NoContent);

        (await ItemAsync(manager, id)).Note.Should().BeEmpty();
    }

    [Fact]
    public async Task Note_length_is_limited()
    {
        var (_, manager) = await ManagerAsync();
        var (_, _, id) = await NewDeviceAsync();
        var max = new string('a', 200);

        (await NoteAsync(manager, id, max)).Should().Be(HttpStatusCode.NoContent);
        (await NoteAsync(manager, id, max + "b")).Should().Be(HttpStatusCode.BadRequest);

        (await ItemAsync(manager, id)).Note.Should().Be(max);
    }

    [Fact]
    public async Task Unknown_device_is_not_found()
    {
        var (_, manager) = await ManagerAsync();
        var id = Guid.NewGuid();

        (await ApproveAsync(manager, id)).Should().Be(HttpStatusCode.NotFound);
        (await BlockAsync(manager, id)).Should().Be(HttpStatusCode.NotFound);
        (await NoteAsync(manager, id, "x")).Should().Be(HttpStatusCode.NotFound);
        (await DeleteAsync(manager, id)).Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_exposes_only_contract_fields()
    {
        var (_, manager) = await ManagerAsync();
        var (_, key, id) = await NewDeviceAsync();

        var raw = await manager.GetStringAsync(Url);

        var item = JsonDocument.Parse(raw).RootElement.EnumerateArray()
            .Single(e => e.GetProperty("id").GetGuid() == id);
        item.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "id", "name", "model", "osVersion", "appVersion", "note", "status", "requestedBy", "createdAt",
            "statusChangedBy", "statusChangedAt", "lastUser", "signedInAt", "isSignedIn", "lastSeenAt");
        item.GetProperty("status").GetString().Should().Be("Pending");
        var sessionId = (await _factory.FindDeviceAsync(key))!.SessionId!.Value.ToString();
        raw.ToLowerInvariant().Should().NotContain("keyhash").And.NotContain("sessionid")
            .And.NotContain(MobileDeviceKey.Hash(key).ToLowerInvariant()).And.NotContain(sessionId);
    }
}
