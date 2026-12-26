using Microsoft.AspNetCore.Identity;
using Control.Core.Enums;

namespace Control.Core.Entities;

// Используем IdentityUser для безопасного хранения паролей
public class User : IdentityUser
{
    public string FullName { get; set; } = string.Empty;
    public Control.Core.Enums.UserRole Role { get; set; } = Control.Core.Enums.UserRole.Observer;
    public string? EmployeeId { get; set; } // Табельный номер
    public string? Qualification { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public ICollection<ShiftTask> AssignedTasks { get; set; } = new List<ShiftTask>();
    public ICollection<Event> Events { get; set; } = new List<Event>();
}