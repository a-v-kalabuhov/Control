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

## Приёмка 1A: инфраструктурные сценарии (UC-8, UC-9)

- **Commit:** `3add174` (этап 1A, общий PostgreSQL-сервер)
- **Дата:** 2026-11-28
- **Условия:** те же, что у этапа 0; прогоны строго последовательные. Предсуществующий
  контейнер `wtctrl-smoke-postgres` (docker-compose, без метки `org.testcontainers`)
  в проверках очистки не участвует.

### Step 1: `TESTCONTAINERS_RYUK_DISABLED=true` — защита Reaper (ожидаемое падение)

```powershell
$env:TESTCONTAINERS_RYUK_DISABLED = "true"
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~EmptyDatabases_StartWithoutApplicationSchema"
$env:TESTCONTAINERS_RYUK_DISABLED = $null
```

Результат — **ожидаемое падение, приёмка пройдена**: тест упал за 89 мс с
`System.InvalidOperationException : Этап 'проверка Resource Reaper': Testcontainers Resource
Reaper отключён (TESTCONTAINERS_RYUK_DISABLED или конфигурация)...` (exit code 1).
`docker ps -a` после прогона: новых контейнеров `postgres:16-alpine` нет — только
предсуществующий `wtctrl-smoke-postgres`; частично созданный контейнер отсутствует
(проверка Reaper выполняется до создания контейнера).

### Step 2: Два последовательных полных прогона — очистка контейнеров

| Прогон | Wall-clock (TRX) | Passed | Failed | ContainerId | ResourceReaperSessionId |
|---|---|---|---|---|---|
| 1 | 2 мин 21,7 с (2 m 20 s) | 777 | 0 | `07160355a941d41e517f166b344da9da5a6b3a471d71914f1349dc5f99b02c53` | `e6724af4-8943-44ec-94be-9bb0d9ba6119` |
| 2 | 2 мин 26,6 с (2 m 25 s) | 777 | 0 | `53388d738cb4ed3b94f61ba260d8ce93e3f27f9a90caccaa0abce4f38a20a450` | `99abaa3a-3490-431d-a379-ad697b25bc96` |

TRX: `TestResults/integration-cleanup-1.trx`, `TestResults/integration-cleanup-2.trx`.
После каждого прогона выдержка 60 с, затем `docker ps -a --filter "label=org.testcontainers"`
— **пусто** (ни запущенных, ни остановленных контейнеров прогона). `ContainerId` и
`ResourceReaperSessionId` прогонов различаются: каждый testhost поднимает новый контейнер
под новой сессией Resource Reaper, и Reaper убирает его после завершения процесса.

### Step 3: Migration-only testhost

```powershell
dotnet test Wintime.Control.Tests.Integration --no-build --filter "FullyQualifiedName~Migrations|FullyQualifiedName~EmptyDatabases_StartWithoutApplicationSchema" --logger "trx;LogFileName=integration-migration-only.trx"
```

Результат — **зелёный**: 37/37 passed за 20 с. В TRX-output теста
`EmptyDatabases_StartWithoutApplicationSchema` (executionId `cc81402c-…`):
`ContainerStartCount=1`, `TemplateInitializationCount=0` — эталонная БД в migration-only
прогоне не готовится, контейнер ровно один.

### Step 4: Ветка «сбой после частичного создания контейнера» — покрыто код-ревью

Детерминированный ручной сценарий невозможен без изменения production-пути; приёмка
закрыта код-ревью `IntegrationPostgresServer.StartServerAsync`
(`Wintime.Control.Tests.Integration/Infrastructure/IntegrationPostgresServer.cs`, строки 86–138):

- проверка Resource Reaper — до создания контейнера (строки 89–93);
- при исключении из `container.StartAsync()` выполняется явный `container.DisposeAsync()`
  (строки 120–124);
- ошибка освобождения не заменяет первичный сбой: бросается `AggregateException` с обоими
  исключениями (строки 125–130);
- первичная ошибка оборачивается в `InvalidOperationException` этапа «запуск контейнера»
  с исходным inner exception (строки 131–132).

Семантика подтверждена; зафиксировано как **«покрыто код-ревью, не ручным сценарием»**.
Контейнер при таком сбое остаётся под меткой Resource Reaper той же session — очистка
подтверждается Step 2 (отсутствие контейнеров после прогонов). Дополнительно после Step 3
`docker ps -a --filter "label=org.testcontainers"` — пусто.

## Приёмка 1A: полный функциональный прогон (Task 9)

- **Commit:** `422de7a` (этап 1A, после инфраструктурной приёмки)
- **Дата:** 2026-11-28
- **Условия:** те же, что у этапа 0; прогоны строго последовательные.

| Проверка | Команда | Результат |
|---|---|---|
| Unit-тесты | `dotnet test Wintime.Control.Tests.Unit` | 869/869 passed, 0 failed |
| Полный Integration | `dotnet build Wintime.Control.sln` + `dotnet test Wintime.Control.Tests.Integration --no-build` | 777/777 passed, 0 failed (vstest: 2 мин 29 с) |
| Точечно: migration-метод | фильтр `AddProductsMigrationTests.AddProducts_MigratesExistingTypesOrdersAndTasks` | 1/1 passed |
| Точечно: класс с `WithWebHostBuilder` | фильтр `AppInfoTests` | 2/2 passed |
| Точечно: класс с `ControlledFactoryClock` | фильтр `ShiftStaffingDefaultLeadApiTests` | 15/15 passed |

Команды CI не изменены: `--parallel` в `.github/workflows/ci.yml` и скриптах запуска
отсутствует; diff ветки затрагивает только `Wintime.Control.Tests.Integration` и `docs/`.
Предсуществующих падений в baseline не было; новых падений нет.

## Этап 1A: замер (Task 10, общий PostgreSQL-сервер + клонирование эталонной БД)

- **Commit:** `0916a70` (этап 1A, после полной функциональной приёмки)
- **Дата:** 2026-11-28
- **Команда прогона:** `dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1a-N.trx"`
- **Условия:** те же, что у этапа 0; прогоны строго последовательные, параллельной
  нагрузки не было. Сборка та же, что прошла приёмку Task 9.

| Прогон | Wall-clock (TRX) | Passed | Failed | Skipped | TRX |
|---|---|---|---|---|---|
| 1 | 2 мин 16,8 с (2 m 16 s) | 777 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-1a-1.trx` |
| 2 | 2 мин 17,8 с (2 m 16 s) | 777 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-1a-2.trx` |
| 3 | 2 мин 15,2 с (2 m 14 s) | 777 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-1a-3.trx` |

- **Медиана wall-clock:** **2 мин 16,8 с (~137 с)**, разброс 135,2–137,8 с (2,6 с).
- **Упавшие тесты:** нет во всех трёх прогонах; новых flaky-ошибок нет.
- **Счётчики инфраструктуры (TRX-output тестов `LatestDatabases_UseOneContainerAndIndependentState`
  и `EmptyDatabases_StartWithoutApplicationSchema`, во всех трёх прогонах):**
  `ContainerStartCount=1`, `TemplateInitializationCount=1` — ровно один контейнер и одна
  инициализация эталонной БД на прогон.

### Сравнение с baseline

Wall-clock — по TRX (`Times start` → `finish`); сумма длительностей методов — сумма
`duration` всех `UnitTestResult`. 777 = 767 предсуществующих + 10 новых
инфраструктурных тестов (`IntegrationPostgresServerTests`, `InfrastructureFaultInjectionTests`).

| Набор | Медиана wall-clock | Медиана суммы длительностей методов | Разброс wall-clock |
|---|---|---|---|
| Baseline (этап 0, 767 тестов) | 8 мин 34,6 с (514,6 с) | 212,1 с (196,5–217,9) | 508,2–532,4 с (24,2 с) |
| 1A — предсуществующие 767 | — | 185,3 с (184,6–190,5) | — |
| 1A — новые инфраструктурные 10 | — | 1,2 с (1,2–1,3) | — |
| **1A — полный прогон (777)** | **2 мин 16,8 с (136,8 с)** | 186,5 с (185,9–191,7) | 135,2–137,8 с (2,6 с) |

### Межклассовые промежутки

Для каждого из 86 существующих классов коллекции `Integration` в TRX взяты минимальное
`startTime` и максимальное `endTime` его методов. Промежуток — время от конца предыдущего
класса до начала следующего в хронологическом порядке; всего 85 переходов на прогон.
Migration-тесты, классы вне коллекции и новые инфраструктурные тесты не входят в статистику.

| Вариант | Прогон | Сумма промежутков | Средний промежуток | Максимальный промежуток |
|---|---:|---:|---:|---:|
| Baseline | 1 | 396,456 с | 4,664 с | 11,894 с |
| Baseline | 2 | 384,263 с | 4,521 с | 11,014 с |
| Baseline | 3 | 378,771 с | 4,456 с | 10,971 с |
| **Baseline — медиана** | — | **384,263 с** | **4,521 с** | **11,014 с** |
| 1A | 1 | 16,108 с | 0,190 с | 2,390 с |
| 1A | 2 | 16,244 с | 0,191 с | 2,494 с |
| 1A | 3 | 15,947 с | 0,188 с | 2,447 с |
| **1A — медиана** | — | **16,108 с** | **0,190 с** | **2,447 с** |
| 1B | 1 | 13,722 с | 0,161 с | 2,196 с |
| 1B | 2 | 13,608 с | 0,160 с | 2,199 с |
| 1B | 3 | 13,966 с | 0,164 с | 2,188 с |
| **1B — медиана** | — | **13,722 с** | **0,161 с** | **2,196 с** |

**Критерий 1A — выполнен:** медиана полного прогона 1A (136,8 с) составляет **26,6 %
медианы baseline (514,6 с)**, т.е. существенно ниже целевых ≤ 50 % (~257 с); падений и
новых flaky-ошибок в трёх прогонах нет.

Сумма длительностей методов сократилась умеренно (212,1 → 186,5 с, −12 %): сами тесты
работают против клонов эталонной БД лишь немного быстрее. Основной выигрыш wall-clock
(−73 %) — устранение из критического пути стартов ~119 контейнеров (примерно по одному
на обычный тестовый класс и по одному на migration-тест): в baseline
разрыв между суммой методов и wall-clock (~300 с) был занят созданием и ожиданием
контейнеров, в 1A контейнер один и этот разрыв сжался до ~50 с (старт testhost,
инициализация эталонной БД, клонирование).

## Этап 1B: tmpfs для каталога данных (Task 11)

- **Дата:** 2026-11-28
- **Изменение:** `.WithTmpfsMount("/var/lib/postgresql/data")` в единой точке конфигурации
  `IntegrationPostgresServer.StartServerAsync`; fallback на диск не добавлялся.
- **Команда прогона:** `dotnet test Wintime.Control.Tests.Integration --no-build --logger "trx;LogFileName=integration-1b-N.trx"`
- **Условия:** те же, что у этапа 0; функциональная приёмка и три замера выполнены строго
  последовательно после одной сборки, параллельной нагрузки не было.

### Подтверждение tmpfs и функциональная приёмка

`dotnet build Wintime.Control.Tests.Integration` — успешно, 0 errors. Точечный тест
`EmptyDatabases_StartWithoutApplicationSchema` — 1/1 passed, 0 failed. Во время полного
функционального прогона `docker inspect daebcd57e199 --format "{{json .HostConfig.Tmpfs}}"`
вернул `null`, однако непосредственно фактический mount подтверждён тем же Docker inspect:

```text
docker inspect daebcd57e199 --format "Tmpfs={{json .HostConfig.Tmpfs}} Mounts={{json .Mounts}}"
Tmpfs=null Mounts=[{"Type":"tmpfs","Source":"","Destination":"/var/lib/postgresql/data","Mode":"","RW":true,"Propagation":""}]
```

Таким образом, на Docker Desktop (server 29.9.3) путь не отображается в
`HostConfig.Tmpfs`, но `/var/lib/postgresql/data` смонтирован с типом `tmpfs` в `Mounts`.
Полный ContainerId контейнера проверки:
`daebcd57e1993248cbad0828ab7ef9895c0ee54482178ac8a27a5ee5a1fca5b0`.

Функциональная приёмка `dotnet test Wintime.Control.Tests.Integration --no-build` —
**777/777 passed, 0 failed** (vstest: 2 мин 8 с). Два замера `docker stats --no-stream`
во время этого прогона показали 245,2 и 245,6 МиБ при лимите Docker VM 15,58 ГиБ
(1,54 %), без роста к лимиту. OOM и ошибок записи нет ни в приёмке, ни в трёх замерах.

### Три замера 1B

| Прогон | Wall-clock (TRX) | Passed | Failed | Skipped | TRX |
|---|---|---|---|---|---|
| 1 | 2 мин 9,8 с (2 m 9 s) | 777 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-1b-1.trx` |
| 2 | 2 мин 8,4 с (2 m 7 s) | 777 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-1b-2.trx` |
| 3 | 2 мин 9,0 с (2 m 8 s) | 777 | 0 | 0 | `Wintime.Control.Tests.Integration/TestResults/integration-1b-3.trx` |

- **Медиана wall-clock:** **2 мин 9,0 с (129,0 с)**, разброс 128,4–129,8 с (1,46 с;
  точные значения 129,834 / 128,374 / 129,001 с).
- **Упавшие тесты:** нет во всех трёх прогонах; OOM и ошибок записи нет.

### Сравнение с 1A

| Набор | Медиана wall-clock | Разброс wall-clock |
|---|---|---|
| 1A | 136,8 с | 135,2–137,8 с (2,6 с) |
| **1B (tmpfs)** | **129,0 с** | **128,4–129,8 с (1,46 с)** |

**Подтверждённое ускорение:** медиана уменьшилась на **7,8 с (−5,7 %)** относительно 1A.
Разница превышает разброс обоих наборов, а диапазоны 1A и 1B не пересекаются.

## Проверка исправлений ревью (2026-11-29)

После исправления диагностики, очистки ресурсов и регрессионных проверок выполнены:

| Проверка | Результат | TRX |
|---|---|---|
| `dotnet build Wintime.Control.sln` | успешно, 0 errors; 2 предсуществующих nullable-warning в `UnplannedRunJournalTests` | — |
| `dotnet test Wintime.Control.Tests.Unit --no-build` | **869/869 passed**, 0 failed | `Wintime.Control.Tests.Unit/TestResults/unit-review-fixes.trx` |
| `dotnet test Wintime.Control.Tests.Integration --no-build` | **783/783 passed**, 0 failed (vstest: 2 мин 16 с) | `Wintime.Control.Tests.Integration/TestResults/integration-review-fixes.trx` |

783 = 777 тестов предыдущей приёмки + 6 новых регрессионных тестов диагностики и очистки.
Прогоны выполнены последовательно после одной сборки, без параллельной нагрузки.
