// Своя реализация правил лицензии; согласованность с закрытым пакетом коннекторов проверяют общие тест-векторы (ADR-0046).
using System.Text.Json;

namespace Control.Tests.Unit.Licensing;

public sealed record TestVectorKey(string Kid, string Algorithm, string ConnectorType, string Spki);

public sealed record TestVector(string Name, string Token, string[] TrustedKids, DateTimeOffset NowUtc,
    string ExpectedStatus, bool ExpectedSignatureVerified, DateTimeOffset? ExpectedExpUtc,
    Guid[]? ExpectedLicensedImmIds, string ExpectedConnectorType)
{
    public override string ToString() => Name; // имя в выводе xUnit
}

public sealed record TestVectorFile(int SchemaVersion, Guid InstallationId, TestVectorKey[] Keys, TestVector[] Vectors)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static TestVectorFile Load() => JsonSerializer.Deserialize<TestVectorFile>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Licensing", "TestVectors", "license-test-vectors.json")), Options)!;
}
