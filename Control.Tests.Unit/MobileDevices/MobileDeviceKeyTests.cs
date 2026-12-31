using FluentAssertions;
using Control.Core.MobileDevices;
using Xunit;

namespace Control.Tests.Unit.MobileDevices;

public class MobileDeviceKeyTests
{
    [Fact]
    public void Hash_is_lowercase_sha256_of_utf8()
    {
        MobileDeviceKey.Hash("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }
}
