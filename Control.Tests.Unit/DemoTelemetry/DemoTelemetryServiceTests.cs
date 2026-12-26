using System.Text.Json;
using Control.Core.Constants;
using Control.Core.Enums;
using Control.Infrastructure.DemoTelemetry;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Unit.DemoTelemetry;

public class DemoTelemetryServiceTests
{
    private static readonly DateTime T0 = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ImmId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(200);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(T0));
    private readonly FakeSource _source = new();
    private readonly FakePublisher _publisher;
    private readonly ListLogger _logger = new();
    private readonly DemoTelemetryService _sut;

    public DemoTelemetryServiceTests()
    {
        _publisher = new FakePublisher(_time);
        _sut = new DemoTelemetryService(_source, _publisher, _time, _logger);
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private async Task RunFor(double seconds)
    {
        for (var until = Now.AddSeconds(seconds); Now < until; _time.Advance(Tick))
            await _sut.TickAsync(CancellationToken.None);
    }

    private static DemoTaskSnapshot Job(EntityTaskStatus status = EntityTaskStatus.InProgress, int plan = 1000,
        int full = 20)
        => new(Guid.NewGuid(), status, WorkMode.Auto, plan, 0, 4, full, null);

    private static DemoImmSnapshot Snapshot(DemoTaskSnapshot? task, bool downtime = false) => new(ImmId, task, downtime);

    [Fact]
    public async Task Task_completed_between_polls_does_not_close_cycle()
    {
        // Цикл 19 с ±3 % кончается в 18,4–19,6 с — между плановыми опросами 18 с и 20 с.
        _source.Imms = [Snapshot(Job(full: 19))];
        await RunFor(18.2);
        var before = _publisher.Sent.Count;

        _source.Imms = [Snapshot(null)];
        await RunFor(10);

        _publisher.Sent[before].Mode.Should().Be(ImmMode.Idle);
        _publisher.Sent[before].At.Should().BeBefore(T0.AddSeconds(20));
        _publisher.Sent.Should().OnlyContain(m => m.LastCycle == null);
    }

    [Fact]
    public async Task Failed_close_publish_is_repeated_as_is()
    {
        _source.Imms = [Snapshot(Job(plan: 4))];
        _publisher.Fails = m => m.LastCycle is not null;
        await RunFor(24);
        _publisher.Failed.Should().HaveCountGreaterThan(1);
        var before = _publisher.Sent.Count;

        _publisher.Fails = _ => false;
        await RunFor(2);

        var closing = _publisher.Sent[before];
        closing.Mode.Should().Be(ImmMode.Auto);
        closing.LastCycle.Should().Be(_publisher.Failed[0].LastCycle);
        closing.LastCycle!.Number.Should().Be(1);
        _publisher.Failed.Should().OnlyContain(m => m.Mode == ImmMode.Auto && m.LastCycle == closing.LastCycle);
        _publisher.Sent[before + 1].Mode.Should().Be(ImmMode.Idle);
        _publisher.Sent[before + 1].LastCycle.Should().Be(closing.LastCycle);
        _logger.Count(LogLevel.Warning).Should().Be(1);
        _logger.Count(LogLevel.Information).Should().Be(1);
    }

    [Fact]
    public async Task Min_gap_is_measured_from_publish_completion()
    {
        _source.Imms = [Snapshot(Job(plan: 4))];
        var slow = TimeSpan.FromSeconds(2);
        var completed = DateTime.MinValue;
        _publisher.OnSent = m =>
        {
            if (m.LastCycle is null || completed != DateTime.MinValue) return;
            _time.Advance(slow);
            completed = Now;
        };

        await RunFor(30);

        var closing = _publisher.Sent.FindIndex(m => m.LastCycle is not null);
        _publisher.Sent[closing + 1].At.Should().BeOnOrAfter(completed + DemoMachine.MinMessageGap);
    }

    [Fact]
    public async Task Broker_outage_logs_once_and_does_not_replay()
    {
        _source.Imms = [Snapshot(Job())];
        await RunFor(5);
        var before = _publisher.Sent.Count;

        _publisher.Connected = false;
        await RunFor(60);
        _publisher.Sent.Should().HaveCount(before);

        _publisher.Connected = true;
        var restored = Now;
        await RunFor(Tick.TotalSeconds);

        _publisher.Sent.Should().HaveCount(before + 1);
        var closed = _publisher.Sent[before].LastCycle!;
        closed.Number.Should().Be(1);
        (closed.End - closed.Start).TotalSeconds.Should().BeInRange(19.4, 20.6);
        closed.End.Should().BeBefore(restored);
        _logger.Count(LogLevel.Warning).Should().Be(1);
        _logger.Count(LogLevel.Information).Should().Be(1);
    }

    [Fact]
    public async Task Database_outage_logs_once_and_recovers()
    {
        _source.Imms = [Snapshot(Job())];
        await RunFor(5);

        _source.Broken = true;
        await RunFor(1); // до очередного опроса
        var reads = _source.Reads;
        var before = _publisher.Sent.Count;
        await RunFor(30);

        (_source.Reads - reads).Should().BeInRange(1, 16);
        _publisher.Sent.Should().HaveCount(before);
        _logger.Count(LogLevel.Warning).Should().Be(1);

        _source.Broken = false;
        await RunFor(3);

        _publisher.Sent.Count.Should().BeGreaterThan(before);
        _logger.Count(LogLevel.Warning).Should().Be(1);
        _logger.Count(LogLevel.Information).Should().Be(1);
    }

    [Fact]
    public async Task Empty_database_is_silent()
    {
        await RunFor(60);

        _publisher.Sent.Should().BeEmpty();
        _logger.Count(LogLevel.Warning).Should().Be(0);
        _logger.Count(LogLevel.Error).Should().Be(0);
    }

    [Fact]
    public async Task New_and_archived_imms_are_picked_up()
    {
        await RunFor(3);
        var task = Job();
        _source.LastCycles[ImmId] = new DemoStoredCycle(7, T0.AddMinutes(-5), T0.AddMinutes(-4), task.Id, 4);

        _source.Imms = [Snapshot(task)];
        var added = Now;
        await RunFor(5);
        _publisher.Sent[0].At.Should().BeOnOrBefore(added.AddSeconds(2.2));
        _publisher.Sent[0].CurrentNumber.Should().Be(8);

        _source.Imms = [];
        await RunFor(2.2);
        var silentFrom = _publisher.Sent.Count;
        await RunFor(30);
        _publisher.Sent.Should().HaveCount(silentFrom);

        _source.LastCycles[ImmId] = new DemoStoredCycle(20, Now.AddMinutes(-1), Now, task.Id, 4);
        _source.Imms = [Snapshot(task)];
        await RunFor(5);

        _source.LastCycleReads.Should().Be(2);
        _publisher.Sent[silentFrom].CurrentNumber.Should().Be(21);
    }

    [Fact]
    public async Task Reaction_time_is_within_3_seconds()
    {
        var task = Job(EntityTaskStatus.Setup);
        _source.Imms = [Snapshot(task)];
        await RunFor(4.4);
        _publisher.Sent[^1].Mode.Should().Be(ImmMode.Manual);

        var working = task with { Status = EntityTaskStatus.InProgress };
        await Changes(Snapshot(working), ImmMode.Auto);
        await RunFor(4.4);
        await Changes(Snapshot(working, downtime: true), ImmMode.Idle);
    }

    private async Task Changes(DemoImmSnapshot snapshot, string mode)
    {
        _source.Imms = [snapshot];
        var changed = Now;
        var before = _publisher.Sent.Count;
        await RunFor(3.2);

        _publisher.Sent.Skip(before).First(m => m.Mode == mode).At.Should().BeOnOrBefore(changed.AddSeconds(3));
    }

    [Fact]
    public async Task Unexpected_tick_errors_log_once_per_series_and_do_not_stop_service()
    {
        _source.Imms = [Snapshot(Job())];
        var ticks = new SemaphoreSlim(0);
        var broken = true;
        _publisher.OnConnect = _ =>
        {
            ticks.Release();
            return broken ? throw new InvalidOperationException("сбой такта") : Task.FromResult(true);
        };

        // Дождаться начала такта: предыдущий к этому моменту закончен.
        async Task NextTicks(int count)
        {
            for (var i = 0; i < count; i++)
            {
                _time.Advance(Tick);
                (await ticks.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue("служба должна продолжать такты");
            }
        }

        await _sut.StartAsync(CancellationToken.None);
        (await ticks.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        await NextTicks(3);
        _logger.Count(LogLevel.Error).Should().Be(1);
        _publisher.Sent.Should().BeEmpty();

        broken = false;
        await NextTicks(3);
        _publisher.Sent.Should().NotBeEmpty();

        broken = true;
        await NextTicks(3);
        await _sut.StopAsync(CancellationToken.None);

        _logger.Count(LogLevel.Error).Should().Be(2);
    }

    [Fact]
    public async Task Cancellation_during_tick_ends_quietly()
    {
        _publisher.OnConnect = async ct =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return true;
        };
        await _sut.StartAsync(CancellationToken.None);

        await _sut.StopAsync(CancellationToken.None);

        _sut.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        _logger.Count(LogLevel.Error).Should().Be(0);
    }

    private sealed record Cycle(int Number, DateTime Start, DateTime End);

    private sealed record Message(DateTime At, string Mode, int? CurrentNumber, Cycle? LastCycle)
    {
        public static Message Parse(DateTime at, string payload)
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            JsonElement? Block(string name) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

            var current = Block("currentCycle");
            var last = Block("lastCycle");
            return new Message(at, root.GetProperty("mode").GetString()!,
                current?.GetProperty("number").GetInt32(),
                last is { } l
                    ? new Cycle(l.GetProperty("number").GetInt32(), l.GetProperty("startTime").GetDateTime(),
                        l.GetProperty("endTime").GetDateTime())
                    : null);
        }
    }

    private sealed class FakeSource : IDemoTelemetrySource
    {
        public IReadOnlyList<DemoImmSnapshot> Imms { get; set; } = [];
        public Dictionary<Guid, DemoStoredCycle> LastCycles { get; } = new();
        public bool Broken { get; set; }
        public int Reads { get; private set; }
        public int LastCycleReads { get; private set; }

        public Task<IReadOnlyList<DemoImmSnapshot>> ReadAsync(CancellationToken ct)
        {
            Reads++;
            return Broken ? throw new InvalidOperationException("БД недоступна") : Task.FromResult(Imms);
        }

        public Task<DemoStoredCycle?> ReadLastCycleAsync(Guid immId, CancellationToken ct)
        {
            LastCycleReads++;
            return Task.FromResult(LastCycles.GetValueOrDefault(immId));
        }
    }

    private sealed class FakePublisher(TimeProvider time) : IDemoTelemetryPublisher
    {
        public bool Connected { get; set; } = true;
        public Func<Message, bool> Fails { get; set; } = _ => false;
        public Func<CancellationToken, Task<bool>>? OnConnect { get; set; }
        public Action<Message> OnSent { get; set; } = _ => { };
        public List<Message> Sent { get; } = [];
        public List<Message> Failed { get; } = [];

        public Task<bool> EnsureConnectedAsync(CancellationToken ct) =>
            OnConnect?.Invoke(ct) ?? Task.FromResult(Connected);

        public Task PublishAsync(Guid immId, string payload, CancellationToken ct)
        {
            var message = Message.Parse(time.GetUtcNow().UtcDateTime, payload);
            if (Fails(message))
            {
                Failed.Add(message);
                throw new InvalidOperationException("публикация не удалась");
            }

            Sent.Add(message);
            OnSent(message);
            return Task.CompletedTask;
        }
    }

    private sealed class ListLogger : ILogger<DemoTelemetryService>
    {
        private readonly List<LogLevel> _levels = [];

        public int Count(LogLevel level) => _levels.Count(l => l == level);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => _levels.Add(logLevel);
    }
}
