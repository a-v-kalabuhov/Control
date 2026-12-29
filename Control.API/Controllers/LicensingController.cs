using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Control.Core.Constants;
using Control.Core.DTOs.Licensing;
using Control.Core.Interfaces;
using Control.Infrastructure.Licensing;

namespace Control.API.Controllers;

/// <summary>Лицензии коннекторов по типам (CONN-04, 8.2–8.3; CONN-07, 8.2). Только Manager/Admin.</summary>
[ApiController]
[Route("api/settings/licensing")]
[Authorize(Policy = "ManagerOrAdmin")]
public class LicensingController(ILicensingService licensing) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<LicensingOverviewDto>> Get(CancellationToken ct) => Ok(await licensing.GetAsync(ct));

    [HttpPost("{connectorType}/preview")]
    [RequestSizeLimit(LicensingConstants.MaxUploadBytes + 16_384)]
    public async Task<ActionResult<LicensePreviewDto>> Preview(string connectorType, IFormFile? file, CancellationToken ct)
    {
        if (LicensedConnectorTypes.Find(connectorType) is null) return UnknownType();
        var (token, error) = await ReadAsync(file, ct);
        if (error is not null) return BadRequest(new { message = error });
        return Ok(await licensing.PreviewAsync(connectorType, token!, ct));
    }

    [HttpPut("{connectorType}")]
    [RequestSizeLimit(LicensingConstants.MaxUploadBytes + 16_384)]
    public async Task<ActionResult<ConnectorLicenseStateDto>> Confirm(string connectorType, IFormFile? file,
        [FromForm] string? candidateTokenSha256, [FromForm] string? baseTokenSha256, CancellationToken ct)
    {
        if (LicensedConnectorTypes.Find(connectorType) is null) return UnknownType();
        var (token, error) = await ReadAsync(file, ct);
        if (error is not null) return BadRequest(new { message = error });
        if (string.IsNullOrWhiteSpace(candidateTokenSha256))
            return BadRequest(new { message = "candidateTokenSha256 обязателен" });

        var r = await licensing.ConfirmAsync(connectorType, token!, candidateTokenSha256, baseTokenSha256,
            User.FindFirst(ClaimTypes.NameIdentifier)?.Value, ct);
        return r.Outcome switch
        {
            ConfirmLicenseOutcome.Ok => Ok(r.State),
            ConfirmLicenseOutcome.PreviewMismatch => Conflict(new { code = "licensePreviewMismatch", message = r.Message }),
            _ => BadRequest(new { message = r.Message }),
        };
    }

    private NotFoundObjectResult UnknownType() => NotFound(new { message = "Неизвестный тип коннектора" });

    private static async Task<(string? Token, string? Error)> ReadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return (null, "Файл лицензии не передан");
        if (file.Length > LicensingConstants.MaxUploadBytes) return (null, "Файл лицензии больше 64 КиБ");
        using var reader = new StreamReader(file.OpenReadStream(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
        return (await reader.ReadToEndAsync(ct), null);
    }
}
