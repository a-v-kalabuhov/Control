using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Control.Core.Cache;
using Control.Core.Constants;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Control.Infrastructure.Services;
using Control.Infrastructure.Workers;
using Control.Shared.Settings;
using Xunit;
using EntityTask = Control.Core.Entities.ShiftTask;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Unit.Workers;

public class DowntimeDetectionWorkerTests
{
    /// <summary>
    /// Регистрирует ControlDbContext поверх ФИКСИРОВАННОГО именованного in-memory провайдера.
    /// EF InMemory делит данные по имени БД, поэтому контекст, который сидирует тест,
    /// и контекст, который резолвит воркер из своего скоупа, видят одно и то же хранилище —
    /// без самоссылающейся scoped-фабрики (которая привела бы к StackOverflow).
    /// </summary>
    private static (ControlDbContext SeedDb, IServiceScopeFactory ScopeFactory, IImmStatusCache StatusCache) BuildDb()
    {
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<ControlDbContext>(o => o.UseInMemoryDatabase(dbName));
        var statusCache = Substitute.For<IImmStatusCache>();
        services.AddSingleton(statusCache);
        services.AddLogging();
        services.Configure<DowntimeSettings>(o => o.IdleThresholdSeconds = 120);
        services.AddScoped<IAutoDowntimeService, AutoDowntimeService>();
        var provider = services.BuildServiceProvider();

        var seedDb = provider.GetRequiredService<ControlDbContext>();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
        return (seedDb, scopeFactory, statusCache);
    }

    private static void SetStatus(IImmStatusCache cache, ImmStatusEntry entry)
    {
        cache.GetAll().Returns([entry]);
        cache.GetEntry(entry.ImmId).Returns(entry);
    }

    private static DowntimeDetectionWorker BuildWorker(
        IServiceScopeFactory scopeFactory, IImmStatusCache statusCache)
    {
        var opts = Options.Create(new DowntimeSettings
        {
            PollingIntervalSeconds = 10
        });
        return new DowntimeDetectionWorker(
            scopeFactory, statusCache, opts, NullLogger<DowntimeDetectionWorker>.Instance);
    }

    [Fact]
    public async Task RunOnce_InProgress_IdlePastThreshold_CreatesAutoDowntime()
    {
        var immId = Guid.NewGuid();
        var (db, scopeFactory, statusCache) = BuildDb();
        var imm = new Control.Core.Entities.Imm { Id = immId, Name = "T", IsActive = true };
        db.Imms.Add(imm);
        db.ShiftTasks.Add(new EntityTask
        {
            ImmId = immId, Status = EntityTaskStatus.InProgress,
            StartedAt = DateTime.UtcNow.AddHours(-1), PlanQuantity = 100
        });
        db.SaveChanges();

        SetStatus(statusCache, new ImmStatusEntry(immId, ImmStatus.Idle, DateTime.UtcNow.AddSeconds(-200)));

        var worker = BuildWorker(scopeFactory, statusCache);
        await worker.RunOnceAsync(CancellationToken.None);

        var evt = db.Events.Single();
        evt.EventType.Should().Be(Control.Core.Enums.EventType.Downtime);
        evt.IsAuto.Should().BeTrue();
        evt.EndTime.Should().BeNull();
        evt.TaskId.Should().NotBeNull();
    }

    [Fact]
    public async Task RunOnce_BackToAuto_ClosesOpenAutoDowntime()
    {
        var immId = Guid.NewGuid();
        var (db, scopeFactory, statusCache) = BuildDb();
        db.Imms.Add(new Control.Core.Entities.Imm { Id = immId, Name = "T", IsActive = true });
        db.ShiftTasks.Add(new EntityTask
        {
            ImmId = immId, Status = EntityTaskStatus.InProgress,
            StartedAt = DateTime.UtcNow.AddHours(-1), PlanQuantity = 100
        });
        db.Events.Add(new Control.Core.Entities.Event
        {
            ImmId = immId, EventType = Control.Core.Enums.EventType.Downtime,
            StartTime = DateTime.UtcNow.AddMinutes(-5), EndTime = null, IsAuto = true
        });
        db.SaveChanges();

        SetStatus(statusCache, new ImmStatusEntry(immId, ImmStatus.Auto, DateTime.UtcNow.AddSeconds(-5)));

        var worker = BuildWorker(scopeFactory, statusCache);
        await worker.RunOnceAsync(CancellationToken.None);

        // Очищаем change tracker сидирующего контекста: воркер изменил Event через
        // отдельный контекст своего скоупа, и без Clear() здесь вернётся устаревший
        // трекнутый экземпляр вместо актуального состояния в хранилище EF InMemory.
        db.ChangeTracker.Clear();
        db.Events.Single().EndTime.Should().NotBeNull();
    }

    [Fact]
    public async Task RunOnce_ManualOpenDowntime_NotClosedByWorker()
    {
        var immId = Guid.NewGuid();
        var (db, scopeFactory, statusCache) = BuildDb();
        db.Imms.Add(new Control.Core.Entities.Imm { Id = immId, Name = "T", IsActive = true });
        db.ShiftTasks.Add(new EntityTask
        {
            ImmId = immId, Status = EntityTaskStatus.InProgress,
            StartedAt = DateTime.UtcNow.AddHours(-1), PlanQuantity = 100
        });
        db.Events.Add(new Control.Core.Entities.Event
        {
            ImmId = immId, EventType = Control.Core.Enums.EventType.Downtime,
            StartTime = DateTime.UtcNow.AddMinutes(-5), EndTime = null, IsAuto = false // ручной
        });
        db.SaveChanges();

        SetStatus(statusCache, new ImmStatusEntry(immId, ImmStatus.Auto, DateTime.UtcNow.AddSeconds(-5)));

        var worker = BuildWorker(scopeFactory, statusCache);
        await worker.RunOnceAsync(CancellationToken.None);

        db.ChangeTracker.Clear();
        db.Events.Single().EndTime.Should().BeNull(); // воркер не трогает ручной простой
    }

    [Fact]
    public async Task RunOnce_OpenManualDowntimeExists_DoesNotCreateDuplicateAutoDowntime()
    {
        var immId = Guid.NewGuid();
        var (db, scopeFactory, statusCache) = BuildDb();
        db.Imms.Add(new Control.Core.Entities.Imm { Id = immId, Name = "T", IsActive = true });
        db.ShiftTasks.Add(new EntityTask
        {
            ImmId = immId, Status = EntityTaskStatus.InProgress,
            StartedAt = DateTime.UtcNow.AddHours(-1), PlanQuantity = 100
        });
        db.Events.Add(new Control.Core.Entities.Event
        {
            ImmId = immId, EventType = Control.Core.Enums.EventType.Downtime,
            StartTime = DateTime.UtcNow.AddMinutes(-5), EndTime = null, IsAuto = false // ручной, открыт
        });
        db.SaveChanges();

        SetStatus(statusCache, new ImmStatusEntry(immId, ImmStatus.Idle, DateTime.UtcNow.AddSeconds(-200))); // не-Auto дольше порога

        var worker = BuildWorker(scopeFactory, statusCache);
        await worker.RunOnceAsync(CancellationToken.None);

        db.ChangeTracker.Clear();
        // Должен остаться только один (ручной) простой — никакого второго авто-простоя.
        db.Events.Should().HaveCount(1);
        db.Events.Single().IsAuto.Should().BeFalse();
    }

    // ---------------- Начало остановки (ADR-0042) ----------------

    private static readonly DateTime T = DateTime.UtcNow;

    private static async Task<List<Control.Core.Entities.Event>> RunAfterInterruptedCycle(
        string status, DateTime since, Action<ControlDbContext, Guid>? seed = null, bool successful = false)
    {
        var immId = Guid.NewGuid();
        var (db, scopeFactory, statusCache) = BuildDb();
        db.ShiftTasks.Add(new EntityTask
        {
            ImmId = immId, Status = EntityTaskStatus.InProgress, StartedAt = T.AddHours(-1), PlanQuantity = 100
        });
        // Цикл начался 150 с назад и закрыт 20 с назад; порог — 120 с.
        db.ImmCycles.Add(new Control.Core.Entities.ImmCycle
        {
            ImmId = immId, StartTime = T.AddSeconds(-150), EndTime = T.AddSeconds(-20),
            DurationSeconds = 130, IsSuccessful = successful
        });
        seed?.Invoke(db, immId);
        db.SaveChanges();
        SetStatus(statusCache, new ImmStatusEntry(immId, status, since));

        await BuildWorker(scopeFactory, statusCache).RunOnceAsync(CancellationToken.None);

        db.ChangeTracker.Clear();
        return db.Events.Where(e => e.EndTime == null).ToList();
    }

    [Theory]
    [InlineData(ImmStatus.Alarm, -20)]  // таймаут только что
    [InlineData(ImmStatus.Manual, -5)]  // уже чинят вручную: остановка та же
    public async Task InterruptedCycle_OpensDowntimeFromCycleStart(string status, int sinceSeconds)
    {
        var open = await RunAfterInterruptedCycle(status, T.AddSeconds(sinceSeconds));

        open.Should().ContainSingle().Which.StartTime.Should().Be(T.AddSeconds(-150));
        open[0].ReasonId.Should().BeNull();
    }

    [Fact]
    public async Task AlarmWithoutInterruptedCycle_WaitsForThreshold()
    {
        // Например, разовая ошибка чтения сигнала: последний цикл успешен.
        (await RunAfterInterruptedCycle(ImmStatus.Alarm, T.AddSeconds(-20), successful: true)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(ImmStatus.Auto)]
    [InlineData(ImmStatus.Offline)]
    public async Task WorkOrDisconnectAfterInterruptedCycle_CountsFromStatusChange(string between)
    {
        var open = await RunAfterInterruptedCycle(ImmStatus.Idle, T.AddSeconds(-5), (db, immId) =>
            db.ImmStatusHistory.Add(new Control.Core.Entities.ImmStatusHistory
            {
                ImmId = immId, Status = between, ChangedAt = T.AddSeconds(-10), EndedAt = T.AddSeconds(-5)
            }));

        open.Should().BeEmpty();
    }

    [Fact]
    public async Task DowntimeStart_DoesNotOverlapPreviousDowntime()
    {
        var open = await RunAfterInterruptedCycle(ImmStatus.Alarm, T.AddSeconds(-20), (db, immId) =>
            db.Events.Add(new Control.Core.Entities.Event
            {
                ImmId = immId, EventType = Control.Core.Enums.EventType.Downtime, IsAuto = true,
                StartTime = T.AddMinutes(-30), EndTime = T.AddSeconds(-140)
            }));

        open.Should().ContainSingle().Which.StartTime.Should().Be(T.AddSeconds(-140));
    }
}
