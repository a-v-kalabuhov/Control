using Control.Infrastructure.MQTT;
using FluentAssertions;

namespace Control.Tests.Unit.MQTT;

public class ConnectorBootstrapTopicsTests
{
    [Theory]
    [InlineData("control/connectors/usr-modbus/bootstrap/request", "usr-modbus")]
    [InlineData("control/connectors/kemro-opc/bootstrap/request", "kemro-opc")]
    [InlineData("control/connectors/opc-ua/bootstrap/request", "opc-ua")]
    [InlineData("control/connectors/modbus/bootstrap/request", "modbus")] // тип здесь не проверяется
    public void TryParseRequest_ReturnsType(string topic, string expected)
    {
        ConnectorBootstrapTopics.TryParseRequest(topic, out var type).Should().BeTrue();
        type.Should().Be(expected);
    }

    [Theory]
    [InlineData("control/connectors/kemro-opc/bootstrap/response")]
    [InlineData("control/connectors/a/b/bootstrap/request")]
    [InlineData("control/connectors//bootstrap/request")]
    [InlineData("control/connectors/kemro-opc/bootstrap/request/x")]
    [InlineData("other/connectors/kemro-opc/bootstrap/request")]
    [InlineData("control/imm/x/telemetry")]
    public void TryParseRequest_RejectsOtherTopics(string topic) =>
        ConnectorBootstrapTopics.TryParseRequest(topic, out _).Should().BeFalse();

    [Fact]
    public void Response_BuildsTopicOfType() =>
        ConnectorBootstrapTopics.Response("usr-modbus").Should().Be("control/connectors/usr-modbus/bootstrap/response");
}
