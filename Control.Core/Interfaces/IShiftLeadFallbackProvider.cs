using Control.Core.Policies;

namespace Control.Core.Interfaces;

public interface IShiftLeadFallbackProvider
{
    Task<ShiftLeadFallbackSnapshot> GetAsync(CancellationToken ct);
}
