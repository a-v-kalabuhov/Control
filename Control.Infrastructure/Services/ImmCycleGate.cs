using System.Collections.Concurrent;

namespace Control.Infrastructure.Services;

/// <summary>
/// BL-21: очередь на изменение циклов и выработки одного ТПА. Конвейер MQTT и операции наладки (завершить,
/// отменить, закрыть) действуют независимо; без блокировки цикл мог бы записаться по уже устаревшему статусу задания.
/// Задание и строки циклов читать только внутри блокировки. API — единственный экземпляр, межпроцессная
/// блокировка не нужна.
/// </summary>
public static class ImmCycleGate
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
