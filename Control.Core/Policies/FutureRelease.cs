using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Core.Policies;

/// <summary>Параметры задания, от которых зависит оставшийся выпуск.</summary>
public sealed record FutureReleaseTask(TaskStatus Status, DateTime PlannedStartUtc, DateTime? SetupStartedAt,
    int PlannedSetupMinutes, int PlanQuantity, int ActualQuantity, int Cavities, int? FullCycleSeconds);

/// <summary>
/// Оставшийся выпуск незавершённого задания (BL-54): когда начнётся, сколько штук и с каким полным циклом.
/// Чистая функция, не хранится. Стадии те же, что у <see cref="TaskOccupancy"/>, поэтому потребность в сырье
/// согласована с план-графиком; буфер выпуска материал не расходует и сюда не входит. Отличие одно: невыданное
/// задание, плановое начало которого прошло, начинается «сейчас» — в прошлом его потребность потерялась бы.
/// </summary>
/// <param name="CycleSeconds"><c>null</c> — темп неизвестен: весь выпуск относится к моменту <c>StartUtc</c>.</param>
public sealed record FutureRelease(DateTime StartUtc, int Quantity, int Cavities, double? CycleSeconds)
{
    /// <param name="queued">Место в <see cref="OverdueQueue"/> (просроченное <c>Issued</c>).</param>
    /// <param name="forecast">Прогноз выпуска (<c>InProgress</c>) — его темп.</param>
    /// <returns><c>null</c> — выпускать больше нечего или задание завершено.</returns>
    public static FutureRelease? Resolve(FutureReleaseTask task, OccupancySegment? queued,
        ReleaseForecastResult? forecast, DateTime nowUtc)
    {
        var remaining = task.PlanQuantity - task.ActualQuantity;
        if (remaining <= 0 || !OpenTaskStatuses.Contains(task.Status))
            return null;

        var setup = TimeSpan.FromMinutes(task.PlannedSetupMinutes);
        double? cycle = task.FullCycleSeconds > 0 && task.Cavities > 0 ? task.FullCycleSeconds : null;
        DateTime start;

        if (task.Status == TaskStatus.InProgress)
        {
            start = nowUtc;
            if (task.Cavities > 0 && forecast?.RatePerHour is > 0m and var rate)
                cycle = task.Cavities * 3600d / (double)rate;
        }
        else if (task.Status == TaskStatus.Setup)
        {
            start = TaskOccupancy.Add(task.SetupStartedAt ?? nowUtc, setup);
            if (start < nowUtc)
                start = TaskOccupancy.Add(nowUtc, TaskOccupancy.ExpectedDelay);
        }
        else
        {
            var setupStart = nowUtc <= task.PlannedStartUtc ? task.PlannedStartUtc
                : task.Status == TaskStatus.Issued && queued is not null ? queued.Start
                : nowUtc;
            start = TaskOccupancy.Add(setupStart, setup);
        }

        return new FutureRelease(start, remaining, task.Cavities, cycle);
    }

    /// <summary>
    /// Выпуск и масса в <c>[from, to)</c> — разности накопленных значений, поэтому сумма по соседним
    /// интервалам равна значению за весь период.
    /// </summary>
    public TaskPlanAmount Amount(decimal partWeightGrams, decimal runnerWeightGrams, DateTime fromUtc, DateTime toUtc)
    {
        var from = CumulativeQuantity(fromUtc);
        var to = Math.Max(from, CumulativeQuantity(toUtc));
        return new TaskPlanAmount(to - from, Mass(to) - Mass(from));

        // Без гнёзд число смыканий неизвестно: литник не посчитать, но масса деталей не теряется.
        decimal Mass(int quantity) => Cavities > 0
            ? MaterialMass.ForQuantity(quantity, Cavities, partWeightGrams, runnerWeightGrams)
            : quantity * partWeightGrams;
    }

    /// <summary>Сколько штук выйдет к моменту <paramref name="atUtc"/>.</summary>
    private int CumulativeQuantity(DateTime atUtc)
    {
        if (atUtc <= StartUtc)
            return 0;
        if (CycleSeconds is not double cycle)
            return Quantity;

        // Допуск гасит погрешность деления: цикл, завершённый ровно на границе, входит в интервал до неё.
        var shots = Math.Floor((atUtc - StartUtc).TotalSeconds / cycle + 1e-6);
        return (int)Math.Min(Quantity, shots * Cavities);
    }
}
