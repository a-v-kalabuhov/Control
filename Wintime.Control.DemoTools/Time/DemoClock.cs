using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Infrastructure.Services;

namespace Wintime.Control.DemoTools.Time;

/// <summary>
/// Часы завода для утилиты: время — из DemoTime, расписание кешируется как у FactoryClock.
/// Сервисы смен берут «сейчас» только из IFactoryClock, поэтому каждое действие сервер видит
/// совершённым в момент DemoTime.UtcNow.
/// </summary>
public sealed class DemoClock : FactoryClock
{
    private readonly DemoTime _time;

    public DemoClock(ControlDbContext context, DemoTime time) : base(context) => _time = time;

    public override DateTime UtcNow => _time.UtcNow;
}
