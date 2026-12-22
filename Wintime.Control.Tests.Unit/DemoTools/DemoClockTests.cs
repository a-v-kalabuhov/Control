using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Wintime.Control.DemoTools.Time;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Tests.Unit.DemoTools;

public class DemoClockTests
{
    [Fact]
    public void UtcNow_ReadsCurrentDemoTime()
    {
        // Соединение не открывается: UtcNow не обращается к БД
        using var context = new ControlDbContext(new DbContextOptionsBuilder<ControlDbContext>()
            .UseNpgsql("Host=localhost;Database=unused").Options);
        var time = new DemoTime { UtcNow = new DateTime(2026, 12, 9, 4, 30, 0, DateTimeKind.Utc) };
        var clock = new DemoClock(context, time);

        clock.UtcNow.Should().Be(new DateTime(2026, 12, 9, 4, 30, 0, DateTimeKind.Utc));
        time.UtcNow = time.UtcNow.AddHours(1);
        clock.UtcNow.Should().Be(new DateTime(2026, 12, 9, 5, 30, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void DemoTime_RejectsNonUtc()
    {
        var time = new DemoTime();

        var act = () => time.UtcNow = new DateTime(2026, 12, 9, 4, 30, 0, DateTimeKind.Unspecified);

        act.Should().Throw<ArgumentException>();
    }
}
