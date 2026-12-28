using Control.Core.Constants;
using Control.Core.Enums;

namespace Control.Core.Policies;

/// <summary>
/// Правила обработки циклов и учёта выпуска по матрице docs/details/Состояния_ТПА.xlsx.
/// Чистые функции: решают, писать ли цикл (ImmCycle) и увеличивать ли выработку задания.
/// </summary>
public static class CycleProcessingPolicy
{
    /// <summary>
    /// Обрабатывать ли смыкание (писать ImmCycle).
    /// InProgress и Setup — всегда; нет задания — только при auto. Наладочный цикл (BL-21) пишется
    /// в любом режиме, но в выпуск сам не идёт.
    /// </summary>
    public static bool ShouldProcessCycle(string mode, ActiveTaskStatus task) => task switch
    {
        ActiveTaskStatus.None => ImmMode.Normalize(mode) == ImmMode.Auto,
        _ => true // InProgress, Setup
    };

    /// <summary>
    /// Учитывать ли выпуск (ActualQuantity / материал задания).
    /// Общее условие: задание InProgress И нет открытого простоя И цикл закрыт
    /// инкрементом счётчика (счётчик растёт ровно один раз на физический цикл —
    /// это защита от двойного зачёта, когда тот же цикл закрывается ещё и по
    /// смене режима из auto, см. CompletedCycle.EndedByCounter).
    /// В автомате дополнительно требуется режим auto; в полуавтомате это условие
    /// снято — там ТПА между циклами ждёт оператора, и коннектор по своему таймауту
    /// успевает уйти в idle до завершения цикла.
    /// </summary>
    public static bool ShouldCountOutput(string mode, ActiveTaskStatus task,
                                         bool hasOpenDowntime, WorkMode workMode,
                                         bool endedByCounter)
    {
        if (task != ActiveTaskStatus.InProgress || hasOpenDowntime || !endedByCounter)
            return false;

        return workMode == WorkMode.SemiAuto
            || ImmMode.Normalize(mode) == ImmMode.Auto;
    }
}
