using System.Text.Json;
using FluentAssertions;

namespace Control.Tests.Unit.Deployment;

/// <summary>
/// Демо-телеметрия (BL-46) рисует вымышленные данные ТПА: включать её может только демо-VPS.
/// </summary>
public class DemoTelemetryComposeTests
{
    private const string DemoCompose = "deploy/demo/package/docker-compose.yml";

    [Fact]
    public void Demo_compose_enables_telemetry()
    {
        var compose = File.ReadAllText(Path.Combine(FindRepoRoot(), DemoCompose));

        compose.Should().MatchRegex(@"(?m)^      DemoTelemetry__Enabled: ""true""\r?$");
    }

    [Fact]
    public void Other_composes_do_not_mention_telemetry()
    {
        var root = FindRepoRoot();
        var composes = Directory.GetFiles(Path.Combine(root, "deploy/pzp/package"), "*.yml")
            .Concat(Directory.GetFiles(Path.Combine(root, "deploy/smoke-test/package"), "*.yml"))
            .Append(Path.Combine(root, "docker-compose.dev.yml"))
            .ToList();

        composes.Should().HaveCountGreaterThan(2);
        foreach (var compose in composes)
            File.ReadAllText(compose).Should().NotContain("DemoTelemetry", $"{compose} — не демо-VPS");
    }

    [Fact]
    public void Telemetry_is_disabled_by_default()
    {
        using var settings = ReadSettings("appsettings.json");

        settings.RootElement.GetProperty("DemoTelemetry").GetProperty("Enabled").GetBoolean().Should().BeFalse();

        using var development = ReadSettings("appsettings.Development.json");
        development.RootElement.TryGetProperty("DemoTelemetry", out _).Should().BeFalse();
    }

    private static JsonDocument ReadSettings(string file) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), "Control.API", file)));

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Control.sln")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root from the test output directory.");
    }
}
