namespace Control.DemoTools.Planning;

/// <summary>Итоги задания: весь выпуск и брак в нём.</summary>
public sealed record TaskOutput(int Quantity, int Defect);

/// <summary>
/// Делит брак задания между сменными рапортами пропорционально выпуску, нарастающим итогом: когда в рапорты
/// попал весь выпуск задания, сумма брака в них равна браку задания. Рапорты передаются по порядку смен.
/// </summary>
public sealed class DefectAllocator(IReadOnlyDictionary<Guid, TaskOutput> tasks)
{
    private readonly Dictionary<Guid, (long Quantity, int Defect)> _taken = [];

    /// <summary>Брак смены, в которой задание выпустило <paramref name="quantity"/> шт.</summary>
    public int Take(Guid taskId, int quantity)
    {
        if (quantity <= 0 || !tasks.TryGetValue(taskId, out var task) || task.Quantity <= 0)
            return 0;

        var taken = _taken.GetValueOrDefault(taskId);
        var total = Math.Min(taken.Quantity + quantity, task.Quantity);
        var defect = (int)(task.Defect * total / task.Quantity);
        _taken[taskId] = (total, defect);
        return defect - taken.Defect;
    }
}
