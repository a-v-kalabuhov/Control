using FluentAssertions;
using Wintime.Control.Core.Policies;
using Xunit;

namespace Wintime.Control.Tests.Unit.Licensing;

public class LicenseTermTests
{
    private static readonly DateTimeOffset Exp = new(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(3));

    [Fact]
    public void ExactlyFourteenDays_IsExpiringSoon_14() =>
        LicenseTerm.Compute(Exp, Exp.AddDays(-14)).Should().Be((true, 14));

    [Fact]
    public void JustOverFourteenDays_NotExpiringSoon() =>
        LicenseTerm.Compute(Exp, Exp.AddDays(-14).AddTicks(-1)).Should().Be((false, 15));

    [Fact]
    public void LessThan24Hours_Is1() =>
        LicenseTerm.Compute(Exp, Exp.AddHours(-1)).Should().Be((true, 1));

    [Fact]
    public void AtOrAfterExp_Throws() =>
        FluentActions.Invoking(() => LicenseTerm.Compute(Exp, Exp)).Should().Throw<ArgumentOutOfRangeException>();
}