using FluentAssertions;

namespace Wintime.Control.Tests.Unit.Deployment;

/// <summary>
/// Коннектор USR-Modbus с лицензированием (CONN-04) завершается с кодом 2 на старых ключах,
/// а без постоянного /app/data теряет кеш лицензии при пересоздании контейнера.
/// </summary>
public class ConnectorComposeContractTests
{
    public static TheoryData<string> ComposeFiles => new()
    {
        "deploy/pzp/package/docker-compose.prod.yml",
        "deploy/smoke-test/package/docker-compose.test.yml",
        "deploy/smoke-test/package/docker-compose.test-report.yml",
        "deploy/smoke-test/package/docker-compose.pzp.yml",
    };

    [Theory]
    [MemberData(nameof(ComposeFiles))]
    public void Connector_uses_licensed_control_source(string composeFile)
    {
        var compose = File.ReadAllText(Path.Combine(FindRepoRoot(), composeFile));

        compose.Should().Contain("Connector__Source: control");
        compose.Should().Contain("Connector__InstallationId: \"${INSTALLATION_ID:?");
        compose.Should().NotContain("Connector__SourcePath");
        compose.Should().NotContain("Connector__ApiKey");
    }

    [Theory]
    [MemberData(nameof(ComposeFiles))]
    public void Connector_bootstrap_cache_is_persistent(string composeFile)
    {
        var compose = File.ReadAllText(Path.Combine(FindRepoRoot(), composeFile));

        compose.Should().MatchRegex(@"(?m)^      - connector_cache:/app/data\r?$");
        compose.Should().MatchRegex(@"(?m)^  connector_cache:\r?$");
    }

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Wintime.Control.sln")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root from the test output directory.");
    }
}
