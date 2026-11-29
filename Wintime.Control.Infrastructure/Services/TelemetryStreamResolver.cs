using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Infrastructure.Services;

/// <summary>
/// Singleton: кеш (ImmId, ParameterName, Ordinal) → StreamId живёт весь процесс.
/// Контекст БД создаётся через scope только при промахе кеша.
/// </summary>
public sealed class TelemetryStreamResolver : ITelemetryStreamResolver
{
    private readonly record struct StreamKey(Guid ImmId, string ParameterName);

    private readonly ConcurrentDictionary<StreamKey, int> _cache = new();
    private readonly IServiceScopeFactory _scopeFactory;

    public TelemetryStreamResolver(IServiceScopeFactory scopeFactory) => _scopeFactory = scopeFactory;

    public async Task<IReadOnlyDictionary<string, int>> ResolveForWriteAsync(
        Guid immId, IReadOnlyCollection<string> parameterNames, CancellationToken ct = default)
    {
        var (resolved, missing) = ResolveFromCache(immId, parameterNames);
        if (missing.Count == 0)
            return resolved;

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        await LoadExistingAsync(db, immId, missing, resolved, ct);

        var toCreate = missing.Where(name => !resolved.ContainsKey(name)).ToArray();
        if (toCreate.Length > 0)
        {
            // Распределённая блокировка не нужна: гонки между процессами разрешает
            // уникальное ограничение (ImmId, ParameterName) + повторное чтение.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "TelemetryStreams" ("ImmId", "ParameterName")
                SELECT {immId}, name FROM unnest({toCreate}) AS names(name)
                ON CONFLICT ("ImmId", "ParameterName") DO NOTHING
                """, ct);
            await LoadExistingAsync(db, immId, toCreate, resolved, ct);
        }

        return resolved;
    }

    public async Task<IReadOnlyDictionary<string, int>> ResolveForReadAsync(
        Guid immId, IReadOnlyCollection<string> parameterNames, CancellationToken ct = default)
    {
        var (resolved, missing) = ResolveFromCache(immId, parameterNames);
        if (missing.Count == 0)
            return resolved;

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        await LoadExistingAsync(db, immId, missing, resolved, ct);
        return resolved;
    }

    private (Dictionary<string, int> Resolved, List<string> Missing) ResolveFromCache(
        Guid immId, IReadOnlyCollection<string> parameterNames)
    {
        var resolved = new Dictionary<string, int>(parameterNames.Count, StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var name in parameterNames)
        {
            if (resolved.ContainsKey(name) || missing.Contains(name, StringComparer.Ordinal))
                continue;
            if (_cache.TryGetValue(new StreamKey(immId, name), out var cached))
                resolved[name] = cached;
            else
                missing.Add(name);
        }
        return (resolved, missing);
    }

    // Кешируется только положительный результат: поток, созданный другим экземпляром
    // приложения позже, будет найден при следующем обращении (нет отрицательного кеша).
    private async Task LoadExistingAsync(
        ControlDbContext db, Guid immId, IReadOnlyCollection<string> names,
        Dictionary<string, int> resolved, CancellationToken ct)
    {
        var found = await db.TelemetryStreams
            .Where(s => s.ImmId == immId && names.Contains(s.ParameterName))
            .Select(s => new KeyValuePair<string, int>(s.ParameterName, s.Id))
            .ToListAsync(ct);
        foreach (var (name, id) in found)
        {
            resolved[name] = id;
            _cache[new StreamKey(immId, name)] = id;
        }
    }
}
