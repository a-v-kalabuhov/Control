using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Swashbuckle.AspNetCore.Swagger;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Wintime.Control.Tests.Integration.AppInfo;

/// <summary>
/// Регрессия обновлений Swashbuckle/Microsoft.OpenApi: документ v1 строится по всем контроллерам.
/// UI Swagger подключается только в Development, но генератор зарегистрирован во всех средах.
/// </summary>
[Collection("Integration")]
public class SwaggerDocumentTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public SwaggerDocumentTests(IntegrationTestFactory factory) => _factory = factory;

    [Fact]
    public void GetSwagger_V1_GeneratesDocumentWithApiPathsAndJwtScheme()
    {
        var provider = _factory.Services.GetRequiredService<ISwaggerProvider>();

        var document = provider.GetSwagger("v1");

        document.Paths.Keys.Should().Contain("/api/app-info");
        document.Paths.Keys.Should().Contain("/api/nomenclature-import");
        document.Components!.SecuritySchemes.Should().NotBeEmpty();
    }
}
