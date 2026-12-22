#!/usr/bin/env bash
# Сброс БД демо: удаляет volume postgres, грузит свежий seed_demo.sql (даты — от момента запуска) и
# запускает утилиту demo-tools (план смен, литейщики, сменные рапорты через сервисы сервера).
# Запуск из папки пакета на VPS: bash reset-db.sh   (deploy.ps1 -ResetDb / -ResetDbOnly вызывает его сам)
# На 1 ядре сид грузится 45–60 мин, затем утилита; всё это время демо недоступно.
set -euo pipefail
cd "$(dirname "$0")"
exec 9>reset-db.lock
flock -n 9 || { echo "Сброс БД уже идёт" >&2; exit 3; }

NEED_GB=7
DB=WintimeControlDb
PG=wtctrl-demo-postgres

[ -f seed_demo.sql ] || { echo "Нет seed_demo.sql рядом со скриптом" >&2; exit 1; }

start_api() {
  if ! docker compose up -d --force-recreate migrations api; then
    echo "Запуск migrations/api завершился ошибкой:" >&2
    docker compose logs --tail 100 migrations api >&2
    return 1
  fi
}

echo "==> 1/7 Останавливаю API и удаляю БД..."
docker compose stop api
docker compose rm -f -s postgres
docker volume rm -f wtctrl-demo_postgres_data >/dev/null

# Место считаем там, где Docker хранит данные (на демо — отдельный сетевой диск, см. ASSEMBLE.md)
avail=$(df -BG --output=avail "$(docker info -f '{{.DockerRootDir}}')" | tail -1 | tr -dc '0-9')
if [ "$avail" -lt "$NEED_GB" ]; then
  echo "Свободно ${avail} ГБ, нужно не меньше ${NEED_GB} ГБ. API остановлен." >&2
  echo "Освободите диск или уменьшите ppc/days в начале seed_demo.sql и запустите снова." >&2
  exit 1
fi

echo "==> 2/7 Поднимаю postgres..."
docker compose up -d postgres
for i in $(seq 1 90); do
  [ "$(docker inspect -f '{{.State.Health.Status}}' "$PG" 2>/dev/null)" = "healthy" ] && break
  if [ "$i" -eq 90 ]; then
    echo "postgres не стал healthy за 3 мин:" >&2
    docker compose logs --tail 50 postgres >&2
    exit 1
  fi
  sleep 2
done

echo "==> 3/7 Применяю миграции и запускаю API для демо-аккаунтов..."
start_api
# Сиду нужны все три аккаунта; shiftlead API создаёт последним
for i in $(seq 1 90); do
  n=$(docker exec "$PG" psql -U postgres -d "$DB" -Atc \
      "SELECT count(*) FROM \"Users\" WHERE \"UserName\" IN ('manager', 'adjuster', 'shiftlead')" 2>/dev/null || true)
  [ "$n" = "3" ] && break
  if [ "$i" -eq 90 ]; then
    echo "API не создал демо-аккаунты manager/adjuster/shiftlead за 3 мин:" >&2
    docker compose logs --tail 50 api >&2
    exit 1
  fi
  sleep 2
done

echo "==> 4/7 Останавливаю API на время загрузки (фоновые воркеры не должны видеть полусид)..."
docker compose stop api

echo "==> 5/7 Загружаю сид (на 1 ядре — 45–60 мин)..."
start=$(date +%s)
docker exec -i "$PG" psql -U postgres -d "$DB" -v ON_ERROR_STOP=1 -q < seed_demo.sql
size=$(docker exec "$PG" psql -U postgres -d "$DB" -Atc "SELECT pg_size_pretty(pg_database_size(current_database()))")
echo "    готово за $(( ($(date +%s) - start) / 60 )) мин, размер БД ${size}"

echo "==> 6/7 Утилита demo-tools: план смен, литейщики, рапорты (API остановлен)..."
start=$(date +%s)
if ! docker compose run -T --rm --no-deps demo-tools > demo-tools.log 2>&1; then
  echo "Утилита demo-tools завершилась ошибкой — API не запущен. Последние строки (полный лог — demo-tools.log):" >&2
  tail -n 100 demo-tools.log >&2
  exit 1
fi
tail -n 3 demo-tools.log
echo "    готово за $(( ($(date +%s) - start) / 60 )) мин"

echo "==> 7/7 Повторно проверяю миграции и запускаю API..."
start_api
echo "Сброс БД завершён."
