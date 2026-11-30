namespace Wintime.Control.Core.Interfaces;

/// <summary>
/// Разрешает пары «ТПА + сигнал» в компактный StreamId справочника TelemetryStreams (PZP-39).
/// Потоки неизменяемы и не удаляются — положительный результат кешируется постоянно,
/// отрицательный не кешируется.
/// </summary>
public interface ITelemetryStreamResolver
{
    /// <summary>Для записи: лениво создаёт отсутствующие потоки (гонки разрешает уникальное ограничение).</summary>
    Task<IReadOnlyDictionary<string, int>> ResolveForWriteAsync(
        Guid immId, IReadOnlyCollection<string> parameterNames, CancellationToken ct = default);

    /// <summary>Для чтения: только ищет существующие потоки; отсутствие потока = пустой сигнал.</summary>
    Task<IReadOnlyDictionary<string, int>> ResolveForReadAsync(
        Guid immId, IReadOnlyCollection<string> parameterNames, CancellationToken ct = default);
}
