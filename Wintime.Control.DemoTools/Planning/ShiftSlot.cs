namespace Wintime.Control.DemoTools.Planning;

/// <summary>Смена графика: заводская дата, позиция (1 — первая смена суток) и UTC-окно.</summary>
public sealed record ShiftSlot(DateOnly Date, int Position, DateTime StartAtUtc, DateTime EndAtUtc);
