using FluentAssertions;
using Control.Infrastructure.Licensing;
using Xunit;

namespace Control.Tests.Unit.Licensing;

public class EmbeddedLicenseKeysTests
{
    [Fact]
    public void EmbeddedSet_IsValid_AndContainsProductionKid()
    {
        var ring = EmbeddedLicenseKeys.CreateRing();
        ring.Kids.Should().Contain("control-usr-modbus-2026-1");
        EmbeddedLicenseKeys.All.Should().NotContain(k => k.Kid.StartsWith("test-"));
    }

    [Fact]
    public void ProductionValidator_RejectsTestSignedLicense()
    {
        var file = TestVectorFile.Load();
        var valid = file.Vectors.Single(v => v.Name == "valid-old-key");
        new LicenseTokenValidator(EmbeddedLicenseKeys.CreateRing())
            .Validate(valid.Token, file.InstallationId, valid.NowUtc).Status
            .Should().Be(LicenseTokenStatus.Invalid);
    }
}