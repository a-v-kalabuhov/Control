using FluentAssertions;
using Control.Infrastructure.Licensing;
using Xunit;

namespace Control.Tests.Unit.Licensing;

public class LicenseKeyRingTests
{
    [Fact]
    public void UnknownConnectorType_Throws()
    {
        var spki = EmbeddedLicenseKeys.All[0].SpkiBase64;

        var act = () => new LicenseKeyRing([new TrustedLicenseKey("k", "ES256", "modbus", spki)]);

        act.Should().Throw<ArgumentException>().WithMessage("*'modbus'*");
    }
}
