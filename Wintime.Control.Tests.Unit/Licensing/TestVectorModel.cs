// Копия Wintime.Connector.UsrModbus.Licensing (CONN-04, фаза 1). Менять синхронно в обоих репозиториях; совпадение проверяют общие тест-векторы.
using System.Text.Json;

namespace Wintime.Control.Tests.Unit.Licensing;

public sealed record TestVectorKey(string Kid, string Algorithm, string Spki);

public sealed record TestVector(string Name, string Token, string[] TrustedKids, DateTimeOffset NowUtc,
    string ExpectedStatus, bool ExpectedSignatureVerified, DateTimeOffset? ExpectedExpUtc,
    Guid[]? ExpectedLicensedImmIds)
{
    public override string ToString() => Name; // имя в выводе xUnit
}

public sealed record TestVectorFile(int SchemaVersion, Guid InstallationId, TestVectorKey[] Keys, TestVector[] Vectors)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static TestVectorFile Load() => JsonSerializer.Deserialize<TestVectorFile>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Licensing", "TestVectors", "license-test-vectors.json")), Options)!;
}
