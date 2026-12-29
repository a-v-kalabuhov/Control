using FluentAssertions;
using Control.Core.Constants;
using Xunit;

namespace Control.Tests.Unit.Licensing;

public class LicensedConnectorTypesTests
{
    [Fact]
    public void All_IsOrderedList_WithNamesAndTemplateConfigFlag()
    {
        var all = LicensedConnectorTypes.All;

        all.Select(t => t.Code).Should().Equal("usr-modbus", "kemro-opc", "opc-ua");
        all.Select(t => t.DisplayName).Should().Equal("USR-Modbus", "KEBA", "OPC UA");
        all.Select(t => t.SendsTemplateConfig).Should().Equal(false, true, true);
    }

    [Fact]
    public void Find_ReturnsTypeByExactCode()
    {
        LicensedConnectorTypes.Find("kemro-opc").Should().BeSameAs(LicensedConnectorTypes.All[1]);
    }

    [Theory]
    [InlineData("KEMRO-OPC")]
    [InlineData("modbus")]
    [InlineData(null)]
    public void Find_UnknownCode_ReturnsNull(string? code)
    {
        LicensedConnectorTypes.Find(code).Should().BeNull();
    }
}
