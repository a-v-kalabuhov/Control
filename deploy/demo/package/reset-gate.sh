#!/usr/bin/env bash
# Единственное, что разрешено SSH-ключу ноутбука продажника: запустить сброс БД демо и смотреть его ход.
# Подключается в ~/.ssh/authorized_keys (ASSEMBLE.md, «Сброс с ноутбука продажника»):
#   restrict,command="bash ~/wtctrl-demo/reset-gate.sh" ssh-ed25519 AAAA… demo-sales-reset
# Команды клиента: start, status. Первая строка ответа — для скрипта reset-demo.ps1:
#   start  -> RESULT=started|running|too-late|error, дальше пояснение
#   status -> STATE=running|done|failed|none, FINISHED=<время МСК или пусто>, дальше лог сброса
set -uo pipefail
cd "$(dirname "$0")" || exit 1
LOG=reset-db.log
DONE_LINE="Сброс БД завершён."

# Скобки — чтобы pgrep не нашёл сам себя (как в deploy.ps1)
is_running() { pgrep -f '[r]eset-db.sh' >/dev/null; }

fail() { echo "RESULT=error"; echo "$1"; exit 0; }

# Пояс задан смещением: имя Europe/Moscow без tzdata молча превратилось бы в UTC
too_late() {
  local hm=$((10#$(TZ=MSK-3 date +%H%M)))
  (( (hm >= 730 && hm < 800) || (hm >= 1930 && hm < 2000) ))
}

# reset-db.sh первым делом удаляет БД, поэтому всё нужное проверяем до него
check_package() {
  [ -f reset-db.sh ] && [ -f seed_demo.sql ] || fail "На сервере нет reset-db.sh или seed_demo.sql. База не тронута."
  grep -q '^APP_VERSION=.' .env 2>/dev/null || fail "На сервере не задана APP_VERSION. База не тронута."
  local images img
  images=$(docker compose --profile tools config --images 2>/dev/null) && [ -n "$images" ] \
    || fail "Docker на сервере не отвечает или повреждён docker-compose.yml. База не тронута."
  for img in $images; do
    docker image inspect "$img" >/dev/null 2>&1 || fail "На сервере нет образа $img. База не тронута."
  done
}

do_start() {
  # Два одновременных start не должны дважды перезаписать лог
  exec 8>reset-gate.lock
  flock -w 20 8 || fail "Сервер занят другим запуском. Повторите через минуту."
  if is_running; then echo "RESULT=running"; exit 0; fi
  if too_late; then
    echo "RESULT=too-late"
    echo "Сейчас $(TZ=MSK-3 date +%H:%M) МСК. С 07:30 до 08:00 и с 19:30 до 20:00 сброс запускать нельзя: скоро смена."
    exit 0
  fi
  check_package
  # setsid + nohup: обрыв связи и закрытый ноутбук сброс не останавливают
  setsid nohup bash reset-db.sh > "$LOG" 2>&1 < /dev/null 8>&- &
  for _ in $(seq 1 50); do
    if is_running || [ -s "$LOG" ]; then echo "RESULT=started"; exit 0; fi
    sleep 0.1
  done
  fail "Сброс не запустился."
}

do_status() {
  # Сначала процесс, потом лог: если процесса уже нет, лог точно дописан
  local state=none finished=""
  if is_running; then
    state=running
  elif [ -f "$LOG" ]; then
    if grep -qxF "$DONE_LINE" "$LOG"; then state=done; else state=failed; fi
    finished=$(TZ=MSK-3 date -r "$LOG" '+%d.%m.%Y %H:%M')
  fi
  echo "STATE=$state"
  echo "FINISHED=$finished"
  [ ! -f "$LOG" ] || cat "$LOG"
}

case "${SSH_ORIGINAL_COMMAND:-}" in
  start)  do_start ;;
  status) do_status ;;
  *)      echo "Этому ключу разрешены только команды start и status." >&2; exit 126 ;;
esac
