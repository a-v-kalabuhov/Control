#Requires -Version 7.3
# Деплой публичного демо Control на VPS (controldemo.ru). Подробно — ASSEMBLE.md.
#   .\deploy.ps1               сборка образов api, migrations, demo-tools -> доставка -> пакет на VPS ->
#                              stop API -> migrations -> API -> проверка
#   .\deploy.ps1 -ResetDb      то же + сброс БД: сид и утилита demo-tools (~10 мин)
#   .\deploy.ps1 -ResetDbOnly  только сброс БД (перед показом)
#   .\deploy.ps1 -Certs        только сертификат (fullchain + ключ) на VPS и перезапуск API
#   -Delivery Registry|Scp     доставка образов: push/pull через GHCR или docker save + scp без реестра
#                              (умолчание — ключ Delivery в deploy.local.psd1, без него — Registry)
#   -Force                     не проверять чистоту дерева и то, что VERSION поднят
param(
    [switch]$ResetDb,
    [switch]$ResetDbOnly,
    [switch]$Certs,
    [ValidateSet('Registry', 'Scp')][string]$Delivery,
    [switch]$Force
)
$ErrorActionPreference = "Stop"
if ($Certs -and ($ResetDb -or $ResetDbOnly -or $Force)) { throw "-Certs запускается отдельно от других флагов" }
if ($ResetDb -and $ResetDbOnly) { throw "-ResetDb и -ResetDbOnly взаимоисключающие" }
[Console]::OutputEncoding = [Text.Encoding]::UTF8   # кириллица из лога на VPS
$PSNativeCommandUseErrorActionPreference = $true
$ScriptDir    = $PSScriptRoot
$ControlRoot  = (Resolve-Path (Join-Path $ScriptDir "..\..")).Path
$PackageDir   = Join-Path $ScriptDir "package"
$SeedFile     = Join-Path $ScriptDir "seed\seed_demo.sql"
$Registry     = "ghcr.io/a-v-kalabuhov/control"
$Images       = @('api', 'migrations', 'demo-tools')
$ApiContainer = "wtctrl-demo-api"
$MigrationsContainer = "wtctrl-demo-migrations"
$MinFreeMb    = 1536

$cfgPath = Join-Path $ScriptDir "deploy.local.psd1"
if (-not (Test-Path $cfgPath)) {
    throw "Нет $cfgPath — скопируйте deploy.local.example.psd1 и заполните (ASSEMBLE.md, «Первичная настройка»)"
}
$cfg     = Import-PowerShellDataFile $cfgPath
$Target  = "$($cfg.User)@$($cfg.Host)"
$Remote  = $cfg.RemoteDir
$SshOpts = @("-o", "BatchMode=yes", "-o", "ServerAliveInterval=30", "-o", "ConnectTimeout=15")
if (-not $Delivery) { $Delivery = if ($cfg.Delivery) { $cfg.Delivery } else { 'Registry' } }
if ($Delivery -notin 'Registry', 'Scp') { throw "Delivery = '$Delivery' в deploy.local.psd1: ожидается Registry или Scp" }

# VPS иногда не принимает подключение, если ssh идут подряд (код 255) — повторяем до 4 раз.
# Любой другой ненулевой код — ошибка самой удалённой команды, её не повторяем.
function Invoke-WithRetry([scriptblock]$Call, [string]$What) {
    for ($i = 1; ; $i++) {
        $PSNativeCommandUseErrorActionPreference = $false
        $out = & $Call
        $code = $LASTEXITCODE
        $PSNativeCommandUseErrorActionPreference = $true
        if ($code -ne 255 -or $i -ge 4) { break }
        Write-Host "    нет связи с VPS ($What), повтор через 10 с..."
        Start-Sleep -Seconds 10
    }
    if ($code -ne 0) { throw "${What}: код $code" }
    return $out
}

function Invoke-Remote([string]$Command) { Invoke-WithRetry { ssh @SshOpts $Target $Command } "ssh" }

function Copy-ToRemote([string[]]$Files, [string]$Dest) { Invoke-WithRetry { scp @SshOpts @Files "${Target}:$Dest" } "scp" }

function Get-RemoteImage([string]$Container) {
    # контейнера может ещё не быть — тогда пустая строка
    $img = Invoke-Remote "docker inspect -f '{{.Config.Image}}' $Container 2>/dev/null || true"
    return "$img".Trim()
}

function Assert-FreeSpace {
    # Место — на диске с данными Docker (на демо это отдельный сетевой диск), а не на /
    # Без двойных кавычек внутри: pwsh передаёт их в ssh экранированными (\"), и удалённая команда ломается
    $mb = [int]("$(Invoke-Remote "df -BM --output=avail `$(docker info -f {{.DockerRootDir}}) | tail -1")" -replace '\D', '')
    if ($mb -lt $MinFreeMb) { throw "На VPS свободно $mb МБ, нужно не меньше $MinFreeMb МБ (ASSEMBLE.md, «Диск»)" }
}

function Assert-ResetDbOnlyPrerequisites {
    Write-Host "==> Проверка пакета и образов $($Images -join ', ') на VPS ($Delivery)..."
    $base = "cd $Remote && test -f .env && grep -q '^APP_VERSION=.' .env && docker compose config --services | grep -qx migrations && docker compose --profile tools config --services | grep -qx demo-tools"
    # Registry — скачать образы версии из .env; Scp — реестр не трогаем, образы уже загружены деплоем
    $images = if ($Delivery -eq 'Registry') {
        "docker compose pull $($Images -join ' ')"
    } else {
        "v=`$(sed -n 's/^APP_VERSION=//p' .env | tail -1) && for s in $($Images -join ' '); do docker image inspect $Registry/`${s}:`$v > /dev/null || exit 1; done"
    }
    try {
        Invoke-Remote "$base && $images"
    } catch {
        throw "Нельзя безопасно запустить -ResetDbOnly: на VPS не подтверждены APP_VERSION, сервисы migrations и demo-tools и образы $($Images -join ', ') ($Delivery). Сначала выполните обычный деплой версии 1.42+: .\deploy\demo\deploy.ps1 -Delivery $Delivery. Сброс не запускался, файлы пакета и БД не изменялись. $($_.Exception.Message)"
    }
}

function Wait-Site {
    $url = "https://$($cfg.Domain)/health"
    $lastErr = ""
    for ($i = 0; $i -lt 24; $i++) {
        try {
            $r = Invoke-WebRequest $url -TimeoutSec 10 -UseBasicParsing
            if ($r.StatusCode -eq 200) { Write-Host "    $url -> 200"; return }
        } catch { $lastErr = $_.Exception.Message }
        Start-Sleep -Seconds 5
    }
    Invoke-Remote "cd $Remote && docker compose logs --tail 100 migrations api"
    throw "$url не отвечает 200 за 2 мин. Последняя ошибка: $lastErr"
}

# Сброс БД идёт на VPS в фоне (nohup): обрыв SSH или закрытая крышка ноутбука его не останавливают.
# Здесь только опрашиваем лог раз в 30 с. Сид + утилита: таймаут 120 мин.
function Invoke-ResetDb([bool]$AlreadyRunning) {
    $log = "$Remote/reset-db.log"
    if ($AlreadyRunning) {
        Write-Host "    сброс уже идёт — слежу за его логом"
    } else {
        # pgrep в эту же команду не ставить: её строка содержит «reset-db.sh» и pgrep -f найдёт сам себя.
        # От двойного запуска защищают проверка $resetRunning в начале скрипта и flock в reset-db.sh.
        Invoke-Remote "cd $Remote && nohup bash reset-db.sh > reset-db.log 2>&1 < /dev/null &" | Out-Null
    }
    $seen = 0
    $started = Get-Date
    while ($true) {
        Start-Sleep -Seconds 30
        if (((Get-Date) - $started).TotalMinutes -gt 120) {
            throw "Сброс БД не завершился за 120 мин — см. ~/$log"
        }
        $PSNativeCommandUseErrorActionPreference = $false   # временный сбой SSH не должен ронять опрос
        $lines = @(ssh @SshOpts $Target "cat $log 2>/dev/null || true")   # лога ещё нет — не «нет связи»
        $sshOk = $LASTEXITCODE -eq 0
        $PSNativeCommandUseErrorActionPreference = $true
        if (-not $sshOk) { Write-Host "    (нет связи с VPS, повторяю)"; continue }
        if ($lines.Count -gt $seen) {
            $lines[$seen..($lines.Count - 1)] | ForEach-Object { Write-Host "    $_" }
            $seen = $lines.Count
        }
        if ($lines -contains "Сброс БД завершён.") { return }
        $PSNativeCommandUseErrorActionPreference = $false
        ssh @SshOpts $Target "pgrep -f '[r]eset-db.sh'" | Out-Null
        $pgrepCode = $LASTEXITCODE
        $PSNativeCommandUseErrorActionPreference = $true
        if ($pgrepCode -eq 0) { continue }                 # процесс жив
        if ($pgrepCode -ne 1) { Write-Host "    (нет связи с VPS, повторяю)"; continue }   # 255 и т.п. — неизвестно
        # Процесса нет: он мог завершиться между cat и pgrep — перечитать лог ещё раз
        $PSNativeCommandUseErrorActionPreference = $false
        $final = @(ssh @SshOpts $Target "cat $log 2>/dev/null || true")
        $finalOk = $LASTEXITCODE -eq 0
        $PSNativeCommandUseErrorActionPreference = $true
        if (-not $finalOk) { continue }
        if ($final -contains "Сброс БД завершён.") {
            if ($final.Count -gt $seen) { $final[$seen..($final.Count - 1)] | ForEach-Object { Write-Host "    $_" } }
            return
        }
        Invoke-Remote "tail -n 30 $log"
        throw "Сброс БД упал — см. ~/$log"
    }
}

function Publish-Certs {
    $local = Join-Path $PackageDir "certs"
    New-Item -ItemType Directory -Force $local | Out-Null
    # Kestrel отдаёт цепочку из Path: сертификат домена + сертификат УЦ
    $chain = (Get-Content $cfg.CertFile -Raw).TrimEnd() + "`n" + (Get-Content $cfg.CaFile -Raw).TrimEnd() + "`n"
    [IO.File]::WriteAllText((Join-Path $local "fullchain.pem"), $chain)
    Copy-Item $cfg.KeyFile (Join-Path $local "privkey.pem") -Force
    Invoke-Remote "mkdir -p $Remote/certs"
    Copy-ToRemote @((Join-Path $local "fullchain.pem"), (Join-Path $local "privkey.pem")) "$Remote/certs/"
    # API в контейнере работает от пользователя app (не deploy) — ему нужно чтение файлов
    Invoke-Remote "chmod 755 $Remote/certs && chmod 644 $Remote/certs/fullchain.pem $Remote/certs/privkey.pem"
}

function Build-Images([string]$Version) {
    Write-Host "==> Сборка фронта..."
    Push-Location (Join-Path $ControlRoot "Control-Frontend")
    try { npm ci; npm run build } finally { Pop-Location }
    Write-Host "==> Publish и образы $($Images -join ', ') $Version..."
    Push-Location $ControlRoot
    try {
        # Образ копирует publish\<имя> целиком: старые файлы прошлых сборок раздувают его (API — 477 МБ вместо 113)
        foreach ($name in $Images) {
            $dir = Join-Path $ControlRoot "publish\$name"
            if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
        }
        dotnet publish Control.API -c Release -o .\publish\api /p:UseAppHost=false /p:SkipFrontendBuild=true
        dotnet publish Control.Migrations -c Release -o .\publish\migrations /p:UseAppHost=false
        dotnet publish Control.DemoTools -c Release -o .\publish\demo-tools /p:UseAppHost=false
        docker build -f Control.API\Dockerfile.prod -t "$Registry/api:$Version" -t "$Registry/api:latest" .
        docker build -f Control.Migrations\Dockerfile.prod -t "$Registry/migrations:$Version" -t "$Registry/migrations:latest" .
        docker build -f Control.DemoTools\Dockerfile.prod -t "$Registry/demo-tools:$Version" -t "$Registry/demo-tools:latest" .
    } finally { Pop-Location }
}

function Push-Images([string]$Version) {
    Write-Host "==> Push в GHCR (нужен docker login ghcr.io)..."
    foreach ($name in $Images) {
        docker push "$Registry/${name}:$Version"
        docker push "$Registry/${name}:latest"
    }
}

# Доставка без реестра: один tar трёх образов (общие слои — один раз), gzip средствами .NET (в pwsh 7.3
# пайп между внешними командами портит бинарный поток), scp с повтором, на VPS — docker load.
# Теги сохраняют имя реестра, поэтому compose не меняется и pull не нужен.
function Send-ImagesByScp([string]$Version) {
    $tar = Join-Path ([IO.Path]::GetTempPath()) "wtctrl-demo-images-$Version.tar"
    $gz  = "$tar.gz"
    try {
        Write-Host "==> docker save $($Images -join ', ') $Version..."
        docker save -o $tar @($Images | ForEach-Object { "$Registry/${_}:$Version" })
        Write-Host "==> Сжатие..."
        $in = [IO.File]::OpenRead($tar)
        try {
            $out = [IO.File]::Create($gz)
            try {
                $zip = [IO.Compression.GZipStream]::new($out, [IO.Compression.CompressionLevel]::Optimal)
                try { $in.CopyTo($zip) } finally { $zip.Dispose() }
            } finally { $out.Dispose() }
        } finally { $in.Dispose() }
        Write-Host ("==> scp {0:N0} МБ на VPS..." -f ((Get-Item $gz).Length / 1MB))
        Copy-ToRemote @($gz) "$Remote/"
        $name = Split-Path $gz -Leaf
        Write-Host "==> docker load на VPS..."
        Invoke-Remote "cd $Remote && gunzip -c $name | docker load && rm -f $name" | Out-Null
    } finally {
        Remove-Item $tar, $gz -Force -ErrorAction SilentlyContinue
    }
}

# Образ demo-tools не держит контейнер (docker compose run --rm), поэтому `docker image prune -af` удалил бы его
# и сломал следующий -ResetDbOnly в режиме Scp. Удаляем образы control/* других версий и висячие слои.
function Remove-OldImages([string]$Version) {
    Invoke-Remote "docker images --format '{{.Repository}}:{{.Tag}}' | grep '^$Registry/' | grep -v ':${Version}`$' | xargs -r docker rmi > /dev/null 2>&1; docker image prune -f > /dev/null; true" | Out-Null
}

try { Invoke-Remote "true" }
catch { throw "Нет входа по ключу на $Target — см. ASSEMBLE.md, «Первичная настройка», шаг 1" }

if ($Certs) {
    Publish-Certs
    Invoke-Remote "cd $Remote && if docker compose ps -q api 2>/dev/null | grep -q .; then docker compose restart api; fi"
    Write-Host "Сертификат обновлён."
    return
}

# Пока идёт сброс БД, пакет и сид на VPS трогать нельзя: psql читает seed_demo.sql, scp его бы перезаписал.
$resetRunning = "$(Invoke-Remote "pgrep -f '[r]eset-db.sh' >/dev/null && echo yes || echo no")".Trim() -eq "yes"
if ($resetRunning -and -not $ResetDbOnly) {
    throw "На VPS идёт сброс БД — деплой после его окончания (дождаться: .\deploy\demo\deploy.ps1 -ResetDbOnly)"
}

if ($ResetDbOnly) {
    if (-not $resetRunning) {
        Assert-ResetDbOnlyPrerequisites
        Copy-ToRemote @((Join-Path $PackageDir "reset-db.sh"), (Join-Path $PackageDir "reset-gate.sh"), $SeedFile) "$Remote/"
    }
} else {
    $Version = (Get-Content (Join-Path $ControlRoot "VERSION") -Raw).Trim()
    Write-Host "==> Версия $Version, доставка $Delivery"
    if (-not $Force) {
        if (git -C $ControlRoot status --porcelain) { throw "Рабочее дерево не чистое — закоммитьте изменения (или -Force)" }
        if ((Get-RemoteImage $ApiContainer) -eq "$Registry/api:$Version") { throw "На VPS уже $Version — поднимите VERSION (или -Force)" }
    }
    Assert-FreeSpace
    try { Invoke-Remote "test -f $Remote/.env && test -f $Remote/certs/fullchain.pem && test -f $Remote/certs/privkey.pem" }
    catch { throw "На VPS нет $Remote/.env или сертификата — ASSEMBLE.md, «Первичная настройка», шаги 5–6" }
    Build-Images $Version
    if ($Delivery -eq 'Registry') { Push-Images $Version } else { Send-ImagesByScp $Version }

    Write-Host "==> Пакет на VPS..."
    Invoke-Remote "mkdir -p $Remote"
    Copy-ToRemote @((Join-Path $PackageDir "docker-compose.yml"), (Join-Path $PackageDir "mosquitto.conf"),
                    (Join-Path $PackageDir ".env.example"), (Join-Path $PackageDir "reset-db.sh"),
                    (Join-Path $PackageDir "reset-gate.sh"), $SeedFile) "$Remote/"

    Write-Host "==> Версия в .env, остановка API, миграции, запуск API..."
    # pull — явным списком: без имён compose пропускает сервисы с profiles (demo-tools)
    $pull = if ($Delivery -eq 'Registry') { " && docker compose pull $($Images -join ' ')" } else { "" }
    try {
        $newInstallationId = [guid]::NewGuid().ToString()
        Invoke-Remote "cd $Remote && (grep -q '^INSTALLATION_ID=.' .env || printf '\nINSTALLATION_ID=%s\n' $newInstallationId >> .env)"
        Invoke-Remote "cd $Remote && sed -i '/^API_TAG=/d;/^APP_VERSION=/d' .env && printf '\nAPP_VERSION=%s\n' $Version >> .env$pull"
        Invoke-Remote "cd $Remote && docker compose stop api"
        Invoke-Remote "cd $Remote && docker compose up -d --force-recreate migrations api"
    } catch {
        $PSNativeCommandUseErrorActionPreference = $false
        ssh @SshOpts $Target "cd $Remote && docker compose logs --tail 100 migrations api"
        $PSNativeCommandUseErrorActionPreference = $true
        throw
    }
    Wait-Site
    $apiImage = Get-RemoteImage $ApiContainer
    if ($apiImage -ne "$Registry/api:$Version") { throw "На VPS запущен $apiImage, ожидался $Registry/api:$Version" }
    $migrationsImage = Get-RemoteImage $MigrationsContainer
    if ($migrationsImage -ne "$Registry/migrations:$Version") { throw "На VPS миграции выполнены образом $migrationsImage, ожидался $Registry/migrations:$Version" }
    Remove-OldImages $Version
}

if ($ResetDb -or $ResetDbOnly) {
    Write-Host "==> Сброс БД: сид и утилита demo-tools (~10 мин, в фоне на VPS, лог ~/$Remote/reset-db.log)..."
    Invoke-ResetDb $resetRunning
    Wait-Site
}

Write-Host "Готово: https://$($cfg.Domain)"
