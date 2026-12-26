param(
    # Явный путь к репозиторию коннектора относительно этого скрипта (deploy/smoke-test)
    [string]$ConnectorRepo,
    # Ветка, тег или коммит коннектора и эмулятора. По умолчанию — текущая ветка репозитория коннектора:
    # smoke-стенд проверяет изменения до их слияния в master
    [string]$ConnectorRef = "HEAD"
)

function Resolve-ConnectorRepository {
    param(
        [string]$ControlRoot,
        [string]$ScriptDir,
        [string]$Override
    )

    if (-not [string]::IsNullOrWhiteSpace($Override)) {
        $overridePath = [IO.Path]::IsPathRooted($Override) ? $Override : (Join-Path $ScriptDir $Override)
        return (Resolve-Path $overridePath).Path
    }

    # Обычный checkout: Sources/Control -> Sources/Connectors. В native worktree
    # поднимаемся по предкам ControlRoot до того же каталога Sources.
    for ($ancestor = Get-Item $ControlRoot; $null -ne $ancestor.Parent; $ancestor = $ancestor.Parent) {
        $candidate = Join-Path $ancestor.Parent.FullName "Connectors\Wintime.Connector.UsrModbus"
        if (Test-Path (Join-Path $candidate "Dockerfile") -PathType Leaf) {
            return (Resolve-Path $candidate).Path
        }
    }

    throw "Не найден репозиторий Wintime.Connector.UsrModbus. Укажите его через -ConnectorRepo."
}

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true   # non-zero exit from native tools -> terminating error
$ScriptDir   = $PSScriptRoot
$ControlRoot = (Resolve-Path (Join-Path $ScriptDir "..\..")).Path   # корень репо Control
$ConnRoot    = Resolve-ConnectorRepository -ControlRoot $ControlRoot -ScriptDir $ScriptDir -Override $ConnectorRepo

# Что именно проверяем: Control — рабочая папка как есть, коннектор и эмулятор — последний коммит ветки
$connCommit = git -C $ConnRoot rev-parse --short "$ConnectorRef^{commit}"
$connName   = $ConnectorRef -eq "HEAD" ? (git -C $ConnRoot rev-parse --abbrev-ref HEAD) : $ConnectorRef
Write-Host "Control:   $(git -C $ControlRoot rev-parse --abbrev-ref HEAD), $(git -C $ControlRoot rev-parse --short HEAD) + незакоммиченные правки, если есть"
Write-Host "Коннектор: $connName, $connCommit"
if ($ConnectorRef -eq "HEAD" -and (git -C $ConnRoot status --porcelain)) {
    Write-Warning "В репозитории коннектора есть незакоммиченные файлы, в образы они не попадут:"
    git -C $ConnRoot status --short
}

Write-Host "==> 1/8 Сборка фронта API..."
Push-Location (Join-Path $ControlRoot "Wintime-Control-Frontend")
npm ci
npm run build
Pop-Location

Write-Host "==> 2/8 Publish + образ API..."
Push-Location $ControlRoot
dotnet publish Wintime.Control.API -c Release -o .\publish\api /p:UseAppHost=false /p:SkipFrontendBuild=true
docker build -f Wintime.Control.API\Dockerfile.prod -t wintime/api:smoke-test .
Pop-Location

Write-Host "==> 3/8 Publish + образ migrations..."
Push-Location $ControlRoot
dotnet publish Wintime.Control.Migrations -c Release -o .\publish\migrations /p:UseAppHost=false
docker build -f Wintime.Control.Migrations\Dockerfile.prod -t wintime/migrations:smoke-test .
Pop-Location

Write-Host "==> 4/8 Publish + образ demo-tools (только для demo-db.ps1, в dist не сохраняется)..."
Push-Location $ControlRoot
dotnet publish Wintime.Control.DemoTools -c Release -o .\publish\demo-tools /p:UseAppHost=false
docker build -f Wintime.Control.DemoTools\Dockerfile.prod -t wintime/demo-tools:smoke-test .
Pop-Location

# Коннектор и эмулятор — из коммита, чтобы образ соответствовал известной версии.
# Checkout репозитория коннектора не меняется.
$connSrc = Join-Path ([IO.Path]::GetTempPath()) "wtctrl-connector-$connCommit-$PID"
New-Item -ItemType Directory -Force $connSrc | Out-Null
try {
    git -C $ConnRoot archive --format=zip -o "$connSrc.zip" $connCommit
    Expand-Archive "$connSrc.zip" $connSrc -Force

    Write-Host "==> 5/8 Образ коннектора ($connName, $connCommit)..."
    docker build -f (Join-Path $connSrc "Dockerfile") -t wintime/connector:smoke-test $connSrc

    Write-Host "==> 6/8 Образ эмулятора Borche ($connName, $connCommit)..."
    docker build -f (Join-Path $connSrc "Dockerfile.emulator") -t wintime/emulator:smoke-test $connSrc
}
finally {
    Remove-Item $connSrc, "$connSrc.zip" -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "==> 7/8 Базовые образы..."
docker pull postgres:16-alpine
docker pull eclipse-mosquitto:2.0

Write-Host "==> 8/8 docker save -> dist\images ..."
$imgDir = Join-Path $ScriptDir "dist\images"
New-Item -ItemType Directory -Force $imgDir | Out-Null
docker save wintime/api:smoke-test        -o (Join-Path $imgDir "api.tar")
docker save wintime/migrations:smoke-test  -o (Join-Path $imgDir "migrations.tar")
docker save wintime/connector:smoke-test  -o (Join-Path $imgDir "connector.tar")
docker save wintime/emulator:smoke-test   -o (Join-Path $imgDir "emulator.tar")
docker save postgres:16-alpine            -o (Join-Path $imgDir "postgres.tar")
docker save eclipse-mosquitto:2.0         -o (Join-Path $imgDir "mosquitto.tar")

Write-Host "Готово. Тарболы в $imgDir. Дальше: скопировать их в package\images\ и заархивировать package\ (см. ASSEMBLE.md)."
