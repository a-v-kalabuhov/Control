param(
    # Явный путь к репозиторию коннектора относительно этого скрипта (deploy/opc-ua)
    [string]$ConnectorRepo,
    # Ветка, тег или коммит коннектора. По умолчанию — текущая ветка репозитория коннектора
    [string]$ConnectorRef = "HEAD"
)

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true   # non-zero exit from native tools -> terminating error
$ScriptDir   = $PSScriptRoot
$ControlRoot = (Resolve-Path (Join-Path $ScriptDir "..\..")).Path   # корень репо Control
. (Join-Path $ScriptDir "..\connector-source.ps1")
$ConnRoot    = Resolve-ConnectorRepository -Name Control.Connector.OpcUa -ControlRoot $ControlRoot -ScriptDir $ScriptDir -Override $ConnectorRepo

# Это поставка заказчику: образ собирается из коммита, чтобы соответствовать известной версии.
# Checkout репозитория коннектора не меняется.
$connCommit = git -C $ConnRoot rev-parse "$ConnectorRef^{commit}"
$connName   = $ConnectorRef -eq "HEAD" ? (git -C $ConnRoot rev-parse --abbrev-ref HEAD) : $ConnectorRef
Write-Host "Коннектор: $connName, $connCommit"
if ($ConnectorRef -eq "HEAD" -and (git -C $ConnRoot status --porcelain)) {
    Write-Warning "В репозитории коннектора есть незакоммиченные файлы, в образ они не попадут:"
    git -C $ConnRoot status --short
}

$connSrc = Join-Path ([IO.Path]::GetTempPath()) "wtctrl-opc-ua-$($connCommit.Substring(0, 8))-$PID"
try {
    Export-ConnectorSource -Repo $ConnRoot -Commit $connCommit -Destination $connSrc

    Write-Host "==> 1/2 Образ коннектора ($connName, $connCommit)..."
    docker build -f (Join-Path $connSrc "Dockerfile") --label "org.opencontainers.image.revision=$connCommit" `
        -t control/connector-opc-ua:pilot $connSrc
}
finally {
    Remove-Item $connSrc, "$connSrc.zip", "$connSrc-sub.zip" -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "==> 2/2 docker save -> dist\images ..."
$imgDir = Join-Path $ScriptDir "dist\images"
New-Item -ItemType Directory -Force $imgDir | Out-Null
docker save control/connector-opc-ua:pilot -o (Join-Path $imgDir "connector-opc-ua.tar")

Write-Host "Готово: $(Join-Path $imgDir 'connector-opc-ua.tar'). Дальше — см. ASSEMBLE.md."
