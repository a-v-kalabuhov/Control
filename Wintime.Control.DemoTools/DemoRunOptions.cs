namespace Wintime.Control.DemoTools;

/// <summary>Параметры прогона: число подмен старшего менеджером и seed случайных сценариев.</summary>
public sealed record DemoRunOptions(int PastSubstitutions = 3, int FutureSubstitutions = 2, int Seed = 51);
