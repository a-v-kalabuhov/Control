using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wintime.Control.Core.DTOs.Licensing;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Licensing;

namespace Wintime.Control.API.Controllers;

/// <summary>Лицензии коннекторов (CONN-04, 8.2–8.3). Только Manager/Admin.</summary>
[ApiController]
[Route("api/settings/licensing")]
[Authorize(Policy = "ManagerOrAdmin")]
public class LicensingController(ILicensingService licensing) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<LicensingStateDto>> Get(CancellationToken ct) => Ok(await licensing.GetAsync(ct));

    [HttpPost("usr-modbus/preview")]
    [RequestSizeLimit(LicensingConstants.MaxUploadBytes + 16_384)]
    public async Task<ActionResult<LicensePreviewDto>> Preview(IFormFile? file, CancellationToken ct)
    {
        var (token, error) = await ReadAsync(file, ct);
        if (error is not null) return BadRequest(new { message = error });
        return Ok(await licensing.PreviewAsync(token!, ct));
    }

    [HttpPut("usr-modbus")]
    [RequestSizeLimit(LicensingConstants.MaxUploadBytes + 16_384)]
    public async Task<ActionResult<LicensingStateDto>> Confirm(IFormFile? file,
        [FromForm] string? candidateTokenSha256, [FromForm] string? baseTokenSha256, CancellationToken ct)
    {
        var (token, error) = await ReadAsync(file, ct);
        if (error is not null) return BadRequest(new { message = error });
        if (string.IsNullOrWhiteSpace(candidateTokenSha256))
            return BadRequest(new { message = "candidateTokenSha256 обязателен" });

        var r = await licensing.ConfirmAsync(token!, candidateTokenSha256, baseTokenSha256,
            User.FindFirst(ClaimTypes.NameIdentifier)?.Value, ct);
        return r.Outcome switch
        {
            ConfirmLicenseOutcome.Ok => Ok(r.State),
            ConfirmLicenseOutcome.PreviewMismatch => Conflict(new { code = "licensePreviewMismatch", message = r.Message }),
            _ => BadRequest(new { message = r.Message }),
        };
    }

    private static async Task<(string? Token, string? Error)> ReadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return (null, "Файл лицензии не передан");
        if (file.Length > LicensingConstants.MaxUploadBytes) return (null, "Файл лицензии больше 64 КиБ");
        using var reader = new StreamReader(file.OpenReadStream(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
        return (await reader.ReadToEndAsync(ct), null);
    }
}
