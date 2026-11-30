using FluentAssertions;
using Wintime.Control.Infrastructure.Handlers;
using Wintime.Control.Tests.Unit.Helpers;
using Xunit;

namespace Wintime.Control.Tests.Unit.Handlers;

public class TelemetrySensorValueMapperTests
{
    [Fact]
    public void FloatSensor_MapsToNumeric()
    {
        var (numeric, text) = TelemetrySensorValueMapper.Map(
            "temp", "25.5", PipelineTestFixtures.MakeTemplate([PipelineTestFixtures.MakeSensor("temp", "float")]));
        numeric.Should().Be(25.5m);
        text.Should().BeNull();
    }

    [Fact]
    public void IntSensor_MapsToNumeric()
    {
        var (numeric, text) = TelemetrySensorValueMapper.Map(
            "count", "42", PipelineTestFixtures.MakeTemplate([PipelineTestFixtures.MakeSensor("count", "int")]));
        numeric.Should().Be(42m);
        text.Should().BeNull();
    }

    [Fact]
    public void CycleCounter_MapsToNumericWithoutTemplateEntry()
    {
        var (numeric, text) = TelemetrySensorValueMapper.Map(
            "cycleCounter", "42", PipelineTestFixtures.MakeTemplate([]));
        numeric.Should().Be(42m);
        text.Should().BeNull();
    }

    [Fact]
    public void StringSensor_MapsToText()
    {
        var (numeric, text) = TelemetrySensorValueMapper.Map(
            "label", "running", PipelineTestFixtures.MakeTemplate([PipelineTestFixtures.MakeSensor("label", "string")]));
        numeric.Should().BeNull();
        text.Should().Be("running");
    }

    [Fact]
    public void BooleanSensor_MapsToText()
    {
        var (numeric, text) = TelemetrySensorValueMapper.Map(
            "door", "true", PipelineTestFixtures.MakeTemplate([PipelineTestFixtures.MakeSensor("door", "boolean")]));
        numeric.Should().BeNull();
        text.Should().Be("true");
    }

    [Fact]
    public void SensorNotInTemplate_FallsBackToText()
    {
        var (numeric, text) = TelemetrySensorValueMapper.Map(
            "unknown", "some_value", PipelineTestFixtures.MakeTemplate([]));
        numeric.Should().BeNull();
        text.Should().Be("some_value");
    }

    [Fact]
    public void UnparseableFloat_FallsBackToText()
    {
        var (numeric, text) = TelemetrySensorValueMapper.Map(
            "temp", "N/A", PipelineTestFixtures.MakeTemplate([PipelineTestFixtures.MakeSensor("temp", "float")]));
        numeric.Should().BeNull();
        text.Should().Be("N/A");
    }
}
