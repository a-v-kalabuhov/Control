using FluentAssertions;
using Control.Infrastructure.Licensing;
using Xunit;

namespace Control.Tests.Unit.Licensing;

/// <summary>Те же тест-векторы, что у коннектора: одно поведение валидатора в обоих приложениях.</summary>
public class LicenseTokenValidatorVectorTests
{
    private static readonly TestVectorFile File = TestVectorFile.Load();

    public static TheoryData<TestVector> Vectors()
    {
        var d = new TheoryData<TestVector>();
        foreach (var v in File.Vectors) d.Add(v);
        return d;
    }

    [Fact]
    public void VectorFile_IsSchema2_WithAllVectors()
    {
        File.SchemaVersion.Should().Be(2);
        File.Vectors.Should().HaveCount(56);
    }

    [Theory]
    [InlineData("foreign-kemro-opc-expected-usr-modbus", true, "Лицензия для коннектора 'kemro-opc', ожидается 'usr-modbus'.")]
    [InlineData("key-usr-modbus-claims-kemro-opc", false, "Ключ 'test-old' предназначен для 'usr-modbus', а connector_type = 'kemro-opc'.")]
    public void TypeMismatch_ReasonNamesBothTypes(string vector, bool authentic, string reason)
    {
        var r = Validate(File.Vectors.Single(v => v.Name == vector));

        r.Status.Should().Be(LicenseTokenStatus.Invalid);
        (r.Claims is not null).Should().Be(authentic);
        r.Reason.Should().Be(reason);
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Vector_MatchesExpectation(TestVector v)
    {
        var r = Validate(v);

        r.Status.ToString().Should().Be(v.ExpectedStatus);
        r.SignatureVerified.Should().Be(v.ExpectedSignatureVerified);
        if (v.ExpectedExpUtc is { } exp) r.Claims!.ExpiresAt.Should().Be(exp);
        if (v.ExpectedLicensedImmIds is { } ids) r.Claims!.LicensedImmIds.Should().Equal(ids);
    }

    private static LicenseCheckResult Validate(TestVector v)
    {
        var ring = new LicenseKeyRing(File.Keys.Where(k => v.TrustedKids.Contains(k.Kid))
            .Select(k => new TrustedLicenseKey(k.Kid, k.Algorithm, k.ConnectorType, k.Spki)));
        return new LicenseTokenValidator(ring).Validate(v.Token, v.ExpectedConnectorType, File.InstallationId, v.NowUtc);
    }
}