using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Wintime.Control.Core.Entities;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Migrations;

/// <summary>
/// CONN-04, 8.1: при каждом запуске требует валидный непустой Installation:Id. Нет строки — создаёт;
/// совпадает — продолжает; не совпадает/нет/невалиден — ошибка без перезаписи и fallback.
/// </summary>
public static class InstallationIdInitializer
{
    public const string ConfigKey = "Installation:Id";

    /// <summary>Проверяет формат Installation:Id (без обращения к БД), чтобы runner мог упасть до миграций.</summary>
    public static bool TryGetConfiguredId(IConfiguration configuration, ILogger logger, out Guid id)
    {
        if (Guid.TryParseExact(configuration[ConfigKey], "D", out id) && id != Guid.Empty) return true;
        logger.LogError("{Key} (Installation__Id / INSTALLATION_ID) обязателен: непустой GUID. " +
                        "Сгенерируйте один раз и храните в постоянном .env.", ConfigKey);
        return false;
    }

    public static async Task<int> EnsureAsync(ControlDbContext db, IConfiguration configuration, ILogger logger,
        CancellationToken ct)
    {
        if (!TryGetConfiguredId(configuration, logger, out var expected)) return 1;

        var row = await db.InstallationSettings.SingleOrDefaultAsync(ct);
        if (row is null)
        {
            db.InstallationSettings.Add(new InstallationSettings { InstallationId = expected });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("InstallationId сохранён: {Id}", expected);
            return 0;
        }

        if (row.InstallationId != expected)
        {
            logger.LogError("INSTALLATION_ID {Configured} не совпадает с ID базы {Stored}. Верните исходный " +
                            "INSTALLATION_ID; другой ID означает новую установку и новую лицензию.",
                expected, row.InstallationId);
            return 1;
        }
        return 0;
    }
}
