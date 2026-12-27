namespace Control.Core.Interfaces;

/// <summary>Открывает и закрывает автоматический простой ТПА по его текущему статусу.</summary>
public interface IAutoDowntimeService
{
    /// <summary>
    /// Одна проверка ТПА: статус берётся из <see cref="IImmStatusCache"/>, решение — <c>DowntimeDecision</c>.
    /// Вызывается при смене статуса (конвейер MQTT) и периодически (<c>DowntimeDetectionWorker</c>).
    /// </summary>
    Task EvaluateAsync(Guid immId, CancellationToken ct = default);
}
