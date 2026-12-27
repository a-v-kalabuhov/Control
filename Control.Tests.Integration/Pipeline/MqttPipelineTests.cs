using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Constants;
using Control.Core.DTOs.Downtime;
using Control.Core.DTOs.Imm;
using Control.Core.DTOs.Mqtt;
using Control.Core.Entities;
using Control.Infrastructure.Behaviors;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Pipeline;

/// <summary>
/// Интеграционные тесты всего pipeline обработки MQTT-сообщений.
/// Каждый тест создаёт отдельный ТПА (свой ImmId), чтобы записи
/// в Telemetry и ImmStatusHistory не пересекались между тестами.
/// Тест запускает MessageProcessingPipeline напрямую — без MQTT-брокера.
/// </summary>
[Collection("Integration")]
public class MqttPipelineTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;

    public MqttPipelineTests(IntegrationTestFactory factory)
    {
        _factory = factory;
    }

    // =========================================================================
    // Телеметрия
    // =========================================================================

    /// <summary>
    /// Корректное MQTT-сообщение должно создать одну строку в таблице Telemetry
    /// с правильными ImmId, ParameterName и ValueNumeric.
    /// Это «happy path» — проверяет весь путь от сырого JSON до записи в БД.
    /// </summary>
    [Fact]
    public async Task ValidMessage_WritesTelemetryRowToDatabase()
    {
        var immId = await _factory.CreateFreshImmAsync();

        await RunPipelineAsync(BuildContext(immId, temp: "25.5"));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        var row = await db.Telemetry
            .AsNoTracking()
            .Include(r => r.Stream)
            .SingleAsync(r => r.Stream.ImmId == immId && r.Stream.ParameterName == "temp");

        row.Stream.ParameterName.Should().Be("temp");
        row.ValueNumeric.Should().Be(25.5m);
        row.ValueText.Should().BeNull();
    }

    /// <summary>CONN-04, UC-10: Control не проверяет JWT на входящей телеметрии — сторонний коннектор легитимен.</summary>
    [Fact]
    public async Task ThirdPartyTelemetry_WithoutUsrModbusLicense_IsAccepted()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            db.ConnectorLicenses.RemoveRange(db.ConnectorLicenses);
            await db.SaveChangesAsync();
        }
        var immId = await _factory.CreateFreshImmAsync();

        await RunPipelineAsync(BuildContext(immId, temp: "42.0"));

        using var check = _factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<ControlDbContext>().Telemetry
            .AnyAsync(r => r.Stream.ImmId == immId)).Should().BeTrue();
    }

    /// <summary>
    /// После обработки второго сообщения от того же ТПА в Telemetry должно быть
    /// ровно две строки — pipeline не пропускает и не дедуплицирует сообщения.
    /// </summary>
    [Fact]
    public async Task TwoMessages_WritesTwoTelemetryRows()
    {
        var immId = await _factory.CreateFreshImmAsync();

        await RunPipelineAsync(BuildContext(immId, temp: "20.0", timestampUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).UtcDateTime));
        await RunPipelineAsync(BuildContext(immId, temp: "21.0", timestampUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_001).UtcDateTime));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        var count = await db.Telemetry
            .AsNoTracking()
            .CountAsync(r => r.Stream.ImmId == immId && r.Stream.ParameterName == "temp");

        count.Should().Be(2);
    }

    // =========================================================================
    // Циклы
    // =========================================================================

    /// <summary>
    /// Полный цикл жизни ImmCycle через реальный pipeline: открытие по currentCycle,
    /// закрытие по lastCycle, дедупликация повторной публикации того же lastCycle.
    /// </summary>
    [Fact]
    public async Task FullCycle_OpenCloseDedup_ProducesSingleRow()
    {
        var immId = await _factory.CreateFreshImmAsync();

        var t0 = new DateTime(2026, 8, 9, 12, 0, 0, DateTimeKind.Utc);
        var injectionStart = t0.AddMilliseconds(800);
        var endTime = t0.AddSeconds(12);

        // 1. Открытие цикла
        await RunPipelineAsync(BuildCycleContext(
            immId,
            timestampUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).UtcDateTime,
            currentCycleJson: $$$"""
                {
                    "number": 1,
                    "startTime": "{{{t0:O}}}",
                    "injectionStartTime": "{{{injectionStart:O}}}",
                    "cushion": null
                }
                """,
            lastCycleJson: "null"));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var rows = await db.ImmCycles.AsNoTracking().Where(c => c.ImmId == immId).ToListAsync();

            rows.Should().ContainSingle();
            rows[0].EndTime.Should().BeNull();
            rows[0].CycleNumber.Should().Be(1);
            rows[0].StartTime.Should().Be(t0);
        }

        // 2. Закрытие цикла
        await RunPipelineAsync(BuildCycleContext(
            immId,
            timestampUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_001).UtcDateTime,
            currentCycleJson: "null",
            lastCycleJson: $$$"""
                {
                    "number": 1,
                    "startTime": "{{{t0:O}}}",
                    "endTime": "{{{endTime:O}}}",
                    "injectionStartTime": "{{{injectionStart:O}}}",
                    "cushion": 5.1
                }
                """));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var rows = await db.ImmCycles.AsNoTracking().Where(c => c.ImmId == immId).ToListAsync();

            rows.Should().ContainSingle();
            rows[0].EndTime.Should().Be(endTime);
            rows[0].DurationSeconds.Should().Be(12);
            rows[0].Cushion.Should().Be(5.1m);
        }

        // 3. Повторная публикация того же lastCycle — дедупликация
        await RunPipelineAsync(BuildCycleContext(
            immId,
            timestampUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_002).UtcDateTime,
            currentCycleJson: "null",
            lastCycleJson: $$$"""
                {
                    "number": 1,
                    "startTime": "{{{t0:O}}}",
                    "endTime": "{{{endTime:O}}}",
                    "injectionStartTime": "{{{injectionStart:O}}}",
                    "cushion": 5.1
                }
                """));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var rows = await db.ImmCycles.AsNoTracking().Where(c => c.ImmId == immId).ToListAsync();

            rows.Should().ContainSingle("повторная публикация lastCycle не должна создавать дубликат");
        }
    }

    // =========================================================================
    // Статус ТПА
    // =========================================================================

    /// <summary>
    /// Первое сообщение с mode="auto" должно создать открытую запись
    /// в ImmStatusHistory со статусом "Auto" и EndedAt = null.
    /// </summary>
    [Fact]
    public async Task ValidMessage_CreatesImmStatusHistoryRecord()
    {
        var immId = await _factory.CreateFreshImmAsync();

        await RunPipelineAsync(BuildContext(immId, mode: "auto"));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        var record = await db.ImmStatusHistory
            .AsNoTracking()
            .SingleAsync(h => h.ImmId == immId);

        record.Status.Should().Be("Auto");
        record.EndedAt.Should().BeNull("запись открыта — статус ещё активен");
    }

    /// <summary>
    /// При смене режима с "auto" на "manual" предыдущая запись ImmStatusHistory
    /// должна быть закрыта (EndedAt != null), а новая — открыта со статусом "Manual".
    /// </summary>
    [Fact]
    public async Task StatusTransition_AutoToManual_ClosesOldAndOpensNew()
    {
        var immId = await _factory.CreateFreshImmAsync();

        await RunPipelineAsync(BuildContext(immId, mode: "auto", timestampUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).UtcDateTime));
        await RunPipelineAsync(BuildContext(immId, mode: "manual", timestampUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_001).UtcDateTime));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        var records = await db.ImmStatusHistory
            .AsNoTracking()
            .Where(h => h.ImmId == immId)
            .ToListAsync();

        records.Should().HaveCount(2);
        records.Should().ContainSingle(r => r.Status == "Auto"   && r.EndedAt != null,
            "запись Auto должна быть закрыта");
        records.Should().ContainSingle(r => r.Status == "Manual" && r.EndedAt == null,
            "запись Manual должна быть открыта");
    }

    // =========================================================================
    // Некорректные сообщения
    // =========================================================================

    /// <summary>
    /// Сообщение с неверным форматом топика (не-GUID в сегменте deviceId) должно быть
    /// отброшено на этапе декодирования — количество записей в Telemetry и ImmStatusHistory
    /// не должно увеличиться.
    /// </summary>
    [Fact]
    public async Task InvalidTopicFormat_WritesNothingToDatabase()
    {
        // Снимаем счётчики до запуска — другие тесты уже могли добавить строки
        using var before = _factory.Services.CreateScope();
        var beforeDb = before.ServiceProvider.GetRequiredService<ControlDbContext>();
        var telemetryBefore   = await beforeDb.Telemetry.AsNoTracking().CountAsync();
        var statusHistBefore  = await beforeDb.ImmStatusHistory.AsNoTracking().CountAsync();

        var context = new MqttProcessingContext(
            Guid.NewGuid(),
            Topic:   "control/imm/not-a-guid/telemetry",
            Payload: """{"timestamp": 1700000000, "mode": "auto", "sensors": {"temp": "25.5"}}""",
            Data: null, Device: null, Template: null);

        await RunPipelineAsync(context);

        using var after = _factory.Services.CreateScope();
        var afterDb = after.ServiceProvider.GetRequiredService<ControlDbContext>();

        (await afterDb.Telemetry.AsNoTracking().CountAsync())
            .Should().Be(telemetryBefore, "невалидный топик не должен добавлять строки в Telemetry");
        (await afterDb.ImmStatusHistory.AsNoTracking().CountAsync())
            .Should().Be(statusHistBefore, "невалидный топик не должен добавлять записи статусов");
    }

    /// <summary>
    /// Сообщение с валидным топиком, но несуществующим deviceId должно быть
    /// отброшено — ни одной записи в БД создано не будет.
    /// </summary>
    [Fact]
    public async Task UnknownDevice_WritesNothingToDatabase()
    {
        var unknownId = Guid.NewGuid(); // не добавляли в БД

        await RunPipelineAsync(BuildContext(unknownId));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        (await db.Telemetry.AsNoTracking()
            .AnyAsync(r => r.Stream.ImmId == unknownId)).Should().BeFalse();
    }

    // =========================================================================
    // Прерванный цикл → простой (ADR-0042)
    // =========================================================================

    /// <summary>
    /// ТПА встал с сомкнутой формой: сообщение с alarm и прерванным циклом сразу, без воркера,
    /// открывает простой с начала цикла; причину назначают в журнале; возврат в Auto закрывает
    /// простой до учёта первого же цикла, и его выпуск не теряется.
    /// </summary>
    [Fact]
    public async Task InterruptedCycle_OpensDowntimeImmediately_AndResumeClosesItBeforeOutput()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var now = DateTime.UtcNow;
        var cycleStart = now.AddMinutes(-16);
        var alarmAt = now.AddSeconds(-40);
        Guid taskId, reasonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var task = new ShiftTask
            {
                ImmId = immId, MoldId = _factory.TestMoldId, ProductId = _factory.TestProductId, Cavities = 1,
                PlanQuantity = 100, Status = Control.Core.Enums.TaskStatus.InProgress,
                SetupStartedAt = now.AddHours(-2), StartedAt = now.AddHours(-1)
            };
            var reason = new DowntimeReason { Name = $"Авария {Guid.NewGuid():N}", Type = "Emergency" };
            db.AddRange(task, reason);
            await db.SaveChangesAsync();
            (taskId, reasonId) = (task.Id, reason.Id);
        }

        static string Cycle(int number, DateTime start, DateTime? end = null) =>
            $"{{\"number\": {number}, \"startTime\": \"{start:O}\", \"injectionStartTime\": \"{start.AddSeconds(1):O}\", " +
            (end is { } e ? $"\"endTime\": \"{e:O}\", " : "") + "\"cushion\": null}";

        await RunPipelineAsync(BuildCycleContext(immId, Cycle(7, cycleStart), "null", "auto", cycleStart.AddSeconds(1)));
        await RunPipelineAsync(BuildCycleContext(immId, "null", Cycle(7, cycleStart, alarmAt), "alarm", alarmAt));

        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);

        var journal = await client.GetFromJsonAsync<List<EventDto>>($"/api/downtime/events?immId={immId}");
        var downtime = journal!.Should().ContainSingle().Subject;
        downtime.StartTime.Should().BeCloseTo(cycleStart, TimeSpan.FromMilliseconds(1));
        downtime.EndTime.Should().BeNull();
        downtime.IsAuto.Should().BeTrue();
        downtime.TaskId.Should().Be(taskId);
        downtime.ReasonId.Should().BeNull();
        (await GetEffectiveStatusAsync(client, immId)).Should().Be(EffectiveStatus.Downtime);

        (await client.PatchAsJsonAsync($"/api/downtime/events/{downtime.Id}", new { reasonId })).EnsureSuccessStatusCode();

        // Возобновление: новый цикл подтверждён, затем сразу закрыт — воркер между ними не запускался.
        var resumedAt = now.AddSeconds(-10);
        await RunPipelineAsync(BuildCycleContext(immId, Cycle(1, resumedAt.AddSeconds(-1)), Cycle(7, cycleStart, alarmAt), "auto", resumedAt));
        await RunPipelineAsync(BuildCycleContext(immId, "null", Cycle(1, resumedAt.AddSeconds(-1), now.AddSeconds(-8)), "auto", now.AddSeconds(-8)));

        journal = await client.GetFromJsonAsync<List<EventDto>>($"/api/downtime/events?immId={immId}");
        downtime = journal!.Should().ContainSingle().Subject;
        downtime.EndTime.Should().BeCloseTo(resumedAt, TimeSpan.FromMilliseconds(1));
        downtime.ReasonId.Should().Be(reasonId);
        (await GetEffectiveStatusAsync(client, immId)).Should().Be(EffectiveStatus.Production);

        using var check = _factory.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<ControlDbContext>();
        (await checkDb.ShiftTasks.AsNoTracking().SingleAsync(t => t.Id == taskId)).ActualQuantity.Should().Be(1);
    }

    private static async Task<string?> GetEffectiveStatusAsync(HttpClient client, Guid immId) =>
        (await client.GetFromJsonAsync<List<ImmDto>>("/api/imm"))!.Single(i => i.Id == immId).EffectiveStatus;

    // =========================================================================
    // Вспомогательные методы
    // =========================================================================

    private async Task RunPipelineAsync(MqttProcessingContext context)
    {
        using var scope = _factory.Services.CreateScope();
        var pipeline = scope.ServiceProvider.GetRequiredService<MessageProcessingPipeline>();
        await pipeline.ProcessAsync(context, CancellationToken.None);
    }

    private static MqttProcessingContext BuildContext(
        Guid immId,
        string temp = "25.5",
        string mode = "auto",
        DateTime? timestampUtc = null)
    {
        var timestamp = (timestampUtc ?? DateTime.UtcNow).ToString("O");
        var payload   = $$$"""
            {
                "timestamp": "{{{timestamp}}}",
                "mode": "{{{mode}}}",
                "sensors": {
                    "temp": {"value": "{{{temp}}}", "error": false},
                    "cycleCounter": {"value": "0", "error": false}
                },
                "currentCycle": null,
                "lastCycle": null
            }
            """;

        return new MqttProcessingContext(
            Guid.NewGuid(),
            Topic:   $"control/imm/{immId}/telemetry",
            Payload: payload,
            Data: null, Device: null, Template: null);
    }

    /// <summary>
    /// Как <see cref="BuildContext"/>, но с явными блоками currentCycle/lastCycle
    /// (сырой JSON-фрагмент или буквально "null") — для тестов на цикл открытия/закрытия.
    /// </summary>
    private static MqttProcessingContext BuildCycleContext(
        Guid immId,
        string currentCycleJson,
        string lastCycleJson,
        string mode = "auto",
        DateTime? timestampUtc = null)
    {
        var timestamp = (timestampUtc ?? DateTime.UtcNow).ToString("O");
        var payload   = $$$"""
            {
                "timestamp": "{{{timestamp}}}",
                "mode": "{{{mode}}}",
                "sensors": {
                    "temp": {"value": "25.5", "error": false},
                    "cycleCounter": {"value": "1", "error": false}
                },
                "currentCycle": {{{currentCycleJson}}},
                "lastCycle": {{{lastCycleJson}}}
            }
            """;

        return new MqttProcessingContext(
            Guid.NewGuid(),
            Topic:   $"control/imm/{immId}/telemetry",
            Payload: payload,
            Data: null, Device: null, Template: null);
    }
}
