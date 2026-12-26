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
