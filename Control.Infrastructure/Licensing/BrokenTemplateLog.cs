using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Control.Infrastructure.Licensing;

/// <summary>
/// Пишет в журнал, почему шаблон ТПА ушёл коннектору как null, — один раз, пока причина не изменится.
/// Singleton: bootstrap приходит каждые 60 с, а сервис, который его собирает, scoped.
/// </summary>
public sealed class BrokenTemplateLog(ILogger<BrokenTemplateLog> logger)
{
    private readonly ConcurrentDictionary<Guid, string> _reasons = new();

    /// <param name="immId">ТПА.</param>
    /// <param name="immName">Имя ТПА для записи в журнале.</param>
    /// <param name="reason">Причина или null, если шаблон исправен.</param>
    public void Report(Guid immId, string immName, string? reason)
    {
        if (reason is null)
        {
            _reasons.TryRemove(immId, out _);
            return;
        }

        var changed = _reasons.TryGetValue(immId, out var previous)
            ? previous != reason && _reasons.TryUpdate(immId, reason, previous)
            : _reasons.TryAdd(immId, reason);
        if (changed)
            logger.LogWarning("ТПА «{ImmName}» ({ImmId}): templateConfig отправлен коннектору как null — {Reason}",
                immName, immId, reason);
    }
}
