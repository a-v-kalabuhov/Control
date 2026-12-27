using Control.Core.Constants;
using Control.Core.Enums;

namespace Control.Core.Policies;

public enum DowntimeAction { None, Open, Close }

public readonly record struct DowntimeOutcome(DowntimeAction Action, DateTime At);

/// <summary>
/// Решение об автоматическом простое для одного ТПА на момент опроса воркера.
/// Открывает простой, если задание InProgress и сырой статус не-Auto и не-Offline дольше порога
/// (обрыв связи — не простой, ADR-0021); закрывает открытый авто-простой при возврате в Auto
/// или выходе задания из InProgress (при Offline открытый простой не закрывается).
/// Порог отсчитывается от начала остановки, а не от смены статуса (ADR-0042).
/// </summary>
public static class DowntimeDecision
{
    public static DowntimeOutcome Evaluate(
        string rawStatus,
        DateTime statusSinceUtc,
        DateTime nowUtc,
        ActiveTaskStatus task,
        DateTime? taskStartedAtUtc,
        bool hasOpenAutoDowntime,
        bool hasOpenManualDowntime,
        int thresholdSeconds,
        DateTime? stopSinceUtc = null)
    {
        bool isAuto = rawStatus == ImmStatus.Auto;
        bool productionActive = task == ActiveTaskStatus.InProgress;
        bool isOffline = rawStatus == ImmStatus.Offline;

        // Закрытие: только открытый АВТО-простой когда-либо закрывается воркером.
        // Производство возобновилось (isAuto) -> закрываем в statusSinceUtc (момент возврата в Auto).
        // Задание вышло из InProgress, пока всё ещё не в Auto (!productionActive) -> момент выхода
        // не зафиксирован в кеше статусов, поэтому используем nowUtc (никогда не раньше начала простоя).
        if (hasOpenAutoDowntime && (isAuto || !productionActive))
        {
            var endAt = isAuto ? statusSinceUtc : nowUtc;
            return new DowntimeOutcome(DowntimeAction.Close, endAt);
        }

        // Открытие: производство идёт, статус не-Auto и не-Offline дольше порога, и НЕТ открытого
        // простоя ЛЮБОГО вида (ни авто, ни ручного). Обрыв связи — не простой (ADR-0021).
        if (productionActive && !isAuto && !isOffline && !hasOpenAutoDowntime && !hasOpenManualDowntime)
        {
            var stopSince = stopSinceUtc ?? statusSinceUtc;
            var start = taskStartedAtUtc.HasValue && taskStartedAtUtc.Value > stopSince
                ? taskStartedAtUtc.Value
                : stopSince;

            if ((nowUtc - start).TotalSeconds >= thresholdSeconds)
                return new DowntimeOutcome(DowntimeAction.Open, start);
        }

        return new DowntimeOutcome(DowntimeAction.None, default);
    }
}
