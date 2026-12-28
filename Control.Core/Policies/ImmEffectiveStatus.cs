using Control.Core.Constants;
using Control.Core.Enums;

namespace Control.Core.Policies;

/// <summary>
/// Чистая функция вычисления эффективного состояния ТПА (правила —
/// docs/invariants/telemetry.md, «Статусы ТПА»). Переиспользуется live-эндпоинтом дашборда и
/// реконструкцией исторического таймлайна (EffectiveStatusTimeline).
/// </summary>
public static class ImmEffectiveStatus
{
    private static readonly string OfflineMode = ImmMode.Normalize(ImmStatus.Offline);

    public static string Resolve(string rawMode, ActiveTaskStatus task,
                                 bool hasOpenDowntime, bool thresholdPassed)
    {
        var mode = ImmMode.Normalize(rawMode);

        // Нет данных — нет ни «Работы», ни «Простоя», ни «Наладки» (ADR-0021, заменяет ADR-0019):
        // «Нет связи» доминирует над заданием, открытым простоем и порогом.
        if (mode == OfflineMode)
            return EffectiveStatus.Offline;

        var isAuto = mode == ImmMode.Auto;

        if (task == ActiveTaskStatus.Setup)
            return EffectiveStatus.Setup;

        if (task == ActiveTaskStatus.InProgress)
        {
            // Записанный простой важнее Auto (ADR-0042): его начало может быть раньше ухода из Auto
            // (прерванный цикл), а ручной простой наладчик ведёт и при работающем автомате.
            if (hasOpenDowntime) return EffectiveStatus.Downtime;
            if (isAuto) return EffectiveStatus.Production;
            if (thresholdPassed) return EffectiveStatus.Downtime;
            return EffectiveStatus.Production; // до порога — «Stopped» растворён в Работу
        }

        // task == None
        return isAuto ? EffectiveStatus.Unplanned : EffectiveStatus.NoTask;
    }
}
