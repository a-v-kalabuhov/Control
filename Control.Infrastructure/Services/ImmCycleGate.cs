using System.Collections.Concurrent;

namespace Control.Infrastructure.Services;

/// <summary>
/// BL-21: очередь на изменение циклов и выработки одного ТПА. Конвейер MQTT и действия пользователей идут
/// независимо; без блокировки цикл мог бы записаться по уже устаревшему статусу задания, а выпуск — затереться.
/// Держатели: конвейер MQTT (<c>CycleProcessingHandler</c>), наладка (<c>SetupService</c>: завершение, отмена,
/// закрытие задания, правка годных), правка и завершение задания (<c>TasksController</c>, включая пересчёт
/// гнёздности), ретро-привязка эпизода с откатом прежней (<c>UnplannedRunController</c>).
/// Блокировка не реентерабельна: берёт её только внешний уровень, повторный захват того же ТПА зависнет.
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
