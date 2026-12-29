using FluentAssertions;
using Control.Core.Constants;
using Control.Core.DTOs.Licensing;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Licensing;

public class LicenseWarningPolicyTests
{
    private const string Usr = LicensedConnectorTypes.UsrModbus;
    private static readonly DateTimeOffset Exp = new(2027, 1, 1, 21, 0, 0, TimeSpan.Zero);
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), Ghost = Guid.NewGuid();

    private static LicenseWarningClaims Claims(params Guid[] ids) =>
        new(ids, new DateOnly(2026, 12, 31), "Europe/Moscow", Exp);

    [Theory]
    [InlineData(LicenseStatusKind.Missing)]
    [InlineData(LicenseStatusKind.Invalid)]
    [InlineData(LicenseStatusKind.Expired)]
    [InlineData(LicenseStatusKind.Valid)]
    public void NoActiveUsrModbus_ReturnsNull(LicenseStatusKind status) =>
        LicenseWarningPolicy.Evaluate(Usr, status, status == LicenseStatusKind.Missing ? null : Claims(A), [], Exp.AddDays(-1))
            .Should().BeNull();

    [Fact]
    public void Missing_IsCritical_WithoutClaims()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Missing, null, [A], Exp.AddDays(-1))!;
        w.Should().BeEquivalentTo(new LicenseWarningDto(Usr, "Critical", "Missing", null, null, null, 1, null, false, null));
    }

    [Fact]
    public void Invalid_UntrustedClaims_AreNotUsed()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Invalid, null, [A, B], Exp.AddDays(-1))!;
        w.Reason.Should().Be("Invalid");
        w.ExpiresOn.Should().BeNull();
        w.MaxImms.Should().BeNull();
        w.UnlicensedImmCount.Should().BeNull();
    }

    [Fact]
    public void Invalid_ForeignInstallationAuthentic_ReturnsUnlicensedAsExtra()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Invalid, Claims(A), [A, B], Exp.AddDays(-1))!;
        w.Severity.Should().Be("Critical");
        w.Reason.Should().Be("Invalid");
        w.UnlicensedImmCount.Should().Be(1);
        w.MaxImms.Should().Be(1);
        w.ExpiringSoon.Should().BeFalse();
        w.DaysRemaining.Should().BeNull();
    }

    [Fact]
    public void Expired_AtExactlyExp_IsCritical()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Expired, Claims(A), [A], Exp)!;
        w.Should().BeEquivalentTo(new LicenseWarningDto(Usr, "Critical", "Expired", new DateOnly(2026, 12, 31),
            "Europe/Moscow", 1, 1, 0, false, null));
    }

    [Fact]
    public void Valid_WithoutClaims_ThrowsArgumentException()
    {
        Action act = () => LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Valid, null, [A], Exp.AddDays(-1));
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Valid_AllListed_MoreThan14Days_ReturnsNull() =>
        LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Valid, Claims(A, Ghost), [A], Exp.AddDays(-14).AddTicks(-1))
            .Should().BeNull(); // Ghost (архивный/неизвестный ID) баннер не создаёт

    [Fact]
    public void ExpiringSoon_AtExactly14Days_ReturnsWarning()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Valid, Claims(A), [A], Exp.AddDays(-14))!;
        w.Should().BeEquivalentTo(new LicenseWarningDto(Usr, "Warning", "ExpiringSoon", new DateOnly(2026, 12, 31),
            "Europe/Moscow", 1, 1, 0, true, 14));
    }

    [Fact]
    public void ExpiringSoon_LessThanOneDay_DaysRemainingIsOne() =>
        LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Valid, Claims(A), [A], Exp.AddHours(-23))!
            .DaysRemaining.Should().Be(1);

    [Fact]
    public void UnlicensedImms_Partial_FarExpiry_NoExpiringSoon()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Valid, Claims(A), [A, B], Exp.AddDays(-60))!;
        w.Severity.Should().Be("Warning");
        w.Reason.Should().Be("UnlicensedImms");
        w.UnlicensedImmCount.Should().Be(1);
        w.ConfiguredImmCount.Should().Be(2);
        w.ExpiringSoon.Should().BeFalse();
        w.DaysRemaining.Should().BeNull();
    }

    [Fact]
    public void UnlicensedImms_Full_StaysWarning()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Valid, Claims(Ghost), [A, B], Exp.AddDays(-60))!;
        w.Severity.Should().Be("Warning");
        w.Reason.Should().Be("UnlicensedImms");
        w.UnlicensedImmCount.Should().Be(2);
    }

    [Fact]
    public void UnlicensedImms_TakesPriority_AndCarriesExpiringSoon()
    {
        var w = LicenseWarningPolicy.Evaluate(Usr, LicenseStatusKind.Valid, Claims(A), [A, B], Exp.AddDays(-3))!;
        w.Reason.Should().Be("UnlicensedImms");
        w.ExpiringSoon.Should().BeTrue();
        w.DaysRemaining.Should().Be(3);
    }

    [Fact]
    public void Evaluate_CarriesRequestedType() =>
        LicenseWarningPolicy.Evaluate(LicensedConnectorTypes.OpcUa, LicenseStatusKind.Missing, null, [A], Exp)!
            .ConnectorType.Should().Be(LicensedConnectorTypes.OpcUa);

    [Fact]
    public void Order_CriticalFirst_ThenTypeOrder()
    {
        static LicenseWarningDto W(string type, string severity) =>
            new(type, severity, "Missing", null, null, null, 1, null, false, null);

        var ordered = LicenseWarningPolicy.Order(
        [
            W(LicensedConnectorTypes.UsrModbus, "Warning"),
            W(LicensedConnectorTypes.OpcUa, "Critical"),
            W(LicensedConnectorTypes.KemroOpc, "Critical"),
        ]);

        ordered.Select(w => w.ConnectorType).Should().Equal(
            LicensedConnectorTypes.KemroOpc, LicensedConnectorTypes.OpcUa, LicensedConnectorTypes.UsrModbus);
    }
}
