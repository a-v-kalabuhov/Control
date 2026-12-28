using System.Text.Json.Serialization;

namespace Control.Core.DTOs.Tasks;

/// <summary>BL-21: завершение наладки; без <c>CompletedAt</c> — «сейчас», без <c>GoodQuantity</c> — все детали годные.</summary>
public record CompleteSetupRequestDto(DateTime? CompletedAt, int? GoodQuantity);

/// <summary>Без <c>goodQuantity</c> — 400, а не ноль годных.</summary>
public record SetupGoodRequestDto([property: JsonRequired] int GoodQuantity);

/// <summary>Успешные циклы наладки и их детали; <c>Editable</c> — число годных можно задать.</summary>
public record SetupSummaryDto(int Cycles, int Parts, int GoodQuantity, bool Editable);
