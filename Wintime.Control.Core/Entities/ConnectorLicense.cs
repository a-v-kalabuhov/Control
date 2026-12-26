namespace Wintime.Control.Core.Entities;

/// <summary>
/// Текущая лицензия коннектора (CONN-04, 8.1): исходный compact JWT. Claims не дублируются,
/// истории нет; Valid/Blocked вычисляется при каждом чтении.
/// </summary>
public class ConnectorLicense
{
    public string ConnectorType { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public DateTime UploadedAtUtc { get; set; }
    public string? UploadedById { get; set; }
}
