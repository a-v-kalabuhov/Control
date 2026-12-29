using System.Collections.Concurrent;
using FluentAssertions;
using Control.Infrastructure.Licensing;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Control.Tests.Unit.Licensing;

public class BrokenTemplateLogTests
{
    private readonly ListLogger _logger = new();
    private readonly BrokenTemplateLog _log;
    private readonly Guid _immId = Guid.NewGuid();

    public BrokenTemplateLogTests() => _log = new BrokenTemplateLog(_logger);

    [Fact]
    public void SameReason_IsLoggedOnce_WithImmAndReason()
    {
        for (var i = 0; i < 3; i++) _log.Report(_immId, "ТПА-01", "не объект JSON");

        var entry = _logger.Entries.Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain("ТПА-01").And.Contain(_immId.ToString()).And.Contain("не объект JSON");
    }

    [Fact]
    public void ChangedReason_IsLoggedAgain()
    {
        _log.Report(_immId, "ТПА-01", "не объект JSON");
        _log.Report(_immId, "ТПА-01", "не JSON: обрыв");

        _logger.Entries.Should().HaveCount(2);
        _logger.Entries.Last().Message.Should().Contain("не JSON: обрыв");
    }

    [Fact]
    public void BrokenAgainAfterFix_IsLoggedAgain()
    {
        _log.Report(_immId, "ТПА-01", "не объект JSON");
        _log.Report(_immId, "ТПА-01", null);
        _log.Report(_immId, "ТПА-01", "не объект JSON");

        _logger.Entries.Should().HaveCount(2);
    }

    [Fact]
    public void HealthyTemplate_IsNotLogged()
    {
        _log.Report(_immId, "ТПА-01", null);
        _log.Report(_immId, "ТПА-01", null);

        _logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public void ParallelReports_DoNotThrow_AndLogSameReasonOnce()
    {
        var act = () => Parallel.For(0, 1000, _ => _log.Report(_immId, "ТПА-01", "не объект JSON"));

        act.Should().NotThrow();
        _logger.Entries.Should().ContainSingle();
    }

    private sealed class ListLogger : ILogger<BrokenTemplateLog>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
