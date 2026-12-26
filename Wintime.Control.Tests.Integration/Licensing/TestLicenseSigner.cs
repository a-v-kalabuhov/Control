using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wintime.Control.Infrastructure.Licensing;

namespace Wintime.Control.Tests.Integration.Licensing;

/// <summary>Подпись лицензий эфемерным тестовым ключом с точным exp (аналог LicenseIssuer.SignRaw из CLI).</summary>
public static class TestLicenseSigner
{
    public static readonly Guid InstallationId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public static readonly LicenseKeyRing Ring = new([new TrustedLicenseKey("it-test", "ES256",
        Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo()))]);

    public static string Issue(DateTimeOffset exp, Guid[] ids, string jti = "lic-it", string? customer = "ООО Тест",
        Guid? installationId = null, string expiresOn = "2026-12-31", string timeZone = "Europe/Moscow")
    {
        var p = new JsonObject
        {
            ["ver"] = 1, ["jti"] = jti, ["installation_id"] = (installationId ?? InstallationId).ToString("D"),
            ["connector_type"] = "usr-modbus",
            ["licensed_imm_ids"] = new JsonArray(ids.Select(i => (JsonNode)i.ToString("D")!).ToArray()),
            ["expires_on"] = expiresOn, ["time_zone"] = timeZone,
            ["exp"] = exp.ToUnixTimeSeconds(), ["iat"] = exp.AddDays(-30).ToUnixTimeSeconds(),
        };
        if (customer is not null) p["customer_name"] = customer;
        var input = Base64Url.Encode(Encoding.UTF8.GetBytes("""{"alg":"ES256","kid":"it-test","typ":"JWT"}""")) + "." +
                    Base64Url.Encode(Encoding.UTF8.GetBytes(p.ToJsonString()));
        return input + "." + Base64Url.Encode(Key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256));
    }
}
