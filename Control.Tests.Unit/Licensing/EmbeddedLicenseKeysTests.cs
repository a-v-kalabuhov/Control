using FluentAssertions;
using Control.Infrastructure.Licensing;
using Xunit;

namespace Control.Tests.Unit.Licensing;

public class EmbeddedLicenseKeysTests
{
    [Fact]
    public void EmbeddedSet_IsExactlyThreeProductionKeys()
    {
        EmbeddedLicenseKeys.All.Select(k => (k.Kid, k.ConnectorType, k.SpkiBase64)).Should().Equal(
            ("control-usr-modbus-2026-1", "usr-modbus", "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE4D5jELlZCo93iwZ8JObXB3ibbE5BuzL+VcjVBBtLvoEkSq8OVKMWIgqNR6nTh9Nqyx3kA36SAVa5ayFLd6olpQ=="),
            ("control-kemro-opc-2026-1", "kemro-opc", "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEwiqST3QWEkKWalJDsDLFHU+jR5oeqsPetOcrPq6dbgv5CmL/OxxWd8hldjyb05aXFzS1zPjNwGBeOTalLltF/g=="),
            ("control-opc-ua-2026-1", "opc-ua", "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAERFo54roAUQwjjkj1QQeHVGIuW/9GE7JA9tK53333jZYwSbhvz2LRQRmGevwtfbHyCBFViqZL9B4lAQ0X7/gQ3A=="));
        EmbeddedLicenseKeys.CreateRing().Kids.Should().HaveCount(3);
    }

    [Theory]
    [InlineData("valid-old-key")]
    [InlineData("valid-kemro-opc")]
    [InlineData("valid-opc-ua")]
    public void ProductionValidator_RejectsTestSignedLicense(string vector)
    {
        var file = TestVectorFile.Load();
        var valid = file.Vectors.Single(v => v.Name == vector);
        new LicenseTokenValidator(EmbeddedLicenseKeys.CreateRing())
            .Validate(valid.Token, valid.ExpectedConnectorType, file.InstallationId, valid.NowUtc).Status
            .Should().Be(LicenseTokenStatus.Invalid);
    }
}
