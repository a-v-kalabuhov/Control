using System.ComponentModel.DataAnnotations;
using Control.Core.Entities;
using Control.Core.Enums;

namespace Control.Core.DTOs.MobileDevices;

/// <summary>Устройство в списке руководителя: без отпечатка ключа и идентификатора сессии.</summary>
public class MobileDeviceDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string OsVersion { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public MobileDeviceStatus Status { get; set; }
    public string RequestedBy { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string? StatusChangedBy { get; set; }
    public DateTime? StatusChangedAt { get; set; }
    public string LastUser { get; set; } = string.Empty;
    public DateTime SignedInAt { get; set; }
    public bool IsSignedIn { get; set; }
    public DateTime LastSeenAt { get; set; }
}

public class UpdateMobileDeviceNoteRequestDto
{
    [StringLength(MobileDevice.NoteMaxLength)]
    public string? Note { get; set; }
}

public class MobileDevicesPendingCountDto
{
    public int Count { get; set; }
}
