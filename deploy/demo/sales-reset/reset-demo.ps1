# Сброс демо-базы Control перед показом. Запуск — двойной щелчок по reset-demo.cmd.
# Работает во встроенном Windows PowerShell 5.1. Рядом должны лежать demo-reset.key, known_hosts и
# reset-demo.config.psd1 — комплект собирает new-kit.ps1 (deploy/demo/ASSEMBLE.md).
# Коды: 0 — готово, 1 — ошибка или отказ, 2 — сброс прошёл, но сайт не ответил, 3 — потеряна связь, исход неизвестен.
# Файл хранить в UTF-8 с BOM: без него PowerShell 5.1 портит кириллицу.
param(
    [switch]$Yes,             # не спрашивать подтверждение
    [int]$PollSeconds = 10,
    [int]$RetrySeconds = 5,
    [int]$SiteTimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object Text.UTF8Encoding $false
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
# Относительные имена файлов в параметрах ssh: пробелы и кириллица в пути к папке не мешают
Set-Location -LiteralPath $PSScriptRoot

$Steps = @{
    1 = 'останавливаю демо и удаляю старую базу'
    2 = 'запускаю сервер базы данных'
    3 = 'создаю структуру базы и учётные записи'
    4 = 'готовлю загрузку данных'
    5 = 'загружаю данные (самый долгий шаг, около 5 минут)'
    6 = 'создаю план смен, литейщиков и рапорты (около 2 минут)'
    7 = 'запускаю демо'
}

function Stop-WithError([string]$Text, [int]$Code = 1) {
    Write-Host ''
    Write-Host "ОШИБКА. $Text" -ForegroundColor Red
    if ($script:cfg.Contact) { Write-Host "Если не получается: $($script:cfg.Contact)" }
    exit $Code
}

# Возвращает Code, Lines (stdout) и ErrorText (stderr)
function Invoke-Gate([string]$Command) {
    $ErrorActionPreference = 'Continue'   # в 5.1 строка в stderr при Stop обрывает скрипт
    $sshArgs = @('-n', '-T', '-F', 'none', '-i', 'demo-reset.key', '-p', $script:Port,
        '-o', 'IdentitiesOnly=yes', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
        '-o', 'UserKnownHostsFile=known_hosts', '-o', 'ConnectTimeout=15',
        '-o', 'ServerAliveInterval=10', '-o', 'ServerAliveCountMax=3',
        "$($script:cfg.User)@$($script:cfg.Host)", $Command)
    $all = @(& $script:Ssh @sshArgs 2>&1)
    $code = $LASTEXITCODE
    $err = (@($all | Where-Object { $_ -is [Management.Automation.ErrorRecord] }) | ForEach-Object { "$_" }) -join "`n"
    $lines = @($all | Where-Object { $_ -isnot [Management.Automation.ErrorRecord] } | ForEach-Object { "$_" })
    if ($code -ne 0) {
        # Эти ошибки повтором не лечатся
        if ($err -match 'Host key verification failed|IDENTIFICATION HAS CHANGED') {
            Stop-WithError 'Сервер не узнан: его отпечаток не совпал с сохранённым. Не продолжайте, сообщите об этом.'
        }
        if ($err -match 'Permission denied|UNPROTECTED PRIVATE KEY|Load key') {
            Stop-WithError "Сервер не принял ключ: он отозван или файл demo-reset.key повреждён.`n$err"
        }
        if ($code -ne 255) { Stop-WithError "Сервер отклонил команду (код $code). $err" }
    }
    return [pscustomobject]@{ Code = $code; Lines = $lines; ErrorText = $err }
}

# Сеть до сервера теряет часть подключений — повторяем. Повтор start безопасен: идущий сброс второй раз не начнётся.
function Invoke-GateWithRetry([string]$Command) {
    for ($i = 1; $i -le 8; $i++) {
        $r = Invoke-Gate $Command
        if ($r.Code -eq 0 -and $r.Lines.Count -gt 0) { return $r }
        if ($i -lt 8) {
            Write-Host "  нет связи с сервером, повторяю ($i)..." -ForegroundColor DarkGray
            Start-Sleep -Seconds $RetrySeconds
        }
    }
    $what = if ($Command -eq 'start') {
        'Неизвестно, начался ли сброс. Проверьте интернет и запустите скрипт снова: он покажет состояние.'
    } else { 'Сброс не запускался. Проверьте интернет и повторите.' }
    Stop-WithError "Нет связи с сервером. $what`n$($r.ErrorText)" $(if ($Command -eq 'start') { 3 } else { 1 })
}

function ConvertTo-Status($Reply) {
    return [pscustomobject]@{
        State    = $Reply.Lines[0] -replace '^STATE=', ''
        Finished = "$($Reply.Lines[1])" -replace '^FINISHED=', ''
        Log      = @($Reply.Lines | Select-Object -Skip 2)
    }
}

function Show-Steps([string[]]$Log) {
    foreach ($line in $Log) {
        if ($line -match '^==> (\d+)/(\d+) (.*)$' -and [int]$Matches[1] -gt $script:LastStep) {
            $n = [int]$Matches[1]; $total = [int]$Matches[2]
            $text = if ($total -eq $Steps.Count) { $Steps[$n] } else { $Matches[3] }
            $script:LastStep = $n
            Write-Host "  $(Get-Date -Format HH:mm)  Шаг $n из ${total}: $text"
        }
    }
}

function Wait-Reset {
    $script:LastStep = 0
    $started = Get-Date
    $lastContact = Get-Date
    $offline = $false
    while ($true) {
        $r = Invoke-Gate 'status'
        if ($r.Code -eq 0 -and $r.Lines.Count -ge 2) {
            if ($offline) { Write-Host '  связь восстановлена' -ForegroundColor DarkGray; $offline = $false }
            $lastContact = Get-Date
            $s = ConvertTo-Status $r
            Show-Steps $s.Log
            if ($s.State -eq 'done') { return }
            if ($s.State -ne 'running') {
                $file = Join-Path $PSScriptRoot ("reset-demo-error-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
                [IO.File]::WriteAllLines($file, [string[]]$s.Log, (New-Object Text.UTF8Encoding $true))
                Write-Host ''
                $s.Log | Select-Object -Last 8 | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkGray }
                Stop-WithError "Сброс прервался на сервере, демо сейчас может не работать. Можно запустить скрипт ещё раз.`nПодробности для отправки: $file"
            }
        } elseif (-not $offline) {
            $offline = $true
            Write-Host '  связь пропала, жду. Сброс на сервере продолжается сам.' -ForegroundColor Yellow
        }
        if (((Get-Date) - $lastContact).TotalMinutes -gt 15) {
            Stop-WithError 'Нет связи с сервером больше 15 минут. Сброс на сервере мог закончиться сам. Запустите скрипт снова: он покажет состояние.' 3
        }
        if (((Get-Date) - $started).TotalMinutes -gt 60) {
            Stop-WithError 'Сброс идёт больше часа, это ненормально. Сообщите об этом.' 3
        }
        Start-Sleep -Seconds $PollSeconds
    }
}

function Wait-Site {
    $deadline = (Get-Date).AddSeconds($SiteTimeoutSeconds)
    $last = ''
    do {
        try {
            if ((Invoke-WebRequest "$($cfg.Url)/health" -TimeoutSec 10 -UseBasicParsing).StatusCode -eq 200) { return }
        } catch { $last = $_.Exception.Message }
        Start-Sleep -Seconds 3
    } while ((Get-Date) -lt $deadline)
    Stop-WithError "База сброшена, но $($cfg.Url) пока не отвечает. Попробуйте открыть демо в браузере через пару минут.`n$last" 2
}

$cfg = @{}
foreach ($f in 'reset-demo.config.psd1', 'demo-reset.key', 'known_hosts') {
    if (-not (Test-Path -LiteralPath $f)) {
        Stop-WithError "Рядом со скриптом нет файла $f. Распакуйте архив целиком в папку и запустите reset-demo.cmd оттуда."
    }
}
$cfg  = Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'reset-demo.config.psd1')
$Port = if ($cfg.Port) { $cfg.Port } else { 22 }
$Ssh  = Join-Path $env:SystemRoot 'System32\OpenSSH\ssh.exe'
if (-not (Test-Path $Ssh)) {
    Stop-WithError 'В Windows не установлен «Клиент OpenSSH». Параметры → Приложения → Дополнительные компоненты → Добавить компонент.'
}

# ssh отвергает ключ, который могут читать другие пользователи: оставляем доступ только себе
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
& icacls.exe 'demo-reset.key' /inheritance:r /grant:r "*${sid}:F" | Out-Null

Write-Host "Сброс демо-базы Control: $($cfg.Url)" -ForegroundColor Cyan
Write-Host 'Связываюсь с сервером...'
$status = ConvertTo-Status (Invoke-GateWithRetry 'status')

if ($status.State -eq 'running') {
    Write-Host 'Сброс уже идёт, показываю его ход.'
} else {
    if ($status.State -eq 'done')   { Write-Host "Прошлый сброс завершён $($status.Finished) МСК." }
    if ($status.State -eq 'failed') { Write-Host "Прошлый сброс прервался $($status.Finished) МСК." -ForegroundColor Yellow }
    if (-not $Yes) {
        Write-Host ''
        Write-Host 'Все изменения в демо будут удалены. Около 10 минут демо не будет работать.'
        if ((Read-Host 'Начать сброс? Введите Д и нажмите Enter') -notmatch '^\s*(д|да|y|yes)\s*$') {
            Write-Host 'Отменено, ничего не изменено.'
            exit 1
        }
    }
    $r = Invoke-GateWithRetry 'start'
    $result = $r.Lines[0] -replace '^RESULT=', ''
    $note = ($r.Lines | Select-Object -Skip 1) -join "`n"
    switch ($result) {
        'started'  { Write-Host 'Сброс начался. Окно можно закрыть, сброс продолжится на сервере.' }
        'running'  { Write-Host 'Сброс уже идёт, показываю его ход.' }
        'too-late' { Write-Host ''; Write-Host "СБРОС НЕ ЗАПУЩЕН. $note" -ForegroundColor Yellow; exit 1 }
        default    { Stop-WithError "Сброс не запущен. $note" }
    }
}

Wait-Reset
Write-Host '  проверяю, что демо открывается...'
Wait-Site
Write-Host ''
Write-Host "ГОТОВО. Демо сброшено и работает: $($cfg.Url)" -ForegroundColor Green
exit 0
