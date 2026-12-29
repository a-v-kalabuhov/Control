using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MQTTnet;
using MQTTnet.Protocol;
using Control.Core.Constants;
using Control.Infrastructure.MQTT;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Licensing;

/// <summary>Фабрика, у которой MQTT включён и смотрит на тестовый Mosquitto.</summary>
public sealed class MqttEnabledFactory : LicensingTestFactory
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
public class BootstrapMqttTests : IClassFixture<MqttEnabledFactory>
{
    private readonly MqttEnabledFactory _f;
    public BootstrapMqttTests(MqttEnabledFactory f) => _f = f;

    [Theory]
    [InlineData(LicensedConnectorTypes.UsrModbus)]
    [InlineData(LicensedConnectorTypes.KemroOpc)]
    [InlineData(LicensedConnectorTypes.OpcUa)]
    public async Task Request_GetsNonRetainedQos1Response_OnRealBrokerWithoutAuth(string type)
    {
        var requestId = Guid.NewGuid();
        using var client = await ConnectClientAsync();
        var received = new TaskCompletionSource<MqttApplicationMessage>();
        client.ApplicationMessageReceivedAsync += e =>
        {
            if (RequestIdOf(e.ApplicationMessage) == requestId) received.TrySetResult(e.ApplicationMessage);
            return Task.CompletedTask;
        };
        await client.SubscribeAsync($"control/connectors/{type}/bootstrap/response", MqttQualityOfServiceLevel.AtLeastOnce);

        // Control подключается асинхронно — повторяем запрос, пока не придёт ответ (повтор идемпотентен).
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!received.Task.IsCompleted && DateTime.UtcNow < deadline)
        {
            await PublishRequestAsync(client, type, requestId);
            await Task.WhenAny(received.Task, Task.Delay(1000));
        }

        var msg = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        msg.Retain.Should().BeFalse();
        msg.QualityOfServiceLevel.Should().Be(MqttQualityOfServiceLevel.AtLeastOnce);
    }

    [Fact]
    public async Task UnknownType_GetsNoResponse_AndNextRequestIsServed()
    {
        var unknownId = Guid.NewGuid();
        var knownId = Guid.NewGuid();
        using var client = await ConnectClientAsync();
        var responses = new System.Collections.Concurrent.ConcurrentQueue<(string Topic, Guid RequestId)>();
        var served = new TaskCompletionSource();
        client.ApplicationMessageReceivedAsync += e =>
        {
            var id = RequestIdOf(e.ApplicationMessage);
            responses.Enqueue((e.ApplicationMessage.Topic, id));
            if (id == knownId) served.TrySetResult();
            return Task.CompletedTask;
        };
        await client.SubscribeAsync("control/connectors/+/bootstrap/response", MqttQualityOfServiceLevel.AtLeastOnce);

        // Control обрабатывает сообщения по очереди: ответ на неизвестный тип пришёл бы раньше ответа на opc-ua.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!served.Task.IsCompleted && DateTime.UtcNow < deadline)
        {
            await PublishRequestAsync(client, "modbus", unknownId);
            await PublishRequestAsync(client, LicensedConnectorTypes.OpcUa, knownId);
            await Task.WhenAny(served.Task, Task.Delay(1000));
        }

        await served.Task.WaitAsync(TimeSpan.FromSeconds(5));
        responses.Should().NotContain(r => r.RequestId == unknownId);
        responses.Where(r => r.RequestId == knownId).Should()
            .OnlyContain(r => r.Topic == "control/connectors/opc-ua/bootstrap/response");
    }

    private async Task<IMqttClient> ConnectClientAsync()
    {
        _ = _f.Services; // старт хоста и MqttBackgroundService
        var client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(_f.Broker.Host, _f.Broker.Port).Build());
        return client;
    }

    private static Task PublishRequestAsync(IMqttClient client, string type, Guid requestId) =>
        client.PublishStringAsync($"control/connectors/{type}/bootstrap/request",
            $$"""{ "requestId": "{{requestId}}" }""", MqttQualityOfServiceLevel.AtLeastOnce);

    private static Guid RequestIdOf(MqttApplicationMessage message) =>
        JsonDocument.Parse(Encoding.UTF8.GetString(message.Payload)).RootElement.GetProperty("requestId").GetGuid();
}
