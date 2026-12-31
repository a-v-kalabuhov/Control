using FluentAssertions;
using Control.Core.MobileDevices;
using Xunit;

namespace Control.Tests.Unit.MobileDevices;

public class MobileDeviceTextTests
{
    [Theory]
    [InlineData(null, "", 100)]
    [InlineData("  Pixel 7 ", "Pixel 7", 100)]
    [InlineData("Pix\0el\n7", "Pixel7", 100)]
    [InlineData("abcdef", "abcd", 4)]
    [InlineData("abc😀", "abc", 4)]     // эмодзи — два char, половина не остаётся
    public void Normalize_fits_column(string? value, string expected, int maxLength) =>
        MobileDeviceText.Normalize(value, maxLength).Should().Be(expected);
}
