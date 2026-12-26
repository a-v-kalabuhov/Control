using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Constants;
using Control.Core.Entities;
using Control.Infrastructure.Data;
using Control.Infrastructure.MQTT;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.DemoTelemetry;

/// <summary>
/// API с включённой демо-телеметрией и настоящим брокером. Время реальное, поэтому фабрика
/// не наследует <c>LicensingTestFactory</c> с подменённым <c>TimeProvider</c>.
/// </summary>
public sealed class DemoTelemetryFactory : IntegrationTestFactory
{
    public MosquittoBroker Broker { get; } = new();

    public override async Task InitializeAsync()
    {
        await Broker.StartAsync();
        await base.InitializeAsync();
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Broker.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        // Program.cs читает флаги до Build(): ConfigureAppConfiguration опоздал бы.
        builder.UseSetting("DemoMode", "true");
        builder.UseSetting("DemoTelemetry:Enabled", "true");
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MqttSettings:BrokerUrl"] = Broker.Host,
            ["MqttSettings:Port"] = Broker.Port.ToString(),
            ["MqttSettings:ClientId"] = "control-it-" + Guid.NewGuid().ToString("N")[..8],
        }));
        builder.ConfigureTestServices(s => s.AddHostedService<MqttBackgroundService>());
    }
}

[Collection("Integration")]
public class DemoTelemetryEndToEndTests : IClassFixture<DemoTelemetryFactory>
{
    private const int CycleSeconds = 3;
    private const int Cavities = 2;

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);

    private readonly DemoTelemetryFactory _f;
    public DemoTelemetryEndToEndTests(DemoTelemetryFactory f) => _f = f;

    [Fact]
    public async Task Machine_produces_until_plan_then_resumes()
    {
        var (immId, task) = await CreateTaskInProgressAsync(planQuantity: 3);

        await WaitUntilAsync("выпуск 4 и статус Idle", immId, task.Id, async db =>
            await QuantityAsync(db, task.Id) == 4 && await StatusAsync(db, immId) == ImmStatus.Idle);

        await InDbAsync(async db =>
        {
            var cycles = await CyclesAsync(db, immId);
            cycles.Should().HaveCount(2).And.OnlyContain(c => c.EndTime != null);
            var statuses = await db.ImmStatusHistory.Where(h => h.ImmId == immId)
                .OrderBy(h => h.ChangedAt).Select(h => h.Status).ToListAsync();
            statuses.Should().ContainInOrder(ImmStatus.Auto, ImmStatus.Idle);
        });

        // Дольше цикла с паузой: набранный план не даёт начать следующий.
        await Task.Delay(TimeSpan.FromSeconds(4));
        await InDbAsync(async db =>
        {
            (await QuantityAsync(db, task.Id)).Should().Be(4);
            (await CyclesAsync(db, immId)).Should().HaveCount(2);
            (await StatusAsync(db, immId)).Should().Be(ImmStatus.Idle);
        });

        await InDbAsync(async db =>
        {
            var stored = await db.ShiftTasks.SingleAsync(t => t.Id == task.Id);
            stored.AddPlannedQuantity(2);
            await db.SaveChangesAsync();
        });

        await WaitUntilAsync("выпуск 6 и статус Idle после увеличения плана", immId, task.Id, async db =>
            await QuantityAsync(db, task.Id) == 6 && await StatusAsync(db, immId) == ImmStatus.Idle);

        await InDbAsync(async db =>
            (await CyclesAsync(db, immId)).Select(c => c.CycleNumber).Should().Equal(1, 2, 3));
    }

    [Fact]
    public async Task Open_cycle_from_previous_run_is_closed_once()
    {
        var minuteAgo = DateTime.UtcNow.AddMinutes(-1);
        var start = minuteAgo.AddTicks(-(minuteAgo.Ticks % TimeSpan.TicksPerMillisecond));
        var (immId, task) = await CreateTaskInProgressAsync(planQuantity: 1000, openCycle: (7, start));

        await WaitUntilAsync("цикл 8", immId, task.Id, async db =>
            (await CyclesAsync(db, immId)).Any(c => c.CycleNumber == 8));

        await InDbAsync(async db =>
        {
            var cycles = await CyclesAsync(db, immId);
            cycles.Should().ContainSingle(c => c.CycleNumber == 7)
                .Which.EndTime.Should().Be(start.AddSeconds(CycleSeconds));
            cycles.Should().ContainSingle(c => c.CycleNumber == 8);
        });
    }

    [Fact]
    public async Task Completing_task_mid_cycle_leaves_no_unplanned_run()
    {
        var (immId, task) = await CreateTaskInProgressAsync(planQuantity: 1000, cycleSeconds: 20);

        await WaitUntilAsync("открытый цикл и статус Auto", immId, task.Id, async db =>
            (await CyclesAsync(db, immId)).Any(c => c.EndTime == null)
            && await StatusAsync(db, immId) == ImmStatus.Auto);

        await InDbAsync(async db =>
        {
            var stored = await db.ShiftTasks.SingleAsync(t => t.Id == task.Id);
            stored.Complete(null, null);
            await db.SaveChangesAsync();
        });

        await WaitUntilAsync("статус Idle после завершения задания", immId, task.Id,
            async db => await StatusAsync(db, immId) == ImmStatus.Idle);

        await InDbAsync(async db =>
        {
            var cycle = (await CyclesAsync(db, immId)).Should().ContainSingle().Which;
            cycle.EndTime.Should().BeNull();
            cycle.TaskId.Should().Be(task.Id);
            (await db.UnplannedRuns.Where(r => r.ImmId == immId).ToListAsync()).Should().BeEmpty();
        });
    }

    [Fact]
    public async Task Imm_without_task_is_online_idle()
    {
        var immId = await _f.CreateFreshImmAsync();

        await WaitUntilAsync("статус Idle у ТПА без задания", immId, null,
            async db => await StatusAsync(db, immId) == ImmStatus.Idle);

        await InDbAsync(async db => (await CyclesAsync(db, immId)).Should().BeEmpty());
    }

    /// <summary>
    /// Новые ТПА, ПФ и задание «В работе». Всё сохраняется одной транзакцией: эмулятор не должен
    /// увидеть ТПА без открытого цикла прошлого запуска.
    /// </summary>
    private async Task<(Guid ImmId, ShiftTask Task)> CreateTaskInProgressAsync(
        int planQuantity, int cycleSeconds = CycleSeconds, (int Number, DateTime StartUtc)? openCycle = null)
    {
        var imm = new Core.Entities.Imm
        {
            Id = Guid.NewGuid(), Name = "ТПА-DEMO-" + Guid.NewGuid().ToString("N")[..8],
            TemplateId = _f.TestTemplateId, IsActive = true
        };
        var mold = new Mold
        {
            Id = Guid.NewGuid(), Name = "Mold-demo-" + imm.Id.ToString("N"), FormId = "DEMO-" + imm.Id.ToString("N"),
            Cavities = Cavities, IsActive = true, ProductTypeId = _f.TestProductTypeId
        };
        var task = new ShiftTask
        {
            ImmId = imm.Id, MoldId = mold.Id, ProductId = _f.TestProductId,
            PlanQuantity = planQuantity, Cavities = Cavities,
            Status = EntityTaskStatus.InProgress, StartedAt = DateTime.UtcNow,
            PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow),
            PlannedFullCycleSeconds = cycleSeconds
        };

        await InDbAsync(async db =>
        {
            db.Imms.Add(imm);
            db.Molds.Add(mold);
            db.ShiftTasks.Add(task);
            if (openCycle is { } open)
            {
                db.ImmCycles.Add(new ImmCycle
                {
                    ImmId = imm.Id, TaskId = task.Id, MoldId = mold.Id,
                    CycleNumber = open.Number, StartTime = open.StartUtc,
                    Cavities = Cavities, IsSuccessful = true
                });
            }
            await db.SaveChangesAsync();
        });

        return (imm.Id, task);
    }

    private static Task<int> QuantityAsync(ControlDbContext db, Guid taskId) =>
        db.ShiftTasks.Where(t => t.Id == taskId).Select(t => t.ActualQuantity).SingleAsync();

    private static Task<string?> StatusAsync(ControlDbContext db, Guid immId) =>
        db.ImmStatusHistory.Where(h => h.ImmId == immId)
            .OrderByDescending(h => h.ChangedAt).ThenByDescending(h => h.Id)
            .Select(h => (string?)h.Status)
            .FirstOrDefaultAsync();

    private static Task<List<ImmCycle>> CyclesAsync(ControlDbContext db, Guid immId) =>
        db.ImmCycles.AsNoTracking().Where(c => c.ImmId == immId).OrderBy(c => c.StartTime).ToListAsync();

    private async Task InDbAsync(Func<ControlDbContext, Task> action)
    {
        using var scope = _f.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<ControlDbContext>());
    }

    private async Task WaitUntilAsync(string expected, Guid immId, Guid? taskId,
        Func<ControlDbContext, Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + WaitLimit;
        while (true)
        {
            var met = false;
            await InDbAsync(async db => met = await condition(db));
            if (met) return;

            if (DateTime.UtcNow >= deadline)
                Assert.Fail($"Не дождались за {WaitLimit.TotalSeconds} с: {expected}. {await DescribeAsync(immId, taskId)}");
            await Task.Delay(200);
        }
    }

    private async Task<string> DescribeAsync(Guid immId, Guid? taskId)
    {
        var description = string.Empty;
        await InDbAsync(async db =>
        {
            var status = await StatusAsync(db, immId) ?? "нет";
            var quantity = taskId is { } id ? (await QuantityAsync(db, id)).ToString() : "нет задания";
            var cycles = (await CyclesAsync(db, immId))
                .Select(c => $"№{c.CycleNumber} {c.StartTime:HH:mm:ss.fff}–{c.EndTime?.ToString("HH:mm:ss.fff") ?? "открыт"}");
            description = $"Статус: {status}; ActualQuantity: {quantity}; циклы: [{string.Join(", ", cycles)}]";
        });
        return description;
    }
}
