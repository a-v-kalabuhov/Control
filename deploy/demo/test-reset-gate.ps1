#Requires -Version 7.3
# Локальная проверка сброса с ноутбука продажника. Контейнер с настоящим sshd играет VPS: в нём настоящий
# package\reset-gate.sh, а reset-db.sh, docker и date подменены. Комплект собирает new-kit.ps1, клиент
# reset-demo.ps1 запускается в Windows PowerShell 5.1, как у продажника. Настоящий VPS не затрагивается.
#   -ApkMirror https://mirror.yandex.ru/mirrors/alpine   если dl-cdn.alpinelinux.org недоступен
param([string]$ApkMirror = 'https://dl-cdn.alpinelinux.org/alpine')
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$C     = 'wtctrl-reset-gate-test'
$Ssh   = Join-Path $env:SystemRoot 'System32\OpenSSH\ssh.exe'
$Sftp  = Join-Path $env:SystemRoot 'System32\OpenSSH\sftp.exe'
# Пробел и кириллица в пути — намеренно
$Tmp   = Join-Path ([IO.Path]::GetTempPath()) "wtctrl reset тест $PID"
$Kit   = Join-Path $Tmp 'dist\control-demo-reset'
$script:Failed = 0
$script:Passed = 0

function Assert([string]$What, [bool]$Ok, $Details = '') {
    if ($Ok) { $script:Passed++; Write-Host "  ok    $What" -ForegroundColor Green }
    else { $script:Failed++; Write-Host "  FAIL  $What" -ForegroundColor Red; Write-Host ("        " + (@($Details) -join "`n        ")) }
}
function Invoke-In([string]$Command, [string]$User = 'deploy') {
    $out = docker exec -u $User -w /home/deploy/wtctrl-demo $C bash -c $Command
    if ($LASTEXITCODE -ne 0) { throw "в контейнере: $Command" }
    return $out
}
function Get-SshArgs { @('-F', 'none', '-i', (Join-Path $Kit 'demo-reset.key'), '-o', 'IdentitiesOnly=yes', '-o', 'BatchMode=yes',
    '-o', "UserKnownHostsFile=`"$(Join-Path $Kit 'known_hosts')`"", '-o', 'StrictHostKeyChecking=yes', '-o', 'ConnectTimeout=10') }
function Invoke-Key([string[]]$Extra, [string[]]$Command) {
    $out = @(& $Ssh @(Get-SshArgs) -n -p $Port @Extra 'deploy@127.0.0.1' @Command 2>&1 | ForEach-Object { "$_" })
    return [pscustomobject]@{ Code = $LASTEXITCODE; Text = $out -join "`n" }
}
function Set-Now([string]$Msk) { Invoke-In "date -d '2027-01-15T$Msk+03:00' +%s > /tmp/now" | Out-Null }
function Clear-State { Invoke-In "rm -f reset-db.log runs /tmp/mode /tmp/no-image /tmp/site-down" | Out-Null; Set-Now '12:00:00' }
function Get-Runs { [int](Invoke-In 'cat runs 2>/dev/null | wc -l') }
function Wait-Idle {
    for ($i = 0; $i -lt 100; $i++) {
        if ((Invoke-In "pgrep -f '[r]eset-db.sh' >/dev/null && echo busy || echo idle") -eq 'idle') { return }
        Start-Sleep -Milliseconds 200
    }
    throw 'сброс-заглушка не закончился'
}
function Start-Client {
    $psi = [Diagnostics.ProcessStartInfo]::new('powershell.exe')
    foreach ($a in '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $Kit 'reset-demo.ps1'), '-Yes',
        '-PollSeconds', '1', '-RetrySeconds', '1', '-SiteTimeoutSeconds', '5') { $psi.ArgumentList.Add($a) }
    $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $psi.Environment.Remove('PSModulePath') | Out-Null     # иначе 5.1 подхватит модули pwsh 7
    $p = [Diagnostics.Process]::Start($psi)
    return [pscustomobject]@{ P = $p; Out = $p.StandardOutput.ReadToEndAsync(); Err = $p.StandardError.ReadToEndAsync() }
}
function Wait-Client($Client) {
    if (-not $Client.P.WaitForExit(60000)) { $Client.P.Kill($true); throw 'клиент завис' }
    return [pscustomobject]@{ Code = $Client.P.ExitCode; Text = $Client.Out.Result + $Client.Err.Result }
}
function Invoke-Client { Wait-Client (Start-Client) }

$dockerfile = @'
FROM alpine:latest
ARG APK_MIRROR
RUN v=$(cut -d. -f1,2 /etc/alpine-release) && printf "%s\n" "$APK_MIRROR/v$v/main" "$APK_MIRROR/v$v/community" > /etc/apk/repositories
# Код выхода apk — число нескачанных пакетов; кеш сохраняет уже скачанные между попытками
RUN --mount=type=cache,target=/etc/apk/cache for i in 1 2 3 4 5 6; do apk add --update-cache bash openssh-server procps-ng coreutils flock && exit 0; sleep 1; done; exit 1
'@
# Заглушка сброса: тот же flock и те же строки лога, что у настоящего reset-db.sh
$fakeReset = @'
#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
exec 9>reset-db.lock
flock -n 9 || { echo "Сброс БД уже идёт" >&2; exit 3; }
echo run >> runs
mode=$(cat /tmp/mode 2>/dev/null || echo ok)
for i in 1 2 3 4 5 6 7; do
  echo "==> $i/7 шаг..."
  if [ "$mode" = fail ] && [ $i = 5 ]; then echo "ERROR: сид упал" >&2; exit 1; fi
  if [ "$mode" = slow ]; then sleep 1.5; else sleep 0.4; fi
done
echo "Сброс БД завершён."
'@
$fakeDocker = @'
#!/bin/bash
case "$*" in
  *"config --images"*) printf 'img/api:1\nimg/migrations:1\nimg/demo-tools:1\n' ;;
  "image inspect img/demo-tools:1") [ ! -f /tmp/no-image ] ;;
  "image inspect "*) ;;
  *) echo "$*" >> /tmp/docker-calls ;;
esac
'@
# Настоящий date с подменённым «сейчас»: перевод в МСК проверяется честно
$fakeDate = @'
#!/bin/bash
if [ -f /tmp/now ] && [[ "$1" == +* ]]; then exec /bin/date -d "@$(cat /tmp/now)" "$@"; fi
exec /bin/date "$@"
'@
$fakeSite = @'
#!/bin/sh
while true; do
  if [ -f /tmp/site-down ]; then sleep 0.2; continue; fi
  printf 'HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok' | nc -l -p 8080 >/dev/null
done
'@
function Copy-Text([string]$Text, [string]$Path) {
    $f = Join-Path $Tmp 'copy.tmp'
    [IO.File]::WriteAllText($f, $Text.Replace("`r`n", "`n"))
    docker cp -q $f "${C}:$Path"; if ($LASTEXITCODE) { throw "docker cp $Path" }
}

New-Item -ItemType Directory -Force $Tmp | Out-Null
try {
    Write-Host '==> Контейнер вместо VPS...'
    $dockerfile | docker build -q --build-arg "APK_MIRROR=$ApkMirror" -t $C - | Out-Null
    if ($LASTEXITCODE) { throw 'образ не собрался (см. -ApkMirror)' }
    docker rm -f $C 2>$null | Out-Null
    docker run -d --init --name $C -p 127.0.0.1::22 -p 127.0.0.1::8080 $C sleep 1800 | Out-Null
    $Port = [int]((docker port $C 22) -split ':')[-1]
    $SitePort = [int]((docker port $C 8080) -split ':')[-1]
    docker exec $C bash -c "adduser -D -s /bin/bash deploy && passwd -u deploy 2>/dev/null; mkdir -p /home/deploy/.ssh /home/deploy/wtctrl-demo && ssh-keygen -A >/dev/null" | Out-Null
    Copy-Text ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'package\reset-gate.sh'))) '/home/deploy/wtctrl-demo/reset-gate.sh'
    Copy-Text $fakeReset  '/home/deploy/wtctrl-demo/reset-db.sh'
    Copy-Text $fakeDocker '/usr/local/bin/docker'
    Copy-Text $fakeDate   '/usr/local/bin/date'
    Copy-Text $fakeSite   '/usr/local/bin/fake-site'

    # Комплект — настоящим new-kit.ps1; отпечаток сервера берём прямо из контейнера
    $hostKey = docker exec $C cat /etc/ssh/ssh_host_ed25519_key.pub
    [IO.File]::WriteAllText((Join-Path $Tmp 'known'), "[127.0.0.1]:$Port $hostKey`n")
    [IO.File]::WriteAllText((Join-Path $Tmp 'cfg.psd1'), "@{ Host='127.0.0.1'; Port=$Port; User='deploy'; RemoteDir='wtctrl-demo'; Domain='demo.invalid' }")
    & (Join-Path $PSScriptRoot 'sales-reset\new-kit.ps1') -Contact "Иван О'Тест" -ConfigPath (Join-Path $Tmp 'cfg.psd1') `
        -KnownHostsFile (Join-Path $Tmp 'known') -OutDir (Join-Path $Tmp 'dist') | Out-Null
    $kitCfg = Join-Path $Kit 'reset-demo.config.psd1'
    [IO.File]::WriteAllText($kitCfg, [IO.File]::ReadAllText($kitCfg).Replace('https://demo.invalid', "http://127.0.0.1:$SitePort"), [Text.UTF8Encoding]::new($true))
    Copy-Text ([IO.File]::ReadAllText((Join-Path $Tmp 'dist\authorized_keys.line'))) '/home/deploy/.ssh/authorized_keys'
    # AllowTcpForwarding yes: запрет проброса должен обеспечивать restrict в ключе, а не умолчания образа
    docker exec $C bash -c "cd /home/deploy && echo APP_VERSION=1 > wtctrl-demo/.env && touch wtctrl-demo/seed_demo.sql && chmod +x /usr/local/bin/* && chown -R deploy:deploy . && chmod 700 .ssh && chmod 600 .ssh/authorized_keys && printf 'AllowTcpForwarding yes\nPermitTTY yes\nSubsystem sftp internal-sftp\nSetEnv PATH=/usr/local/bin:/usr/bin:/bin:/usr/sbin\n' > /etc/ssh/sshd_config && /usr/sbin/sshd"
    docker exec -d $C /usr/local/bin/fake-site
    Clear-State

    Write-Host '==> Что ключу запрещено...'
    foreach ($cmd in 'id', 'docker ps', 'cat .env', 'start; id', 'status && id', '$(id)', 'bash -i') {
        $r = Invoke-Key @() @($cmd)
        Assert "команда отклонена: $cmd" ($r.Code -eq 126 -and $r.Text -notmatch 'uid=') "$($r.Code) $($r.Text)"
    }
    $r = Invoke-Key @() @()
    Assert 'вход без команды отклонён' ($r.Code -eq 126) "$($r.Code) $($r.Text)"
    $r = Invoke-Key @('-tt') @()
    Assert 'терминал не выдаётся' ($r.Code -ne 0 -and $r.Text -match 'PTY allocation request failed') "$($r.Code) $($r.Text)"
    $r = Invoke-Key @('-W', '127.0.0.1:8080') @()
    Assert 'проброс портов запрещён' ($r.Code -ne 0 -and $r.Text -match 'prohibited') "$($r.Code) $($r.Text)"
    $sftpOut = @('ls' | & $Sftp @(Get-SshArgs) -P $Port -b - 'deploy@127.0.0.1' 2>&1 | ForEach-Object { "$_" })
    Assert 'sftp/scp запрещён' ($LASTEXITCODE -ne 0 -and "$sftpOut" -notmatch 'wtctrl-demo') $sftpOut
    Assert 'ни одна попытка не запустила сброс' ((Get-Runs) -eq 0)

    Write-Host '==> Время по МСК...'
    foreach ($t in '07:30:00', '07:59:59', '19:30:00', '19:59:59') {
        Set-Now $t
        $r = Invoke-Key @() @('start')
        Assert "$t — отказ" ($r.Text -match '^RESULT=too-late') $r.Text
    }
    Assert 'в запретное время сброс не запускался' ((Get-Runs) -eq 0)
    foreach ($t in '07:29:59', '08:00:00', '19:29:59', '20:00:00') {
        Clear-State; Set-Now $t
        $r = Invoke-Key @() @('start')
        Assert "$t — разрешено" ($r.Text -match '^RESULT=started') $r.Text
        Wait-Idle
    }

    Write-Host '==> Проверки до удаления базы...'
    Clear-State; Invoke-In 'touch /tmp/no-image' | Out-Null
    $r = Invoke-Key @() @('start')
    Assert 'нет образа — отказ, сброс не начат' ($r.Text -match '^RESULT=error' -and $r.Text -match 'demo-tools' -and (Get-Runs) -eq 0) $r.Text

    Write-Host '==> Скрипт продажника (Windows PowerShell 5.1)...'
    Clear-State
    $r = Invoke-Client
    Assert 'успех: код 0, шаг 7, ГОТОВО' ($r.Code -eq 0 -and $r.Text -match 'Шаг 7 из 7: запускаю демо' -and $r.Text -match 'ГОТОВО') $r.Text
    Assert 'каждый шаг показан один раз' ([regex]::Matches($r.Text, 'Шаг \d из 7').Count -eq 7) $r.Text

    Clear-State; Set-Now '07:45:00'
    $r = Invoke-Client
    Assert 'запретное время: понятный отказ' ($r.Code -eq 1 -and $r.Text -match 'СБРОС НЕ ЗАПУЩЕН' -and $r.Text -match '07:45 МСК') $r.Text

    Clear-State; Invoke-In 'echo fail > /tmp/mode' | Out-Null
    $r = Invoke-Client
    $logs = @(Get-ChildItem $Kit -Filter 'reset-demo-error-*.log')
    Assert 'сбой сброса: код 1, причина, контакт' ($r.Code -eq 1 -and $r.Text -match 'сид упал' -and $r.Text -match "Иван О'Тест") $r.Text
    Assert 'сбой сброса: лог сохранён в файл' ($logs.Count -eq 1 -and (Get-Content $logs[0] -Raw) -match 'сид упал')

    Clear-State; Invoke-In 'touch /tmp/site-down' | Out-Null
    docker exec $C pkill nc | Out-Null
    $r = Invoke-Client
    Assert 'сайт не ответил: код 2' ($r.Code -eq 2 -and $r.Text -match 'База сброшена, но') $r.Text

    Write-Host '==> Два запуска и обрыв связи...'
    Clear-State; Invoke-In 'echo slow > /tmp/mode' | Out-Null
    $a = Start-Client; $b = Start-Client
    for ($i = 0; $i -lt 50 -and (Get-Runs) -eq 0; $i++) { Start-Sleep -Milliseconds 200 }
    docker exec $C pkill sshd | Out-Null      # рвёт и слушающий процесс, и открытые сессии
    Start-Sleep -Seconds 4
    $alive = Invoke-In "pgrep -f '[r]eset-db.sh' >/dev/null && echo yes || echo no"
    docker exec $C /usr/sbin/sshd
    $ra = Wait-Client $a; $rb = Wait-Client $b
    Assert 'обрыв связи не остановил сброс' ($alive -eq 'yes')
    Assert 'первый клиент дождался конца' ($ra.Code -eq 0 -and $ra.Text -match 'ГОТОВО') $ra.Text
    Assert 'второй клиент дождался конца' ($rb.Code -eq 0 -and $rb.Text -match 'ГОТОВО') $rb.Text
    Assert 'обрыв замечен клиентом' (($ra.Text + $rb.Text) -match 'связь пропала|нет связи с сервером') ($ra.Text + $rb.Text)
    Assert 'сброс выполнен ровно один раз' ((Get-Runs) -eq 1)

    Write-Host '==> Отказ в доступе...'
    Invoke-In "sed -i '/demo-sales-reset/d' ~/.ssh/authorized_keys" | Out-Null
    $r = Invoke-Client
    Assert 'ключ отозван: сразу понятная ошибка' ($r.Code -eq 1 -and $r.Text -match 'не принял ключ') $r.Text
    $otherKey = Join-Path $Tmp 'other'
    ssh-keygen -q -t ed25519 -N '' -f $otherKey
    $otherPub = ((Get-Content "$otherKey.pub" -Raw) -split ' ')[0..1] -join ' '
    [IO.File]::WriteAllText((Join-Path $Kit 'known_hosts'), "[127.0.0.1]:$Port $otherPub`n")
    $r = Invoke-Client
    Assert 'чужой отпечаток сервера: отказ' ($r.Code -eq 1 -and $r.Text -match 'Сервер не узнан') $r.Text
} finally {
    docker rm -f $C 2>$null | Out-Null
    Remove-Item -LiteralPath $Tmp -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host ''
Write-Host "Пройдено: $Passed, ошибок: $Failed"
exit ([int]($Failed -gt 0))
