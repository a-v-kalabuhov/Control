#Requires -Version 7.3
# Собирает комплект «сброс демо» для ноутбука продажника: новый SSH-ключ, отпечаток сервера, настройки, скрипты.
# На VPS ничего не меняет — печатает команду, которой ключ туда добавляют. Подробно — ../ASSEMBLE.md.
#   .\new-kit.ps1 -Contact "к кому обращаться при ошибке"
param(
    [string]$Contact = '',
    [string]$ConfigPath = (Join-Path $PSScriptRoot '..\deploy.local.psd1'),
    [string]$KnownHostsFile = (Join-Path $HOME '.ssh\known_hosts'),
    [string]$OutDir = (Join-Path $PSScriptRoot 'dist')      # в .gitignore: внутри закрытый ключ
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (Test-Path $OutDir) { throw "$OutDir уже есть, в нём действующий ключ. Для нового комплекта удалите папку, а старый ключ отзовите на VPS" }
$cfg  = Import-PowerShellDataFile $ConfigPath
$port = if ($cfg.Port) { $cfg.Port } else { 22 }

# Отпечаток — только из своего known_hosts: ssh-keyscan поверил бы любому, кто ответил
$name = if ($port -eq 22) { $cfg.Host } else { "[$($cfg.Host)]:$port" }
$PSNativeCommandUseErrorActionPreference = $false
$known = @(ssh-keygen -F $name -f $KnownHostsFile | Where-Object { $_ -and $_ -notmatch '^#' })
$PSNativeCommandUseErrorActionPreference = $true
if (-not $known) { throw "В $KnownHostsFile нет $name — сначала подключитесь к серверу со своей машины" }

$kit = Join-Path $OutDir 'control-demo-reset'
New-Item -ItemType Directory -Force $kit | Out-Null
$key = Join-Path $kit 'demo-reset.key'
ssh-keygen -q -t ed25519 -N '' -C 'demo-sales-reset' -f $key
$pub = (Get-Content "$key.pub" -Raw).Trim()
Remove-Item "$key.pub"
[IO.File]::WriteAllText((Join-Path $kit 'known_hosts'), ($known -join "`n") + "`n")
Copy-Item (Join-Path $PSScriptRoot 'reset-demo.cmd'), (Join-Path $PSScriptRoot 'reset-demo.ps1') $kit

function ConvertTo-Literal([string]$Text) { "'" + [Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($Text) + "'" }
$config = @"
@{
    Host    = $(ConvertTo-Literal $cfg.Host)
    Port    = $port
    User    = $(ConvertTo-Literal $cfg.User)
    Url     = $(ConvertTo-Literal "https://$($cfg.Domain)")
    Contact = $(ConvertTo-Literal $Contact)
}
"@
# BOM: PowerShell 5.1 читает файл без него в ANSI
[IO.File]::WriteAllText((Join-Path $kit 'reset-demo.config.psd1'), $config, [Text.UTF8Encoding]::new($true))

$line = "restrict,command=`"bash ~/$($cfg.RemoteDir)/reset-gate.sh`" $pub"
$lineFile = Join-Path $OutDir 'authorized_keys.line'
[IO.File]::WriteAllText($lineFile, "`n$line`n")     # пустая строка: прошлая могла остаться без перевода строки
$zip = Join-Path $OutDir 'control-demo-reset.zip'
Compress-Archive -Path $kit -DestinationPath $zip

Write-Host "Комплект: $zip (внутри закрытый ключ — передавать только лично продажнику)"
Write-Host 'Добавить ключ на VPS (один раз, из PowerShell):'
Write-Host "  Get-Content '$lineFile' | ssh $($cfg.User)@$($cfg.Host) `"tr -d '\r' >> ~/.ssh/authorized_keys`""
