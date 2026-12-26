using FluentAssertions;
using Wintime.Control.Infrastructure.Licensing;
using Xunit;

namespace Wintime.Control.Tests.Unit.Licensing;

public class LicenseTokenNormalizerTests
{
    [Theory]
    [InlineData("\uFEFFabc.def.ghi\r\n")]
    [InlineData("  abc.def.ghi  ")]
    [InlineData("abc.def.ghi")]
    public void BomAndOuterWhitespace_Removed(string raw) =>
        LicenseTokenNormalizer.Normalize(raw).Should().Be("abc.def.ghi");

    [Fact]
    public void InnerContent_Unchanged() =>
        LicenseTokenNormalizer.Normalize(" a b ").Should().Be("a b");

    [Fact]
    public void Sha256_IsLowerHexOfNormalized() =>
        LicenseTokenNormalizer.Sha256Hex("abc").Should()
            .Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
}