using System.Linq.Expressions;
using Control.Core.Entities;

namespace Control.Core.Policies;

/// <summary>
/// BL-21: выпуск цикла — единственное правило для всех расчётов. Производственный цикл даёт
/// число гнёзд, наладочный (<see cref="ImmCycle.SetupGoodQuantity"/> не <c>null</c>) — только годные.
/// Успешность цикла проверяет вызывающий.
/// </summary>
public static class CycleOutput
{
    /// <summary>
    /// Отлито деталей: снапшот гнёзд, для старых записей (= 0) — максимум ПФ. Без загруженной
    /// <see cref="ImmCycle.Mold"/> (нужен Include) такая запись даёт 0.
    /// </summary>
    public static int Parts(ImmCycle c) => c.Cavities > 0 ? c.Cavities : c.Mold?.Cavities ?? 0;

    /// <summary>Засчитано в выпуск.</summary>
    public static int Quantity(ImmCycle c) => c.SetupGoodQuantity ?? Parts(c);

    /// <summary>То же, что <see cref="Quantity"/>, для запросов к БД.</summary>
    public static Expression<Func<ImmCycle, int>> QuantityQuery { get; } =
        c => c.SetupGoodQuantity ?? (c.Cavities > 0 ? c.Cavities : c.Mold == null ? 0 : c.Mold.Cavities);

    /// <summary>Засчитанный цикл: успешный, закрытый, с выпуском (<see cref="QuantityQuery"/>) больше нуля.</summary>
    public static Expression<Func<ImmCycle, bool>> CountedQuery { get; } = BuildCountedQuery();

    private static Expression<Func<ImmCycle, bool>> BuildCountedQuery()
    {
        Expression<Func<ImmCycle, bool>> closed = c => c.IsSuccessful && c.EndTime != null;
        var hasOutput = Expression.GreaterThan(
            Expression.Invoke(QuantityQuery, closed.Parameters), Expression.Constant(0));
        return Expression.Lambda<Func<ImmCycle, bool>>(
            Expression.AndAlso(closed.Body, hasOutput), closed.Parameters);
    }
}
