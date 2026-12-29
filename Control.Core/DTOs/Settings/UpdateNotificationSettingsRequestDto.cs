namespace Control.Core.DTOs.Settings;

public class UpdateNotificationSettingsRequestDto
{
    public int RetentionDays { get; set; }
    public int SetupOutputThresholdMinutes { get; set; }
}
