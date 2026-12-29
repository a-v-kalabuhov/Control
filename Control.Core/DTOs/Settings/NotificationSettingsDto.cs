namespace Control.Core.DTOs.Settings;

public class NotificationSettingsDto
{
    public int RetentionDays { get; set; }
    public int SetupOutputThresholdMinutes { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
