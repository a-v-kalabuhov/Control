using System.Globalization;
using System.Text.Json;
using Control.Core.DTOs.Mqtt;
using Control.Infrastructure.DemoTelemetry;
using FluentAssertions;

namespace Control.Tests.Unit.DemoTelemetry;

public class DemoTelemetryPayloadTests
{
    private static readonly DateTime T0 = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ImmId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Theory]
    [InlineData(DemoPhase.Closing, 4200, 350)]
    [InlineData(DemoPhase.InjectionStart, 4150, 350)]
    [InlineData(DemoPhase.InjectionEnd, 912.3, 350)]
    [InlineData(DemoPhase.Cooling, 3900, 350)]
    [InlineData(DemoPhase.Opening, 4200, 2600)]
    [InlineData(DemoPhase.Opened, 4200, 4800)]
    public void Positions_match_seed_phases(DemoPhase phase, double injection, double mold)
    {
        var random = new Random(1);

        for (var i = 0; i < 100; i++)
        {
            var positions = DemoTelemetryPayload.Positions(phase, 912.3m, random);

            if (phase == DemoPhase.InjectionEnd)
                positions.InjectionPosition.Should().Be(912.3m);
            else
                positions.InjectionPosition.Should().BeApproximately((decimal)injection, 10m);
            positions.MoldPosition.Should().BeApproximately((decimal)mold, 10m);
        }
    }

    [Fact]
    public void Positions_without_cushion_use_base_value()
        => DemoTelemetryPayload.Positions(DemoPhase.InjectionEnd, null, new Random(1))
            .InjectionPosition.Should().BeApproximately(3900m, 10m);

    [Fact]
    public void Topic_contains_imm_id()
        => DemoTelemetryPayload.Topic(ImmId)
            .Should().Be("control/imm/11111111-2222-3333-4444-555555555555/telemetry");

    private static DemoTelemetryMessage Message(
        DemoPhase phase, CycleSnapshot? current = null, CompletedCycleSnapshot? last = null)
        => new(ImmId, T0.AddMilliseconds(4123), "auto", phase, 4150.5m, 350m, 7, current, last);

    private static string Sensor(JsonElement root, string name)
    {
        var sensor = root.GetProperty("sensors").GetProperty(name);
        sensor.GetProperty("error").GetBoolean().Should().BeFalse();
        return sensor.GetProperty("value").GetString()!;
    }

    [Fact]
    public void Serialize_produces_contract_v2()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
        try
        {
            var current = new CycleSnapshot(7, T0, T0.AddSeconds(4), 912.3m);

            using var document = JsonDocument.Parse(
                DemoTelemetryPayload.Serialize(Message(DemoPhase.InjectionStart, current)));
            var root = document.RootElement;

            root.GetProperty("timestamp").GetString().Should().Be("2026-12-26T09:00:04.123Z");
            root.GetProperty("mode").GetString().Should().Be("auto");
            Sensor(root, "MoldClosed").Should().Be("true");
            Sensor(root, "Injection").Should().Be("true");
            Sensor(root, "MoldOpened").Should().Be("false");
            Sensor(root, "InjectionPosition").Should().Be("4150.5");
            Sensor(root, "MoldPosition").Should().Be("350");
            Sensor(root, "cycleCounter").Should().Be("7");

            var cycle = root.GetProperty("currentCycle");
            cycle.GetProperty("number").GetInt32().Should().Be(7);
            cycle.GetProperty("startTime").GetDateTime().Should().Be(T0);
            cycle.GetProperty("injectionStartTime").GetDateTime().Should().Be(T0.AddSeconds(4));
            cycle.GetProperty("cushion").GetDecimal().Should().Be(912.3m);
            root.GetProperty("lastCycle").ValueKind.Should().Be(JsonValueKind.Null);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void Serialize_writes_completed_cycle_fields()
    {
        var last = new CompletedCycleSnapshot(6, T0, T0.AddSeconds(60), T0.AddSeconds(3), 900.5m);

        using var document = JsonDocument.Parse(
            DemoTelemetryPayload.Serialize(Message(DemoPhase.Opened, last: last)));
        var root = document.RootElement;

        root.GetProperty("currentCycle").ValueKind.Should().Be(JsonValueKind.Null);
        var cycle = root.GetProperty("lastCycle");
        cycle.GetProperty("number").GetInt32().Should().Be(6);
        cycle.GetProperty("startTime").GetDateTime().Should().Be(T0);
        cycle.GetProperty("endTime").GetDateTime().Should().Be(T0.AddSeconds(60));
        cycle.GetProperty("injectionStartTime").GetDateTime().Should().Be(T0.AddSeconds(3));
        cycle.GetProperty("cushion").GetDecimal().Should().Be(900.5m);
    }

    [Theory]
    [InlineData(DemoPhase.Closing, "true", "false", "false")]
    [InlineData(DemoPhase.InjectionStart, "true", "true", "false")]
    [InlineData(DemoPhase.InjectionEnd, "true", "false", "false")]
    [InlineData(DemoPhase.Cooling, "true", "false", "false")]
    [InlineData(DemoPhase.Opening, "false", "false", "false")]
    [InlineData(DemoPhase.Opened, "false", "false", "true")]
    public void Discrete_sensors_follow_phase(
        DemoPhase phase, string moldClosed, string injection, string moldOpened)
    {
        using var document = JsonDocument.Parse(DemoTelemetryPayload.Serialize(Message(phase)));
        var root = document.RootElement;

        Sensor(root, "MoldClosed").Should().Be(moldClosed);
        Sensor(root, "Injection").Should().Be(injection);
        Sensor(root, "MoldOpened").Should().Be(moldOpened);
    }
}
