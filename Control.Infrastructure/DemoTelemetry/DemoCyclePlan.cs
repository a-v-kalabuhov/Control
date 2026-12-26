namespace Control.Infrastructure.DemoTelemetry;

/// <summary>Времена фаз одного цикла литья демо-ТПА.</summary>
public sealed record DemoCyclePlan(int Number, Guid TaskId, int Cavities, DateTime StartUtc, DateTime InjectionStartUtc,
    DateTime InjectionEndUtc, DateTime CoolingUtc, DateTime OpeningUtc, DateTime EndUtc, decimal Cushion)
{
    private const int DefaultCycleSeconds = 60;
    private const double DurationSpread = 0.03;

    /// <summary>Эталон полного цикла задания; без эталона — 60 с.</summary>
    public static TimeSpan NominalDuration(DemoTaskSnapshot task) =>
        TimeSpan.FromSeconds(task.FullCycleSeconds is > 0 and var seconds ? seconds : DefaultCycleSeconds);

    /// <summary>Эталонная длительность с разбросом ±3 %.</summary>
    public static TimeSpan RandomDuration(DemoTaskSnapshot task, Random random) =>
        NominalDuration(task) * (1 - DurationSpread + random.NextDouble() * 2 * DurationSpread);

    public static DemoCyclePlan Create(int number, DemoTaskSnapshot task, DateTime startUtc, TimeSpan duration, Random random)
    {
        DateTime At(TimeSpan offset) => TruncateToMilliseconds(startUtc + offset);
        TimeSpan Percent(int percent) => TimeSpan.FromTicks(duration.Ticks * percent / 100);

        var injectionStart = Percent(4);
        var cooling = Percent(60);

        // Эталон литья берётся, только если впрыск успевает закончиться до начала охлаждения.
        var injectionEnd = Percent(40);
        if (task.InjectionCycleSeconds is > 0 and var seconds
            && injectionStart + TimeSpan.FromSeconds(seconds) <= cooling)
        {
            injectionEnd = injectionStart + TimeSpan.FromSeconds(seconds);
        }

        return new DemoCyclePlan(number, task.Id, task.Cavities,
            At(TimeSpan.Zero), At(injectionStart), At(injectionEnd), At(cooling), At(Percent(92)), At(duration),
            random.Next(8000, 11001) / 10m);
    }

    /// <summary>Последняя наступившая фаза; с <see cref="EndUtc"/> — <see cref="DemoPhase.Opened"/>.</summary>
    public DemoPhase PhaseAt(DateTime nowUtc)
    {
        if (nowUtc >= EndUtc) return DemoPhase.Opened;
        if (nowUtc >= OpeningUtc) return DemoPhase.Opening;
        if (nowUtc >= CoolingUtc) return DemoPhase.Cooling;
        if (nowUtc >= InjectionEndUtc) return DemoPhase.InjectionEnd;
        return nowUtc >= InjectionStartUtc ? DemoPhase.InjectionStart : DemoPhase.Closing;
    }

    internal static DateTime TruncateToMilliseconds(DateTime value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMillisecond));
}
