using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wintime.Control.Infrastructure.Licensing;
using Wintime.Control.Tests.Integration.Infrastructure;

namespace Wintime.Control.Tests.Integration.Licensing;

/// <summary>Фабрика с тестовым набором ключей (подмена только через DI, не конфигурацией) и управляемым временем.</summary>
public class LicensingTestFactory : IntegrationTestFactory
{
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(Time);
            s.AddSingleton(TestLicenseSigner.Ring);
        });
    }
}
