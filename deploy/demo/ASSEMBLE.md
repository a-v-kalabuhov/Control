# Демо-VPS: деплой (автор)

Публичное демо Control — `https://controldemo.ru`, VPS `deploy@195.208.2.44` (1 ГБ ОЗУ, 1 ядро, 8,6 ГБ).
`DemoMode=true` намеренно: открытые демо-аккаунты всех ролей — `admin`, `manager`, `adjuster`,
`shiftlead` (старший смены, `Shiftlead123!`), `emulator`. Телеметрию всех активных ТПА генерирует сам API
(`DemoTelemetry`, ADR-0038), история — из `seed/seed_demo.sql`, план смен, литейщики и сменные рапорты — от
утилиты `Control.DemoTools` (ADR-0036); история сида и утилиты заканчивается моментом последнего сброса БД.

Всё запускается с вашей машины: `.\deploy\demo\deploy.ps1` (PowerShell 7, Docker, OpenSSH, Node, .NET SDK).

## Первичная настройка (один раз)

1. **Вход по ключу для `deploy`** (под root на VPS):
   ```bash
   mkdir -p /home/deploy/.ssh
   # ключ — одной строкой, без комментария: вставка через `cat >>` легко рвёт его на части
   echo 'ssh-rsa AAAA…ваш ключ из ~/.ssh/id_rsa.pub…' > /home/deploy/.ssh/authorized_keys
   chown -R deploy:deploy /home/deploy/.ssh
   chmod go-w /home/deploy && chmod 700 /home/deploy/.ssh && chmod 600 /home/deploy/.ssh/authorized_keys
   usermod -aG docker deploy                      # docker без sudo
   ```
   Проверка с вашей машины — из **PowerShell**: `ssh deploy@195.208.2.44 docker ps`. Ssh из Git Bash не
   читает ключ, если в пути профиля есть кириллица, и просит пароль; `deploy.ps1` тоже запускать из PowerShell.
2. **Снести старое демо** (под root). Старый стек с эмулятором забил диск телеметрией:
   ```bash
   docker inspect wtctrl-prod-api --format '{{ index .Config.Labels "com.docker.compose.project.working_dir" }}'
   cd <папка из вывода> && docker compose -f docker-compose.prod.yml down -v
   docker image prune -a -f
   ```
   **Тома Docker — на отдельном диске.** На системном разделе (8,6 ГБ, из них ~3,8 ГБ — Ubuntu) не хватает места
   для БД (~1,25 ГБ, замер BL-51) и запаса ≥ 7 ГБ, который `reset-db.sh` требует перед сидом,
   поэтому к VPS подключён сетевой диск 10 ГБ (`/dev/sdb`), и `data-root` Docker перенесён на него (под root, один раз):
   ```bash
   mkfs.ext4 -L dockerdata /dev/sdb        # только новый пустой диск
   mkdir -p /mnt/docker
   echo 'LABEL=dockerdata /mnt/docker ext4 defaults,nofail,_netdev 0 2' >> /etc/fstab
   mount /mnt/docker
   systemctl stop docker docker.socket
   rsync -a /var/lib/docker/ /mnt/docker/
   echo '{ "data-root": "/mnt/docker" }' > /etc/docker/daemon.json
   mkdir -p /etc/systemd/system/docker.service.d
   printf '[Unit]\nRequiresMountsFor=/mnt/docker\n' > /etc/systemd/system/docker.service.d/mount.conf
   systemctl daemon-reload && systemctl start docker
   docker info -f '{{.DockerRootDir}}'     # /mnt/docker
   df -h /mnt/docker                       # нужно ≥ 7 ГБ свободно
   ```
   Образы при этом остаются на системном разделе: Docker хранит их в containerd (`docker info -f '{{.Driver}}'` →
   `overlayfs`), и `data-root` их не переносит. Место под образы на `/` проверяет тот, кто деплоит.
3. **Файрвол:** `ufw status`; если активен — `ufw allow 80/tcp && ufw allow 443/tcp`.
4. **GHCR:** проверить под `deploy`: `docker pull ghcr.io/a-v-kalabuhov/control/api:latest`. Если «denied» —
   `docker login ghcr.io -u a-v-kalabuhov` с PAT (`read:packages`). На своей машине — `docker login ghcr.io`
   с PAT (`write:packages`). Если push в GHCR с вашей машины
   падает по таймауту — используйте доставку `-Delivery Scp` (раздел «Обновление версии»), тогда GHCR не
   нужен ни здесь, ни на VPS.
5. **Локальный конфиг:** скопировать `deploy.local.example.psd1` → `deploy.local.psd1`, указать пути к
   `.crt` домена, `.crt` УЦ и `.key`. Затем `.\deploy\demo\deploy.ps1 -Certs`.
6. **Секреты на VPS:** `.env` нужно создать **до первого деплоя** — без него `deploy.ps1` откажется работать.
   С вашей машины: `ssh deploy@195.208.2.44 mkdir -p wtctrl-demo`, затем
   `scp deploy/demo/package/.env.example deploy@195.208.2.44:wtctrl-demo/.env` и на VPS отредактировать
   `~/wtctrl-demo/.env` (`DB_PASSWORD` — длинный случайный).
7. **Первый деплой:** `.\deploy\demo\deploy.ps1 -ResetDb`.

## Обновление версии

> **Разово при переходе на 1.45.0** (БД `WintimeControlDb` переименована в `ControlDb`): перед первым
> деплоем 1.45.0 на VPS выполнить
> `cd ~/wtctrl-demo && docker compose stop api && docker exec wtctrl-demo-postgres psql -U postgres -d postgres -c 'ALTER DATABASE "WintimeControlDb" RENAME TO "ControlDb"'`.
> Без этого `migrations` не найдёт БД. То же для любой установки, развёрнутой до 1.45.0 (пилот ПЗП,
> smoke-стенды), с её именем контейнера PostgreSQL.

1. Поднять `VERSION` (SemVer), закоммитить.
2. `.\deploy\demo\deploy.ps1` — очистка `publish\api`, `publish\migrations`, `publish\demo-tools`, сборка
   образов `api`, `migrations`, `demo-tools` версии `<VERSION>` и их доставка на VPS:
   - `-Delivery Registry` (по умолчанию) — push в GHCR (`<VERSION>` и `latest`), на VPS
     `docker compose pull api migrations demo-tools` (явным списком: без имён compose пропускает сервисы с
     `profiles`);
   - `-Delivery Scp` — `docker save` трёх образов в один архив, сжатие, `scp` с повтором и `docker load` на
     VPS; реестр не используется, теги те же, compose не меняется.
   Умолчание задаёт ключ `Delivery` в `deploy.local.psd1`. Дальше на VPS: `docker compose stop api`,
   `docker compose up -d --force-recreate migrations api`, ожидание `https://controldemo.ru/health`,
   сверка образов `api` и `migrations` с `<VERSION>` и удаление образов `control/*` других версий
   (`docker image prune -af` не используется: он удалил бы образ `demo-tools`, у которого нет постоянного
   контейнера).

## Сброс БД перед показом

`.\deploy\demo\deploy.ps1 -ResetDbOnly [-Delivery Scp]` — сид ~5 мин плюс утилита ~1,5 мин (замер 1.42.0 на VPS;
время каждого шага — в `reset-db.log`), всё это время демо недоступно. Перед сбросом скрипт проверяет на VPS сервисы
`migrations` и `demo-tools` и образы трёх сервисов версии из `.env`: в режиме `Registry` скачивает их,
в режиме `Scp` только проверяет `docker image inspect`.

`reset-db.sh` (в фоне на VPS, лог — `~/wtctrl-demo/reset-db.log`) выполняет 7 шагов: остановка API и
удаление БД → postgres → миграции и API, ожидание демо-аккаунтов `manager`, `adjuster`, `shiftlead` →
остановка API → сид → утилита `docker compose run -T --rm --no-deps demo-tools` (лог —
`~/wtctrl-demo/demo-tools.log`) → миграции и запуск API. Если утилита упала, API не запускается.
`deploy.ps1` только опрашивает лог раз в 30 с (таймаут 120 мин), поэтому обрыв SSH или закрытый ноутбук
сброс не останавливают. Второй сброс параллельно не запустится (`pgrep` в `deploy.ps1` и `flock` в
`reset-db.sh`): повторный `-ResetDbOnly`, пока сброс идёт, снова подключается к его логу, а обычный деплой
отказывается работать до окончания сброса. ssh/scp при сетевой ошибке повторяются до 4 раз. Если скрипт
прервали, посмотреть результат: `ssh deploy@195.208.2.44 tail -n 30 ~/wtctrl-demo/reset-db.log`.

После сброса: прошлые смены закрыты, у `shiftlead` ровно одна pending-смена (последняя завершённая, её
закрывают вживую), текущая смена второй бригады укомплектована, ближайшая смена `shiftlead` — без
литейщиков (их назначают вживую), у `adjuster` есть выданные задания в сменах его бригады. Пара литейщиков в
текущей и незакрытой сменах — всегда на ТПА-04.

Для показа в данных есть постоянные находки (их проверяет `check_seed.sql`): сквозной заказ **З-100**, заменённый
материал в текущем задании ТПА-03, вчерашний простой 100 мин «Ожидание сырья» на ТПА-04, слабая загрузка ТПА-06,
остаток ресурса около 8 % у ПФ-201 и близкое ТО-1 у ПФ-209.

### Сброс с ноутбука продажника

Продажник сбрасывает демо сам: двойной щелчок по `reset-demo.cmd`, без репозитория и без доступа к `deploy`. Нужны только
Windows 10/11 и встроенный «Клиент OpenSSH». Скрипт показывает шаги, после обрыва связи продолжает следить за ходом, в конце
проверяет `/health`. При ошибке он сохраняет лог сброса рядом с собой в `reset-demo-error-*.log`.

Отдельному SSH-ключу в `authorized_keys` через `restrict,command=` разрешён только `reset-gate.sh` с командами `start` и
`status`: ни терминала, ни других команд, ни scp/sftp, ни проброса портов. `reset-gate.sh`:

- по часам VPS отказывает с 07:30 до 08:00 и с 19:30 до 20:00 МСК (`deploy.ps1 -ResetDbOnly` этого не проверяет);
- до удаления БД проверяет `.env`, сид и образы;
- запускает `reset-db.sh` в фоне; если сброс уже идёт, второй не начинает, а показывает ход текущего.

Скрипт использует сид и образы, которые уже лежат на VPS: новый сид попадает туда только через `deploy.ps1`. Во время деплоя
сброс не запускать — предупредите продажника.

**Установка (один раз):**

1. Развернуть на VPS версию 1.52.0 или новее: `deploy.ps1` доставляет `reset-gate.sh` вместе с пакетом.
2. Собрать комплект: `.\deploy\demo\sales-reset\new-kit.ps1 -Contact "к кому обращаться при ошибке"`. Адрес берётся из
   `deploy.local.psd1`, отпечаток сервера — из вашего `known_hosts`. Результат — в `sales-reset\dist\` (в git не попадает).
3. Добавить ключ на VPS командой, которую напечатал `new-kit.ps1`, из PowerShell.
4. Проверить ограничение (из папки `sales-reset\dist\control-demo-reset`, сброс не запускается):
   ```powershell
   $o = '-F','none','-i','demo-reset.key','-o','IdentitiesOnly=yes','-o','UserKnownHostsFile=known_hosts'
   ssh @o deploy@195.208.2.44 status      # STATE=…
   ssh @o deploy@195.208.2.44 docker ps   # «разрешены только команды start и status»
   ```
5. Передать продажнику `control-demo-reset.zip` лично или на флешке: внутри закрытый ключ без пароля. Архив распаковать целиком в
   папку на диске ноутбука. Если Windows предупредит о файле из интернета — «Подробнее» → «Выполнить в любом случае».

**Отзыв** (ноутбук потерян, ключ утёк): `ssh deploy@195.208.2.44 "sed -i '/demo-sales-reset/d' ~/.ssh/authorized_keys"`, затем
удалить `sales-reset\dist\` и повторить шаги 2–5. С утёкшим ключом можно только сбросить демо и прочитать лог сброса.

**Проверка после правок:** `pwsh deploy\demo\test-reset-gate.ps1` — контейнер с настоящим sshd вместо VPS и заглушка вместо сброса.
Если `dl-cdn.alpinelinux.org` недоступен, добавить `-ApkMirror https://mirror.yandex.ru/mirrors/alpine`.

### Ограничения эксплуатации

Pending бывает только у материализованной смены, у которой прошёл конец. После загрузки материализованы:
прошлое (всё закрыто, кроме pending `shiftlead`), текущая смена второй бригады, иногда ближайшая смена
`shiftlead` (если она той же заводской даты) и дни будущих подмен старшего (не раньше `t0` + 3 суток).
Отсюда:

- `t0` — начало загрузки, а на VPS она вместе с утилитой идёт ~10 мин. Если за это время пройдёт граница
  смены (08:00 или 20:00), текущая смена второй бригады станет её pending. Для закрытия под `shiftlead`
  это не мешает: pending второй бригады видят только её старший и Manager/Admin. Чтобы демо открывалось
  в ожидаемом состоянии, сброс **не запускают в последние 30 мин перед 08:00 и 20:00**.
- Если ближайшая смена `shiftlead` материализована вместе с днём и закончилась до презентации, у
  `shiftlead` станет **два** pending, второй — пустой, без литейщиков. Поэтому демо сбрасывают **незадолго до
  презентации, в пределах текущей смены второй бригады**.
- На время загрузки API остановлен, поэтому в истории ТПА остаётся разрыв «Нет связи» (~7 мин).
- Станки в выпуске набирают план примерно через 43–48 ч после сброса, ТПА-05 — через 60 ч после завершения наладки. Дальше они стоят в «Простое», пока не увеличат план или не сбросят БД.

## Сертификат

Продление: заменить файлы по путям из `deploy.local.psd1` и выполнить `.\deploy\demo\deploy.ps1 -Certs`.
На VPS — `~/wtctrl-demo/certs/fullchain.pem` (домен + УЦ) и `privkey.pem` (права 644: API в контейнере
читает их не от `deploy`). Ключ с паролем не поддерживается — снять пароль: `openssl rsa -in key -out key.nopass`.

## Откат

### Выпуски 1.38+ (текущий процесс с API и migrations)

На VPS:

```bash
cd ~/wtctrl-demo
sed -i '/^API_TAG=/d;/^APP_VERSION=/d' .env
printf '\nAPP_VERSION=%s\n' '<старая версия>' >> .env
docker compose pull api migrations demo-tools
docker compose stop api
docker compose up -d --force-recreate migrations api
```

Если образы доставлялись через `-Delivery Scp`, старой версии в GHCR может не быть: переключите `VERSION` на
старый коммит и выполните обычный деплой с `-Delivery Scp -Force`.

Старые образы после деплоя удалены, поэтому `pull` обязателен — он заново скачает их из GHCR.
Схема БД при этом не откатывается: one-shot `migrations` старой версии только применяет недостающие ей миграции.
Если новая схема несовместима со старой версией, после восстановления работоспособного migrator нужен `-ResetDbOnly`
со старым сидом. После ненулевого завершения migrator не запускать старый API: часть миграций могла уже примениться.

### Выпуски до 1.38 (legacy, только API)

Сначала восстановите из резервной копии или исходников соответствующего выпуска его legacy-файлы
`docker-compose.yml`, `reset-db.sh` и сид: текущий Compose требует отдельный образ `migrations`, которого у старых
выпусков нет. Используйте переменную `API_TAG`, которую ожидает именно восстановленный legacy Compose:

```bash
cd ~/wtctrl-demo
sed -i '/^API_TAG=/d;/^APP_VERSION=/d' .env
printf '\nAPI_TAG=%s\n' '<старая версия>' >> .env
docker compose pull api
docker compose stop api
docker compose up -d --force-recreate api
```

Не запрашивайте `migrations:<старая версия>` и не используйте здесь команду для двух образов: такого образа выпуск
до 1.38 не публиковал. `API_TAG` допустим только для этой legacy-процедуры; текущий процесс использует `APP_VERSION`.
Схема БД не downgrade'ится, а поведение API и reset-активов остаётся поведением восстановленного старого выпуска.
Перед запуском убедитесь, что существующая схема совместима с ним. Если схема новее и несовместима (в том числе после
частично применённых миграций), старый API запускать нельзя: восстановите совместимую БД из резервной копии либо
вернитесь на выпуск 1.38+ по процедуре выше.

## Диск

Тома (БД) и логи контейнеров — на сетевом диске 10 ГБ `/mnt/docker` (`data-root`, см. «Первичная настройка»,
шаг 2). Образы — на системном разделе 8,6 ГБ (хранилище containerd, `data-root` его не переносит): после
деплоя 1.42.0 там свободно ~3,7 ГБ, а новая версия при загрузке временно лежит рядом со старой. Место на `/`
скрипты не проверяют — перед деплоем это делает тот, кто деплоит (`df -h /`). Обе проверки ниже смотрят на диск
`docker info -f '{{.DockerRootDir}}'`. БД после сида ~1,25 ГБ (замер BL-51, сид + утилита), дальше с демо-телеметрией растёт примерно на 82 МБ в сутки, из них ~73 МБ — телеметрия (замер на стенде BL-46). Старые образы `control/*` удаляются при
каждом деплое (все версии, кроме текущей, и висячие слои). `deploy.ps1` требует ≥ 1,5 ГБ свободно
перед `pull`, `reset-db.sh` — ≥ 7 ГБ перед сидом. Не хватает — уменьшить `ppc` (точек телеметрии на цикл)
или `days` в начале `seed/seed_demo.sql`.

## Неполадки

- `не отвечает 200`, но сайт открывается в браузере — сертификат УЦ не доверенный на вашей машине
  (`Invoke-WebRequest` проверяет цепочку); см. текст «Последняя ошибка» в выводе.
- `Нет входа по ключу` — шаг 1 первичной настройки.
- `docker compose ps -a` на VPS — состояние API и one-shot `migrations`, включая код завершения migrator.
- `docker compose logs --tail 100 migrations` на VPS — ошибка применения миграций. После ненулевого завершения
  migrator не запускать старый API: часть миграций могла уже примениться, отката транзакции между миграциями нет.
- `docker compose logs --tail 100 api` на VPS — ошибки старта API (сертификат, БД).
- `Cannot ... certificate` в логах API — проверить, что `fullchain.pem` начинается с сертификата домена и
  права 644.
- Сид упал — `reset-db.sh` печатает ошибку psql; API остаётся на пустой БД с демо-аккаунтами. Исправить сид,
  проверить локально `pwsh deploy\demo\test-seed.ps1`, повторить `-ResetDbOnly`.
- Утилита упала — `reset-db.sh` печатает последние 100 строк `~/wtctrl-demo/demo-tools.log`; сообщение
  называет смену, шаг и время действия. API не запущен. Проверить локально `pwsh deploy\demo\test-seed.ps1`
  (сид + утилита + проверки), исправить, повторить `-ResetDbOnly`.
