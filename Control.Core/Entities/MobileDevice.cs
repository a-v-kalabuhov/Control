using Control.Core.Enums;

namespace Control.Core.Entities;

/// <summary>Мобильное устройство (BL-86): отпечаток ключа, статус допуска и текущая сессия.</summary>
public class MobileDevice
{
    public const int NameMaxLength = 100;
    public const int VersionMaxLength = 50;
    public const int NoteMaxLength = 200;

    public Guid Id { get; set; }
    /// <summary>SHA-256 ключа устройства (hex); сам ключ не хранится.</summary>
    public string KeyHash { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string OsVersion { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    /// <summary>Пишет только руководитель.</summary>
    public string Note { get; set; } = string.Empty;
    public MobileDeviceStatus Status { get; set; }
    public string RequestedById { get; set; } = string.Empty;
    public User RequestedBy { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public string? StatusChangedById { get; set; }
    public User? StatusChangedBy { get; set; }
    public DateTime? StatusChangedAt { get; set; }
    public string LastUserId { get; set; } = string.Empty;
    public User LastUser { get; set; } = null!;
    public DateTime SignedInAt { get; set; }
    /// <summary>Пусто, когда действующей сессии нет.</summary>
    public Guid? SessionId { get; set; }
    public DateTime LastSeenAt { get; set; }
}
