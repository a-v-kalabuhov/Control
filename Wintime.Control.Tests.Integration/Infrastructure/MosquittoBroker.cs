using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>Mosquitto без аутентификации — как брокер установки в Docker network (CONN-04, раздел 1).</summary>
public sealed class MosquittoBroker : IAsyncDisposable
{
    private readonly IContainer _container = new ContainerBuilder()
        .WithImage("eclipse-mosquitto:2")
        .WithPortBinding(1883, true)
        .WithResourceMapping(Encoding.UTF8.GetBytes("listener 1883\nallow_anonymous true\n"), "/mosquitto/config/mosquitto.conf")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(1883))
        .Build();

    public string Host => _container.Hostname;
    public int Port => _container.GetMappedPublicPort(1883);
    public Task StartAsync() => _container.StartAsync();
    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
