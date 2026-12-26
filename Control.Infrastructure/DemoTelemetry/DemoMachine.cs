using Control.Core.Constants;
using Control.Core.DTOs.Mqtt;
using Control.Core.Enums;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.DemoTelemetry;

/// <summary>
/// Автомат демо-станка: по состоянию, снимку БД и времени даёт новое состояние и не больше одного сообщения.
/// Часов, логов и ввода-вывода не имеет.
/// </summary>
public static class DemoMachine
{
    public static readonly TimeSpan MinMessageGap = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan OutputTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan AutoPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SemiAutoPause = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Начальное состояние по последнему циклу ТПА из БД. Открытый цикл текущего задания доигрывается;
    /// остальные считаются прерванными или уже учтёнными и в <c>lastCycle</c> не переносятся.
    /// </summary>
    public static DemoMachineState Restore(DemoStoredCycle? last, DemoImmSnapshot snapshot, Random random)
    {
        var state = new DemoMachineState(null, last?.Number ?? 0, null, null, DemoPhase.Opened, null, null, null);
        if (last is null) return state;

        // Доли миллисекунды конвейер отбросил бы и не нашёл бы строку по (номер, начало).
        if (last is { EndUtc: null, Number: { } number }
            && last.StartUtc.Ticks % TimeSpan.TicksPerMillisecond == 0
            && snapshot.Task is { } task && last.TaskId == task.Id
            && ResolveMode(snapshot, null, last.StartUtc) == ImmMode.Auto)
        {
            var cycle = DemoCyclePlan.Create(number, task, last.StartUtc, DemoCyclePlan.NominalDuration(task), random);
            return state with { Cycle = cycle with { Cavities = last.Cavities } };
        }

        return state with { NextStartUtc = (last.EndUtc ?? last.StartUtc).AddMilliseconds(1) };
    }

    public static string ResolveMode(DemoImmSnapshot snapshot, DemoExpectedOutput? expected, DateTime nowUtc)
    {
        var task = snapshot.Task;
        if (task?.Status == EntityTaskStatus.Setup) return ImmMode.Manual;
        if (task?.Status != EntityTaskStatus.InProgress) return ImmMode.Idle;
        if (snapshot.HasOpenManualDowntime) return ImmMode.Idle;
        return Output(task, expected, nowUtc) >= task.PlanQuantity ? ImmMode.Idle : ImmMode.Auto;
    }

    public static (DemoMachineState State, DemoTelemetryMessage? Message) Step(
        DemoMachineState state, DemoImmSnapshot snapshot, DateTime nowUtc, Random random)
    {
        if (!GapPassed(state, nowUtc)) return (state, null);

        var mode = ResolveMode(snapshot, state.Expected, nowUtc);
        if (mode != ImmMode.Auto)
        {
            // Прерванный цикл не закрывается.
            return PublishIfDue(state with { Cycle = null }, snapshot.ImmId, mode, nowUtc, random);
        }

        var task = snapshot.Task!;
        if (state.Cycle is { } foreign && foreign.TaskId != task.Id)
            state = state with { Cycle = null };

        if (state.Cycle is { } cycle)
        {
            if (cycle.EndUtc <= nowUtc)
                return Close(state, cycle, snapshot.ImmId, task, nowUtc, random);

            var phase = cycle.PhaseAt(nowUtc);
            return phase != state.Phase
                ? Publish(state, snapshot.ImmId, mode, phase, nowUtc, random)
                : PublishIfDue(state, snapshot.ImmId, mode, nowUtc, random);
        }

        if (!CanStart(state, nowUtc))
            return PublishIfDue(state, snapshot.ImmId, mode, nowUtc, random);

        var next = DemoCyclePlan.Create(state.LastNumber + 1, task, nowUtc,
            DemoCyclePlan.RandomDuration(task, random), random);
        return Publish(state with { Cycle = next, LastNumber = next.Number },
            snapshot.ImmId, mode, DemoPhase.Closing, nowUtc, random);
    }

    /// <summary>Впереди начало или закрытие цикла: перед ним снимок БД нужно перечитать.</summary>
    public static bool NeedsFreshSnapshot(DemoMachineState state, DateTime nowUtc)
    {
        if (!GapPassed(state, nowUtc)) return false;
        return state.Cycle is { } cycle
            ? cycle.EndUtc <= nowUtc
            : state.Mode == ImmMode.Auto && CanStart(state, nowUtc);
    }

    private static bool GapPassed(DemoMachineState state, DateTime nowUtc) =>
        state.PublishedAtUtc is not { } published || nowUtc - published >= MinMessageGap;

    private static bool CanStart(DemoMachineState state, DateTime nowUtc) =>
        state.NextStartUtc is not { } nextStart || nowUtc >= nextStart;

    /// <summary>Факт из БД или ожидаемый выпуск, пока БД его не догнала и не вышел срок ожидания.</summary>
    private static int Output(DemoTaskSnapshot task, DemoExpectedOutput? expected, DateTime nowUtc) =>
        expected is not null && expected.TaskId == task.Id && nowUtc < expected.UntilUtc
            && task.ActualQuantity < expected.Quantity
            ? expected.Quantity
            : task.ActualQuantity;

    private static (DemoMachineState, DemoTelemetryMessage?) Close(DemoMachineState state, DemoCyclePlan cycle,
        Guid immId, DemoTaskSnapshot task, DateTime nowUtc, Random random)
    {
        var closed = state with
        {
            Cycle = null,
            NextStartUtc = cycle.EndUtc + (task.WorkMode == WorkMode.SemiAuto ? SemiAutoPause : AutoPause),
            LastCycle = new CompletedCycleSnapshot(
                cycle.Number, cycle.StartUtc, cycle.EndUtc, cycle.InjectionStartUtc, cycle.Cushion),
            Expected = new DemoExpectedOutput(
                task.Id, Output(task, state.Expected, nowUtc) + cycle.Cavities, nowUtc + OutputTimeout)
        };

        // Закрытие уходит с auto, даже если им набран план: иначе цикл не засчитается.
        return Publish(closed, immId, ImmMode.Auto, DemoPhase.Opened, nowUtc, random);
    }

    /// <summary>Сообщение вне смены фазы: при смене режима или по heartbeat.</summary>
    private static (DemoMachineState, DemoTelemetryMessage?) PublishIfDue(
        DemoMachineState state, Guid immId, string mode, DateTime nowUtc, Random random)
    {
        if (mode == state.Mode && state.PublishedAtUtc is { } published && nowUtc - published < Heartbeat)
            return (state, null);

        return Publish(state, immId, mode, state.Cycle?.PhaseAt(nowUtc) ?? DemoPhase.Opened, nowUtc, random);
    }

    private static (DemoMachineState, DemoTelemetryMessage?) Publish(DemoMachineState state, Guid immId,
        string mode, DemoPhase phase, DateTime nowUtc, Random random)
    {
        var current = state.Cycle is { } cycle
            ? new CycleSnapshot(cycle.Number, cycle.StartUtc,
                phase >= DemoPhase.InjectionStart ? cycle.InjectionStartUtc : null, null)
            : null;
        var (injection, mold) = DemoTelemetryPayload.Positions(phase, state.Cycle?.Cushion, random);
        var message = new DemoTelemetryMessage(immId,
            nowUtc.AddTicks(-(nowUtc.Ticks % TimeSpan.TicksPerMillisecond)),
            mode, phase, injection, mold, state.LastNumber, current, state.LastCycle);

        return (state with { Mode = mode, Phase = phase, PublishedAtUtc = nowUtc }, message);
    }
}
