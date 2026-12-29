namespace Control.Core.Policies;

/// <summary>MUN-09: момент, когда выпуск задания достиг плана.</summary>
public static class PlanReachedMoment
{
    /// <summary>
    /// Конец цикла, которым набран план. Идёт назад, пока выпуск до цикла остаётся не меньше плана.
    /// <c>null</c> — выпуск меньше плана, циклов нет или их не хватило.
    /// </summary>
    /// <param name="lastCounted">
    /// Засчитанные циклы с последних по <c>EndTime</c>; достаточно <c>actual − plan + 1</c> штук.
    /// </param>
    public static DateTime? Resolve(int plan, int actual, IEnumerable<(DateTime End, int Quantity)> lastCounted)
    {
        if (actual < plan)
            return null;

        var before = actual;
        foreach (var (end, quantity) in lastCounted)
        {
            before -= quantity;
            if (before < plan)
                return end;
        }

        return null;
    }
}
