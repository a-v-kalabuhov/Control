using System.Collections.Concurrent;

namespace Control.Infrastructure.Services;

/// <summary>
/// Очередь на открытие и закрытие простоя одного ТПА. Конвейер MQTT, фоновый воркер и наладчик действуют
/// независимо; без блокировки двое могли бы не увидеть открытого простоя и создать два.
/// API — единственный экземпляр, межпроцессная блокировка не нужна.
/// </summary>
public static class DowntimeGate
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();

    public static async Task<IDisposable> AcquireAsync(Guid immId, CancellationToken ct = default)
    {
        var gate = Gates.GetOrAdd(immId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
