# Базовый замер integration-тестов (этап 1: shared PostgreSQL)

Этот файл — журнал замеров производительности integration-тестов.
Этап 0 (база) зафиксирован ниже; результаты этапов 1A/1B добавляются в Task 10/11.

## Этап 0: база (per-test Testcontainers, исходный код)

- **Commit:** `4fcfcd6e28926c46fb1d05c549d75bf650bba31b` (baseline, без изменений)
- **Дата:** 2026-11-28
- **Команда прогона:** `dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-baseline-N.trx"`
- **Характер замера:** зелёная приёмка — предсуществующих падений нет (0 failed во всех трёх прогонах).

Wall-clock — по TRX (`Times start` → `finish`), т.е. чистое время выполнения тестов
без старта процесса dotnet/vstest. В скобках — длительность, отчитанная vstest.

| Прогон | Wall-clock (TRX) | Passed | Failed | Skipped | TRX |
|---|---|---|---|---|---|
| 1 | 8 мин 52,4 с (8 m 51 s) | 767 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-baseline-1.trx` |
| 2 | 8 мин 34,6 с (8 m 33 s) | 767 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-baseline-2.trx` |
| 3 | 8 мин 28,2 с (8 m 26 s) | 767 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-baseline-3.trx` |

- **Медиана wall-clock:** **8 мин 34,6 с (~515 с)**
- **Упавшие тесты:** нет.

Условия: Windows 10, Docker Desktop, образ `postgres:16-alpine` предзагружен,
сборка `dotnet build Wintime.Control.sln` выполнена один раз до замеров,
прогоны последовательные, параллельной нагрузки (Vitest и т.п.) не было.
