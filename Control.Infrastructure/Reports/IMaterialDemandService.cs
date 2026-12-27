using Control.Core.DTOs.Planning;

namespace Control.Infrastructure.Reports;

public interface IMaterialDemandService
{
    /// <summary>Максимальная длина периода, сутки (как у план-графика цеха).</summary>
    const int MaxDays = 62;

    /// <summary>
    /// Потребность в сырье по незавершённым заданиям за даты смен <c>[dateFrom, dateTo]</c> (BL-54).
    /// Без <paramref name="dateFrom"/> — от даты идущей смены, без <paramref name="dateTo"/> — 7 дат от начала.
    /// </summary>
    /// <exception cref="ArgumentException">Начало позже окончания или период длиннее <see cref="MaxDays"/>.</exception>
    Task<MaterialDemandDto> GetAsync(DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct = default);
}
