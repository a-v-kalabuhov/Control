using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MQTTnet;
using Wintime.Control.Infrastructure.MQTT;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Wintime.Control.Tests.Integration.Licensing;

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

    [Fact]
    public async Task Request_GetsNonRetainedQos1Response_OnRealBrokerWithoutAuth()
    {
        _ = _f.Services; // старт хоста и MqttBackgroundService
        using var client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(_f.Broker.Host, _f.Broker.Port).Build());
        var received = new TaskCompletionSource<MqttApplicationMessage>();
        client.ApplicationMessageReceivedAsync += e => { received.TrySetResult(e.ApplicationMessage); return Task.CompletedTask; };
        await client.SubscribeAsync("control/connectors/usr-modbus/bootstrap/response",
            MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce);

        var requestId = Guid.NewGuid();
        // Control подключается асинхронно — повторяем запрос, пока не придёт ответ (повтор идемпотентен).
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!received.Task.IsCompleted && DateTime.UtcNow < deadline)
        {
            await client.PublishStringAsync("control/connectors/usr-modbus/bootstrap/request",
                $$"""{ "requestId": "{{requestId}}" }""", MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce);
            await Task.WhenAny(received.Task, Task.Delay(1000));
        }

        var msg = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        msg.Retain.Should().BeFalse();
        msg.QualityOfServiceLevel.Should().Be(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce);
        JsonDocument.Parse(Encoding.UTF8.GetString(msg.Payload)).RootElement.GetProperty("requestId").GetGuid()
            .Should().Be(requestId);
    }
}
