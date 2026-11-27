# PZP-39 Telemetry Indexes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Заменить три дополнительных индекса `Telemetry` одним `(ImmId, Timestamp, ParameterName)` и снять клиентский таймаут команд только у one-shot migration runner.

**Architecture:** EF Core-модель и обратимая миграция `OptimizeTelemetryIndexes` атомарно удаляют старые индексы и создают новый обычным `CREATE INDEX`. `MigrationRunner` перед `MigrateAsync` устанавливает `CommandTimeout = 0`; API, запросы телеметрии и 30-минутный таймаут очистки PZP-38 остаются без изменений. Интеграционные тесты на PostgreSQL 16 проверяют `Up`/`Down`, откат при ошибке, полную цепочку миграций и ожидание длительной DDL-операции.

**Tech Stack:** .NET 9, EF Core 9.0.15 CLI, Npgsql, PostgreSQL 16, xUnit, FluentAssertions, Testcontainers, PowerShell 7.

**Spec:** `docs/superpowers/specs/2026-11-27-pzp-39-telemetry-indexes-design.md`.

## Global Constraints

- Работать только в worktree `.claude/worktrees/pzp-39-telemetry-indexes`, ветка `feature/pzp-39-telemetry-indexes`; все команды выполнять из его корня.
- Целевой единственный дополнительный индекс: `IX_Telemetry_ImmId_Timestamp_ParameterName (ImmId, Timestamp, ParameterName)`, порядок колонок обязателен.
- Удалить `IX_Telemetry_ParameterName`, `IX_Telemetry_ImmId_Timestamp`, `IX_Telemetry_Imm_Param_Time`; `Down` восстанавливает их исходные имена, колонки и порядок.
- Использовать стандартную EF Core-миграцию `OptimizeTelemetryIndexes` с проектом `Wintime.Control.Infrastructure` и startup project `Wintime.Control.API`; старые миграции и migration history не редактировать.
- Миграция атомарна и использует обычный `CREATE INDEX`, не `CREATE INDEX CONCURRENTLY`; invalid-index handling и нетранзакционный режим не добавлять.
- В `Wintime.Control.Migrations` установить бессрочный клиентский таймаут команды `CommandTimeout = 0` непосредственно перед `MigrateAsync`.
- Не менять API, UI, DTO, запросы телеметрии, запись телеметрии, панель и очистку PZP-38, строки подключения, Compose и конфигурацию приложения.
- 30-минутный таймаут `TelemetryAdministrationService.CleanupAsync` остаётся `30 * 60` секунд; бессрочный таймаут относится только к процессу `Wintime.Control.Migrations`.
- Не добавлять synthetic benchmark на Testcontainers, background worker, progress reporting, retry, online migration или новые настройки.
- Integration-тесты используют `postgres:16-alpine` и требуют запущенный Docker; не запускать реальный deploy и не применять миграцию к рабочей/демо БД.
- PZP-39 выпускается тем же обновлением, что и PZP-38: `VERSION` остаётся `1.39.0`, второй minor bump не делать.
- Отдельный ADR не создавать; `CLAUDE.md` и доменные инварианты не менять.
- Каждая задача: failing test → минимальная реализация → focused regression → коммит с `Co-Authored-By: Claude Code <noreply@anthropic.com>`.

---

### Task 1: EF-модель и обратимая миграция индексов Telemetry

**Files:**
- Modify: `Wintime.Control.Infrastructure/Data/ControlDbContext.cs:181-190`
- Create (EF-generated, фактический UTC-префикс не редактировать): `Wintime.Control.Infrastructure/Migrations/*_OptimizeTelemetryIndexes.cs`
- Create (EF-generated): `Wintime.Control.Infrastructure/Migrations/*_OptimizeTelemetryIndexes.Designer.cs`
- Modify (EF-generated): `Wintime.Control.Infrastructure/Migrations/ControlDbContextModelSnapshot.cs`
- Test: `Wintime.Control.Tests.Integration/Migrations/OptimizeTelemetryIndexesMigrationTests.cs`

Маски с суффиксом `_OptimizeTelemetryIndexes` обозначают ровно два файла одной новой миграции; не переименовывать timestamp и не переносить изменения в старые миграции.

**Interfaces:**
- Consumes: существующий `ControlDbContext`, `IMigrator.MigrateAsync(string? targetMigration)` и три индекса текущей схемы.
- Produces: миграцию с ID, заканчивающимся `_OptimizeTelemetryIndexes`; единственный дополнительный индекс `IX_Telemetry_ImmId_Timestamp_ParameterName`; публичные API и сигнатуры приложения не меняются.

- [ ] **Step 1: Написать failing integration-тесты Up/Down и атомарности**

Создать `Wintime.Control.Tests.Integration/Migrations/OptimizeTelemetryIndexesMigrationTests.cs`:

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;
using Wintime.Control.Infrastructure.Data;
using Xunit;

namespace Wintime.Control.Tests.Integration.Migrations;

public class OptimizeTelemetryIndexesMigrationTests : IAsyncLifetime
{
    private const string TargetSuffix = "_OptimizeTelemetryIndexes";
    private const string NewIndexName = "IX_Telemetry_ImmId_Timestamp_ParameterName";

    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .Build();

    public Task InitializeAsync() => _pg.StartAsync();
    public Task DisposeAsync() => _pg.DisposeAsync().AsTask();

    [Fact]
    public async Task UpAndDown_ReplaceTelemetryIndexesWithExpectedColumnOrder()
    {
        await using var db = NewContext();
        var (migrator, target, previous) = await MigrateToPreviousAsync(db);
        AssertOriginalIndexes(await GetTelemetryIndexesAsync());

        await migrator.MigrateAsync(target);

        var migrated = await GetTelemetryIndexesAsync();
        migrated.Keys.Should().Equal(NewIndexName);
        migrated[NewIndexName].Should().Equal("ImmId", "Timestamp", "ParameterName");

        await migrator.MigrateAsync(previous);

        AssertOriginalIndexes(await GetTelemetryIndexesAsync());
    }

    [Fact]
    public async Task Up_WhenNewIndexCreationFails_RollsBackOldIndexDropsAndHistory()
    {
        await using var db = NewContext();
        var (migrator, target, _) = await MigrateToPreviousAsync(db);
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE ""TelemetryIndexConflict"" (""Id"" integer);
CREATE INDEX ""IX_Telemetry_ImmId_Timestamp_ParameterName""
    ON ""TelemetryIndexConflict"" (""Id"");");

        var act = async () => await migrator.MigrateAsync(target);

        var assertion = await act.Should().ThrowAsync<PostgresException>();
        assertion.Which.SqlState.Should().Be("42P07");
        AssertOriginalIndexes(await GetTelemetryIndexesAsync());
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(target);
    }

    private ControlDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ControlDbContext>()
            .UseNpgsql(_pg.GetConnectionString())
            .Options);

    private static async Task<(IMigrator Migrator, string Target, string Previous)>
        MigrateToPreviousAsync(ControlDbContext db)
    {
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var target = all.SingleOrDefault(m => m.EndsWith(TargetSuffix));
        target.Should().NotBeNull("миграция OptimizeTelemetryIndexes должна существовать");
        var targetIndex = all.IndexOf(target!);
        targetIndex.Should().BeGreaterThan(0);
        var previous = all[targetIndex - 1];
        await migrator.MigrateAsync(previous);
        return (migrator, target!, previous);
    }

    private async Task<IReadOnlyDictionary<string, string[]>> GetTelemetryIndexesAsync()
    {
        await using var connection = new NpgsqlConnection(_pg.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(@"
SELECT index_class.relname, attribute.attname
FROM pg_class table_class
JOIN pg_namespace namespace ON namespace.oid = table_class.relnamespace
JOIN pg_index index_info ON index_info.indrelid = table_class.oid
JOIN pg_class index_class ON index_class.oid = index_info.indexrelid
CROSS JOIN LATERAL unnest(index_info.indkey) WITH ORDINALITY
    AS key(attribute_number, ordinal)
JOIN pg_attribute attribute
    ON attribute.attrelid = table_class.oid
   AND attribute.attnum = key.attribute_number
WHERE namespace.nspname = 'public'
  AND table_class.relname = 'Telemetry'
  AND NOT index_info.indisprimary
ORDER BY index_class.relname, key.ordinal;", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var columnsByIndex = new Dictionary<string, List<string>>();
        while (await reader.ReadAsync())
        {
            var name = reader.GetString(0);
            if (!columnsByIndex.TryGetValue(name, out var columns))
                columnsByIndex[name] = columns = new List<string>();
            columns.Add(reader.GetString(1));
        }
        return columnsByIndex.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToArray());
    }

    private static void AssertOriginalIndexes(
        IReadOnlyDictionary<string, string[]> indexes)
    {
        indexes.Keys.Should().BeEquivalentTo(new[]
        {
            "IX_Telemetry_ParameterName",
            "IX_Telemetry_ImmId_Timestamp",
            "IX_Telemetry_Imm_Param_Time"
        });
        indexes["IX_Telemetry_ParameterName"].Should().Equal("ParameterName");
        indexes["IX_Telemetry_ImmId_Timestamp"].Should().Equal("ImmId", "Timestamp");
        indexes["IX_Telemetry_Imm_Param_Time"].Should()
            .Equal("ImmId", "ParameterName", "Timestamp");
    }
}
```

Тест читает только неключевые индексы `Telemetry` через `pg_index`/`pg_attribute`; первичный ключ исключён через `NOT indisprimary`. Во втором тесте одноимённый индекс на другой таблице вызывает `42P07` на создании нового индекса уже после удаления старых: успешный откат должен вернуть все три старых индекса и не записать target в `__EFMigrationsHistory`.

- [ ] **Step 2: Запустить тесты и убедиться, что они падают из-за отсутствия миграции**

Run:

```powershell
dotnet test Wintime.Control.Tests.Integration/Wintime.Control.Tests.Integration.csproj --filter "FullyQualifiedName~OptimizeTelemetryIndexesMigrationTests" --logger "console;verbosity=normal"
```

Expected: BUILD SUCCEEDED, оба теста FAIL на `миграция OptimizeTelemetryIndexes должна существовать`; это не Docker connection failure и не compile error.

- [ ] **Step 3: Заменить конфигурацию индексов в EF-модели**

В `Wintime.Control.Infrastructure/Data/ControlDbContext.cs` заменить весь блок `// Конфигурация Telemetry (Оптимизация)` на:

```csharp
        // Конфигурация Telemetry (Оптимизация)
        builder.Entity<Telemetry>(entity =>
        {
            entity.HasKey(e => e.Id);
            // Окно телеметрии одного ТПА и выбранные сигналы внутри него.
            entity.HasIndex(e => new { e.ImmId, e.Timestamp, e.ParameterName })
                  .HasDatabaseName("IX_Telemetry_ImmId_Timestamp_ParameterName");
        });
```

Не менять `Telemetry` entity, первичный ключ, связи и остальные `OnModelCreating`-блоки.

- [ ] **Step 4: Сгенерировать миграцию и проверить точный Up/Down**

Run:

```powershell
dotnet tool restore
dotnet ef migrations add OptimizeTelemetryIndexes --project Wintime.Control.Infrastructure --startup-project Wintime.Control.API
```

Expected: команда завершается `0`, создаёт `*_OptimizeTelemetryIndexes.cs`, designer-файл и обновляет `ControlDbContextModelSnapshot.cs`. Не редактировать никакие прежние migration/designer-файлы.

Проверить, что новый migration class эквивалентен следующему; порядок четырёх операций внутри каждого метода не является контрактом, но имена и колонки обязаны совпадать:

```csharp
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wintime.Control.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OptimizeTelemetryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Telemetry_ParameterName",
                table: "Telemetry");

            migrationBuilder.DropIndex(
                name: "IX_Telemetry_ImmId_Timestamp",
                table: "Telemetry");

            migrationBuilder.DropIndex(
                name: "IX_Telemetry_Imm_Param_Time",
                table: "Telemetry");

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_ImmId_Timestamp_ParameterName",
                table: "Telemetry",
                columns: new[] { "ImmId", "Timestamp", "ParameterName" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Telemetry_ImmId_Timestamp_ParameterName",
                table: "Telemetry");

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_ParameterName",
                table: "Telemetry",
                column: "ParameterName");

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_ImmId_Timestamp",
                table: "Telemetry",
                columns: new[] { "ImmId", "Timestamp" });

            migrationBuilder.CreateIndex(
                name: "IX_Telemetry_Imm_Param_Time",
                table: "Telemetry",
                columns: new[] { "ImmId", "ParameterName", "Timestamp" });
        }
    }
}
```

В `ControlDbContextModelSnapshot.cs` и новом designer-файле блок `Telemetry` должен содержать только один дополнительный `HasIndex`:

```csharp
                    b.HasIndex("ImmId", "Timestamp", "ParameterName")
                        .HasDatabaseName("IX_Telemetry_ImmId_Timestamp_ParameterName");
```

Старых трёх `HasIndex` в snapshot/designer быть не должно. Не добавлять `Concurrently`, raw SQL, invalid-index cleanup или изменения других таблиц.

- [ ] **Step 5: Прогнать focused migration tests**

Run:

```powershell
dotnet test Wintime.Control.Tests.Integration/Wintime.Control.Tests.Integration.csproj --filter "FullyQualifiedName~OptimizeTelemetryIndexesMigrationTests" --logger "console;verbosity=normal"
```

Expected: 2/2 PASS. `UpAndDown` подтверждает исходные индексы, новый порядок `ImmId → Timestamp → ParameterName` и полное восстановление при `Down`; атомарность-тест подтверждает `42P07`, откат удалений и отсутствие target в истории.

- [ ] **Step 6: Commit**

```powershell
git add Wintime.Control.Infrastructure/Data/ControlDbContext.cs Wintime.Control.Infrastructure/Migrations Wintime.Control.Tests.Integration/Migrations/OptimizeTelemetryIndexesMigrationTests.cs
git commit -m "feat(telemetry): оптимизировать индексы телеметрии (PZP-39)" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

Expected: в commit входят только модель, новая миграция/designer/snapshot и новый тест; старые миграции не изменены.

---

### Task 2: Бессрочный клиентский таймаут только в migration runner

**Files:**
- Modify: `Wintime.Control.Migrations/MigrationRunner.cs:29-33`
- Test: `Wintime.Control.Tests.Integration/Migrations/MigrationRunnerTests.cs:1-72`

**Interfaces:**
- Consumes: существующий `public static Task<int> MigrationRunner.RunAsync(IConfiguration configuration, ILogger logger, CancellationToken cancellationToken = default)` и миграцию из Task 1.
- Produces: тот же публичный контракт runner; `db.Database.SetCommandTimeout(0)` действует на созданный внутри runner `ControlDbContext` до `MigrateAsync`. Коды `0`/`1`, логирование и обработка ошибок не меняются.

- [ ] **Step 1: Добавить failing regression-тест на ожидание DDL дольше CommandTimeout из строки подключения**

В `Wintime.Control.Tests.Integration/Migrations/MigrationRunnerTests.cs` добавить using:

```csharp
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
```

Добавить следующий тест после `SecondRun_SucceedsWithoutChangingMigrationHistory`:

```csharp
    [Fact]
    public async Task LongMigration_IgnoresConnectionStringCommandTimeout()
    {
        await using var db = NewContext(_postgres.GetConnectionString());
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var target = all.Single(m => m.EndsWith("_OptimizeTelemetryIndexes"));
        await migrator.MigrateAsync(all[all.IndexOf(target) - 1]);

        var builder = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString())
        {
            CommandTimeout = 1,
            Pooling = false
        };
        await using var blocker = new NpgsqlConnection(_postgres.GetConnectionString());
        await blocker.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand(
            "LOCK TABLE \"Telemetry\" IN ACCESS EXCLUSIVE MODE", blocker, transaction))
        {
            await lockCommand.ExecuteNonQueryAsync();
        }

        var run = RunAsync(builder.ConnectionString);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            run.IsCompleted.Should().BeFalse(
                "DDL должна ждать снятия блокировки, а не завершаться по CommandTimeout=1");
        }
        finally
        {
            await transaction.CommitAsync();
        }

        (await run).Should().Be(0);
    }
```

Блокировка гарантированно задерживает первый `DROP INDEX` новой миграции. Без `SetCommandTimeout(0)` runner получает таймаут через одну секунду и возвращает `1` до истечения двух секунд; с настройкой он остаётся заблокирован, после `Commit` завершает миграцию и возвращает `0`. `finally` обязателен, чтобы failed assertion не оставил блокировку.

- [ ] **Step 2: Запустить новый тест до реализации**

Run:

```powershell
dotnet test Wintime.Control.Tests.Integration/Wintime.Control.Tests.Integration.csproj --filter "FullyQualifiedName~LongMigration_IgnoresConnectionStringCommandTimeout" --logger "console;verbosity=normal"
```

Expected: BUILD SUCCEEDED, тест FAIL на `run.IsCompleted.Should().BeFalse`, потому что runner завершился ошибкой по `CommandTimeout=1`; блокировка снята в `finally`, контейнер удалён при dispose.

- [ ] **Step 3: Установить CommandTimeout = 0 перед MigrateAsync**

В `Wintime.Control.Migrations/MigrationRunner.cs` заменить участок после получения `db` на:

```csharp
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            // Большие DDL-миграции не ограничиваем клиентским таймаутом только в one-shot runner.
            db.Database.SetCommandTimeout(0);

            logger.LogInformation("Applying EF Core migrations.");
            await db.Database.MigrateAsync(cancellationToken);
```

Не добавлять параметр конфигурации и не менять `TelemetryAdministrationService`, API `Program.cs`, DI API, `UseNpgsql` в других проектах или строки подключения.

- [ ] **Step 4: Прогнать runner и migration regressions**

Run:

```powershell
dotnet test Wintime.Control.Tests.Integration/Wintime.Control.Tests.Integration.csproj --filter "FullyQualifiedName~MigrationRunnerTests|FullyQualifiedName~OptimizeTelemetryIndexesMigrationTests" --logger "console;verbosity=normal"
```

Expected: 7/7 PASS — пять `MigrationRunnerTests` и два новых migration-теста. Полный runner применяет `OptimizeTelemetryIndexes` на пустой БД; второй запуск возвращает `0` без изменения истории; unreachable/missing connection cases по-прежнему ненулевые; длительная DDL ждёт снятия блокировки.

- [ ] **Step 5: Commit**

```powershell
git add Wintime.Control.Migrations/MigrationRunner.cs Wintime.Control.Tests.Integration/Migrations/MigrationRunnerTests.cs
git commit -m "fix(migrations): снять клиентский таймаут длительных миграций (PZP-39)" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

Expected: commit содержит только runner и его тест.

---

### Task 3: Полная проверка схемы, запросов и .NET-набора

**Files:**
- Verify only: все файлы из Tasks 1–2.
- Verify unchanged: `VERSION`, `Wintime.Control.Infrastructure/Services/TelemetryAdministrationService.cs`, `Wintime.Control.API/Controllers/ImmController.cs`, API/UI/DTO/Compose.
- Add to final commit: `docs/superpowers/plans/2026-11-27-pzp-39-telemetry-indexes.md`

**Interfaces:**
- Consumes: итоговые EF-модель, миграция и runner из Tasks 1–2.
- Produces: подтверждённые build/test/model-diff результаты и чистая ветка; новых runtime-интерфейсов нет.

- [ ] **Step 1: Повторно подтвердить совместимость запросов без изменения кода**

Run:

```powershell
git grep -n -E '\.Telemetry|FROM "Telemetry"|JOIN "Telemetry"' -- Wintime.Control.API Wintime.Control.Infrastructure ':(exclude)Wintime.Control.Infrastructure/Migrations'
```

Проверить каждый найденный production case:
- `ImmController` читает окно с `ImmId`, диапазоном `Timestamp`, набором `ParameterName`; carry-in содержит `ImmId`, один `ParameterName` и `Timestamp < fromUtc` — оба запроса совместимы с `(ImmId, Timestamp, ParameterName)`.
- `TelemetryAdministrationService` статистика и очистка фильтруют только по `Timestamp`; `pg_indexes_size` продолжает возвращать фактический суммарный размер сокращённого набора индексов.
- `StoreTelemetryDataHandler` выполняет только запись и не требует отдельного индекса по `ParameterName`.
- В production нет запроса по одному `ParameterName` без `ImmId`; никакие найденные файлы в этом шаге не редактировать.

Expected: audit подтверждает отсутствие неподдерживаемых запросов; synthetic benchmark и `EXPLAIN` на маленькой Testcontainers-БД не выполнять.

- [ ] **Step 2: Собрать solution и прогнать все .NET unit/integration-тесты**

Run:

```powershell
dotnet restore Wintime.Control.sln
dotnet build Wintime.Control.sln --configuration Release --no-restore /p:SkipFrontendBuild=true
dotnet test Wintime.Control.Tests.Unit/Wintime.Control.Tests.Unit.csproj --configuration Release --no-build
dotnet test Wintime.Control.Tests.Integration/Wintime.Control.Tests.Integration.csproj --configuration Release --no-build
```

Expected: restore и BUILD SUCCEEDED; все unit и integration tests PASS, `Failed: 0`, включая существующие PZP-38 administration tests, два новых index migration tests и пять runner tests. Любой FAIL блокирует завершение; не маскировать его фильтром или пропуском.

- [ ] **Step 3: Проверить отсутствие pending model changes**

Run:

```powershell
dotnet ef migrations has-pending-model-changes --project Wintime.Control.Infrastructure --startup-project Wintime.Control.API --configuration Release --no-build
```

Expected: exit code `0`, EF сообщает об отсутствии pending model changes для `ControlDbContext`. Не создавать вторую миграцию для исправления snapshot: если команда показывает различия, вернуться к Task 1 и исправить исходную модель/новую миграцию до повторной полной проверки.

- [ ] **Step 4: Проверить границы изменений и неизменную версию выпуска**

Run:

```powershell
if ((Get-Content VERSION -Raw).Trim() -ne "1.39.0") { throw "PZP-39 входит в выпуск 1.39.0" }
if (git diff --name-only HEAD -- Wintime.Control.API Wintime-Control-Frontend docker-compose.dev.yml deploy) { throw "Обнаружены изменения вне границ PZP-39" }
if (git diff --name-only HEAD -- Wintime.Control.Infrastructure/Services/TelemetryAdministrationService.cs) { throw "PZP-38 cleanup изменён" }
git diff --check HEAD
```

Expected: `VERSION=1.39.0`; нет изменений API, frontend, Compose/deploy и PZP-38 cleanup; whitespace check PASS. Новый ADR не создавать.

- [ ] **Step 5: Зафиксировать план и проверить чистое дерево**

```powershell
git add docs/superpowers/plans/2026-11-27-pzp-39-telemetry-indexes.md
git commit -m "docs: добавить план оптимизации индексов телеметрии (PZP-39)" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
git status --short
```

Expected: коммит содержит только этот план; `git status --short` ничего не выводит. Не выполнять deploy и не создавать PR без отдельного указания пользователя.

## Final Gate

- После `Up` у `Telemetry` есть только один дополнительный индекс `IX_Telemetry_ImmId_Timestamp_ParameterName` со строгим порядком `ImmId`, `Timestamp`, `ParameterName`.
- После `Down` новый индекс отсутствует, три исходных восстановлены с прежними именами и порядком колонок.
- Ошибка создания индекса откатывает удаления старых индексов и запись migration history.
- Только one-shot runner имеет `CommandTimeout = 0`; тест с блокировкой доказывает ожидание дольше одной секунды и успешное завершение после снятия блокировки.
- Полная цепочка применяется на пустой PostgreSQL 16, повторный runner успешен и не меняет историю.
- API/UI/DTO/запросы/PZP-38/Compose не изменены, `VERSION=1.39.0`, ADR не добавлен.
- Solution собирается, все .NET unit/integration-тесты проходят, pending model changes отсутствуют, дерево чистое.
