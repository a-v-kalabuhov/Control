namespace Wintime.Control.Core.DTOs.Imm;

public class CreateImmRequestDto
{
    /// <summary>Необязательный стабильный ID (CONN-04): null — автогенерация. Guid.Empty — 400.</summary>
    public Guid? Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? InventoryNumber { get; set; }
    public string? ConnectorAlias { get; set; }
    public DateTime? CommissioningDate { get; set; }
    public Guid TemplateId { get; set; }
}