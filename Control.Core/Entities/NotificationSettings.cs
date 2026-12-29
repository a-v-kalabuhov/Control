using Control.Core.Exceptions;

namespace Control.Core.Entities;

/// <summary>Настройки уведомлений (MUN-09, ADR-0015): одна строка, <c>Id = 1</c>.</summary>
public class NotificationSettings
{
    public const int SingletonId = 1;
    public const int DefaultRetentionDays = 90;
    public const int DefaultSetupOutputThresholdMinutes = 30;

    public int Id { get; set; } = SingletonId;
    public int RetentionDays { get; set; } = DefaultRetentionDays;
    public int SetupOutputThresholdMinutes { get; set; } = DefaultSetupOutputThresholdMinutes;
    /// <summary>
    /// Нижняя граница начала случаев: всё, что началось раньше, уведомлений не даёт.
    /// Ставится миграцией (без залпа при внедрении) и сдвигается при увеличении срока хранения.
    /// </summary>
    public DateTime? CasesFrom { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedById { get; set; }

    /// <summary>Позднее из <see cref="CasesFrom"/> и границы срока хранения.</summary>
    public DateTime HorizonUtc(DateTime nowUtc)
    {
        var retentionBoundary = nowUtc.AddDays(-RetentionDays);
        return CasesFrom is DateTime from && from > retentionBoundary ? from : retentionBoundary;
    }

    public void Update(int retentionDays, int setupOutputThresholdMinutes, string? userId, DateTime nowUtc)
    {
        if (retentionDays is < 1 or > 365)
            throw new DomainException("Срок хранения уведомлений должен быть от 1 до 365 дней");
        if (setupOutputThresholdMinutes is < 5 or > 240)
            throw new DomainException("Порог выпуска в наладке должен быть от 5 до 240 минут");

        // Уведомления старше прежней границы уже удалены: их случаи не должны вернуться.
        if (retentionDays > RetentionDays)
            CasesFrom = HorizonUtc(nowUtc);

        RetentionDays = retentionDays;
        SetupOutputThresholdMinutes = setupOutputThresholdMinutes;
        UpdatedAt = nowUtc;
        UpdatedById = userId;
    }
}
