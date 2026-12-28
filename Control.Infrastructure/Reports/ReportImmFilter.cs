using Control.Core.Entities;
using Control.Core.Enums;

namespace Control.Infrastructure.Reports;

/// <summary>Отбор ТПА для отчётов — по архиву и выбранному списку.</summary>
internal static class ReportImmFilter
{
    internal static IQueryable<Imm> ForReport(this IQueryable<Imm> imms, ArchiveFilter archive,
        IReadOnlyCollection<Guid>? immIds)
    {
        imms = archive switch
        {
            ArchiveFilter.Include => imms,
            ArchiveFilter.Only    => imms.Where(i => !i.IsActive),
            _                     => imms.Where(i => i.IsActive)
        };
        if (immIds is { Count: > 0 })
            imms = imms.Where(i => immIds.Contains(i.Id));
        return imms;
    }
}
