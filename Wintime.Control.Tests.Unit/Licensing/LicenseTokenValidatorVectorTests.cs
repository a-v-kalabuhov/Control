using FluentAssertions;
using Wintime.Control.Infrastructure.Licensing;
using Xunit;

namespace Wintime.Control.Tests.Unit.Licensing;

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

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Vector_MatchesExpectation(TestVector v)
    {
        var ring = new LicenseKeyRing(File.Keys.Where(k => v.TrustedKids.Contains(k.Kid))
            .Select(k => new TrustedLicenseKey(k.Kid, k.Algorithm, k.Spki)));
        var r = new LicenseTokenValidator(ring).Validate(v.Token, File.InstallationId, v.NowUtc);

        r.Status.ToString().Should().Be(v.ExpectedStatus);
        r.SignatureVerified.Should().Be(v.ExpectedSignatureVerified);
        if (v.ExpectedExpUtc is { } exp) r.Claims!.ExpiresAt.Should().Be(exp);
        if (v.ExpectedLicensedImmIds is { } ids) r.Claims!.LicensedImmIds.Should().Equal(ids);
    }
}