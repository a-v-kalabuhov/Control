using Control.Core.DTOs.Mqtt;
using Control.Core.Enums;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.DemoTelemetry;

/// <summary>Задание ТПА на момент опроса БД.</summary>
public sealed record DemoTaskSnapshot(Guid Id, EntityTaskStatus Status, WorkMode WorkMode, int PlanQuantity,
    int ActualQuantity, int Cavities, int? FullCycleSeconds, int? InjectionCycleSeconds);

/// <summary>Состояние ТПА на момент опроса БД.</summary>
public sealed record DemoImmSnapshot(Guid ImmId, DemoTaskSnapshot? Task, bool HasOpenManualDowntime);

/// <summary>Цикл ТПА, уже записанный в БД.</summary>
public sealed record DemoStoredCycle(int? Number, DateTime StartUtc, DateTime? EndUtc, Guid? TaskId, int Cavities);

/// <summary>Фаза цикла литья; порядок значений совпадает с порядком наступления.</summary>
public enum DemoPhase { Closing, InjectionStart, InjectionEnd, Cooling, Opening, Opened }

/// <summary>Одно сообщение телеметрии демо-ТПА.</summary>
public sealed record DemoTelemetryMessage(Guid ImmId, DateTime TimestampUtc, string Mode, DemoPhase Phase,
    decimal InjectionPosition, decimal MoldPosition, int CycleCounter,
    CycleSnapshot? CurrentCycle, CompletedCycleSnapshot? LastCycle);

/// <summary>Выпуск с учётом только что закрытого цикла, ещё не отражённого в <c>ActualQuantity</c>.</summary>
public sealed record DemoExpectedOutput(Guid TaskId, int Quantity, DateTime UntilUtc);

/// <summary>Состояние станка в памяти эмулятора.</summary>
/// <param name="Mode">Последний опубликованный режим; <c>null</c> — сообщений ещё не было.</param>
/// <param name="Phase">Фаза в последнем опубликованном сообщении.</param>
public sealed record DemoMachineState(
    string? Mode, int LastNumber, DateTime? NextStartUtc, DemoCyclePlan? Cycle, DemoPhase Phase,
    CompletedCycleSnapshot? LastCycle, DemoExpectedOutput? Expected, DateTime? PublishedAtUtc);

