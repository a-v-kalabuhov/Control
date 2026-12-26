#Requires -Version 7.3
# Smoke-стенд с данными публичного демо (package\docker-compose.test-demo.yml, http://localhost:5000).
#   .\demo-db.ps1 -Fresh      БД с нуля: миграции -> демо-аккаунты -> seed_demo.sql -> demo-tools -> эталонная копия.
#                             Нужен в первый раз, после смены версии и когда даты сида устарели
#   .\demo-db.ps1             быстрый сброс: рабочая БД пересоздаётся из эталонной копии, изменения и лицензия теряются
#   .\demo-db.ps1 -Start      запустить остановленный стенд без сброса: данные и лицензия сохраняются
#   .\demo-db.ps1 -Emulator   консоль эмулятора (виртуальный ТПА-06)
#   .\demo-db.ps1 -Stop       остановить стенд, данные сохраняются
# Образы — build-and-save.ps1. Данные обычного стенда и стенда отчётов лежат в других томах и не меняются.
# CmdletBinding: без него незнакомый параметр молча отбрасывается, и опечатка запускает сброс БД
[CmdletBinding()]
param([switch]$Fresh, [switch]$Start, [switch]$Emulator, [switch]$Stop)
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true
if (@($Fresh, $Start, $Emulator, $Stop).Where({ $_ }).Count -gt 1) { throw "-Fresh, -Start, -Emulator и -Stop взаимоисключающие" }
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$PackageDir = Join-Path $PSScriptRoot "package"
$SeedFile   = Join-Path $PSScriptRoot "..\demo\seed\seed_demo.sql"
$Compose    = Join-Path $PackageDir "docker-compose.test-demo.yml"
$Volume     = "wtctrl-smoke-demo_postgres_demo_data"
$Pg         = "wtctrl-smoke-postgres"
$Db         = "WintimeControlDb"
$Snapshot   = "WintimeControlDb_seed"

# Коннектор берёт список ТПА из Control. В сиде ТПА без типа коннектора: публичному демо он не нужен.
# Поэтому свободный ТПА-06 получает здесь копию своего шаблона с типом usr-modbus и псевдоним machine-01.
$BindImmSql = @'
INSERT INTO "Templates" ("Id","Name","Manufacturer","Model","Version","Author","JsonConfig","IsActive","CreatedAt","UpdatedAt","ConnectorType")
SELECT 'a3000000-0000-0000-0000-0000000000c4', t."Name" || ' (USR-Modbus)', t."Manufacturer", t."Model", t."Version", t."Author",
       t."JsonConfig", true, t."CreatedAt", t."UpdatedAt", 'usr-modbus'
FROM "Imms" i JOIN "Templates" t ON t."Id" = i."TemplateId"
WHERE i."Id" = 'b3000000-0000-0000-0000-000000000006'
ON CONFLICT ("Id") DO NOTHING;
UPDATE "Imms" SET "TemplateId" = 'a3000000-0000-0000-0000-0000000000c4', "ConnectorAlias" = 'machine-01'
WHERE "Id" = 'b3000000-0000-0000-0000-000000000006';
'@

function Invoke-Sql([string]$Sql, [string]$Database = "postgres") {
    # SQL — через stdin: кавычки имён таблиц не проходят через разбор аргументов
    $Sql | docker exec -i $Pg psql -U postgres -d $Database -v ON_ERROR_STOP=1 -qAt
}

function Copy-Database([string]$From, [string]$To) {
    Invoke-Sql "DROP DATABASE IF EXISTS `"$To`" WITH (FORCE);"
    Invoke-Sql "CREATE DATABASE `"$To`" TEMPLATE `"$From`" STRATEGY FILE_COPY;"
}

function Start-Api([string[]]$UpArgs = @('--force-recreate')) {
    try { docker compose -f $Compose up -d @UpArgs migrations api }
    catch {
        docker compose -f $Compose logs --tail 100 migrations api
        throw
    }
}

if ($Stop) { docker compose -f $Compose down; return }
if ($Emulator) {
    # --use-aliases: иначе коннектор не найдёт эмулятор по имени "emulator"
    docker compose -f $Compose run --rm -it --use-aliases emulator --config-dir /app/config
    return
}

# Все проверки — до первого изменения
if (-not (Test-Path (Join-Path $PackageDir ".env"))) { throw "Нет package\.env — скопируйте .env.example и заполните" }
if (-not (Select-String -Quiet -Path (Join-Path $PackageDir ".env") -Pattern '^INSTALLATION_ID=\S')) {
    throw "В package\.env нет INSTALLATION_ID — сгенерируйте один раз ([guid]::NewGuid()) и больше не меняйте"
}
if ($Fresh) {
    foreach ($name in 'api', 'migrations', 'demo-tools', 'connector') {
        if (-not (docker images -q "wintime/${name}:smoke-test")) {
            throw "Нет образа wintime/${name}:smoke-test — сначала .\build-and-save.ps1"
        }
    }
} elseif ((docker volume ls -q) -notcontains $Volume) {
    throw "Стенд ещё не наполнен — выполните .\demo-db.ps1 -Fresh"
}

$sw = [Diagnostics.Stopwatch]::StartNew()
Write-Host "==> Останавливаю другие smoke-стенды (общие порты и имена контейнеров; их данные сохраняются)..."
foreach ($file in 'docker-compose.test.yml', 'docker-compose.test-report.yml') {
    docker compose -f (Join-Path $PackageDir $file) down
}

if ($Fresh) {
    Write-Host "==> Удаляю демо-БД и её эталон, поднимаю пустой postgres..."
    docker compose -f $Compose down -v
    docker compose -f $Compose up -d --wait postgres

    Write-Host "==> Миграции и демо-аккаунты..."
    Start-Api
    for ($i = 1; ; $i++) {
        $accounts = Invoke-Sql "SELECT count(*) FROM `"Users`" WHERE `"UserName`" IN ('manager', 'adjuster', 'shiftlead');" $Db
        if ($accounts -eq '3') { break }
        if ($i -ge 60) {
            docker compose -f $Compose logs --tail 50 api
            throw "API не создал демо-аккаунты за 2 мин"
        }
        Start-Sleep -Seconds 2
    }
    # Фоновые воркеры API не должны видеть наполовину загруженные данные
    docker compose -f $Compose stop api

    Write-Host "==> Сид (несколько минут)..."
    docker cp $SeedFile "${Pg}:/tmp/seed.sql"
    docker exec $Pg psql -q -U postgres -d $Db -v ON_ERROR_STOP=1 -f /tmp/seed.sql | Out-Null
    Write-Host "==> План смен, литейщики, рапорты (demo-tools)..."
    docker compose -f $Compose run -T --rm --no-deps demo-tools

    Write-Host "==> Сохраняю эталонную копию..."
    Copy-Database $Db $Snapshot
} else {
    docker compose -f $Compose up -d --wait postgres
    # Проверка до удаления рабочей БД: прерванный -Fresh эталона не оставляет
    if ((Invoke-Sql "SELECT count(*) FROM pg_database WHERE datname = '$Snapshot';") -ne '1') {
        throw "Нет эталонной копии (прошлый -Fresh не завершился) — выполните .\demo-db.ps1 -Fresh"
    }
    if (-not $Start) {
        Write-Host "==> Восстанавливаю БД из эталона..."
        docker compose -f $Compose stop api
        Copy-Database $Snapshot $Db
    }
}

if (-not $Start) {
    Write-Host "==> Привязываю ТПА-06 к коннектору..."
    Invoke-Sql $BindImmSql $Db
}

Write-Host "==> Запускаю API и коннектор..."
# migrations применит к БД миграции новее эталона. При -Start работающие контейнеры не пересоздаются
if ($Start) { Start-Api @() } else { Start-Api }
docker compose -f $Compose up -d connector
for ($i = 1; ; $i++) {
    try { if ((Invoke-WebRequest "http://localhost:5000/health" -TimeoutSec 5).StatusCode -eq 200) { break } } catch { }
    if ($i -ge 60) {
        docker compose -f $Compose logs --tail 50 api
        throw "http://localhost:5000/health не отвечает 200"
    }
    Start-Sleep -Seconds 2
}

$seededAt = [DateTimeOffset]::Parse((Invoke-Sql "SELECT to_char(max(`"ClosedAt`") AT TIME ZONE 'UTC', 'YYYY-MM-DD`"T`"HH24:MI:SS`"Z`"') FROM `"ShiftClosures`";" $Db))
Write-Host ("Готово за {0:mm\:ss}: http://localhost:5000, вход admin / Admin123!" -f $sw.Elapsed)
if (-not $Start) {
    Write-Host "Для данных с эмулятора загрузите лицензию: Настройки -> Лицензии коннекторов (после сброса БД — заново)"
}
Write-Host ("Последняя закрытая смена в данных: {0:dd.MM.yyyy HH:mm}" -f $seededAt.LocalDateTime)
if (([DateTimeOffset]::UtcNow - $seededAt).TotalHours -gt 48) {
    Write-Warning "Даты сида устарели: «текущих» смен и заданий может не быть. Обновить — .\demo-db.ps1 -Fresh"
}
