# Коннектор OPC UA: сборка и установка (автор)

Коннектор ставится Docker-образом на Linux-контейнерах рядом с уже установленным Control
(пакет `deploy/pzp` или совместимый с ним: сервис `mosquitto`, сеть `wtctrl`, `INSTALLATION_ID` в `.env`).

## Сборка

1. `pwsh ./build-and-save.ps1` — образ в `dist/images/connector-opc-ua.tar`.
   Образ собирается из **коммита** репозитория `Control.Connector.OpcUa` (по умолчанию — `HEAD` текущей ветки;
   другой — `-ConnectorRef <ветка|тег|коммит>`, другой каталог — `-ConnectorRepo <путь>`). Незакоммиченные
   правки в образ не попадают. Общий пакет лицензирования — git submodule `external/licensing`: после
   клонирования, `git pull` или смены ветки выполните в репозитории коннектора `git submodule update --init`,
   иначе скрипт остановится с этой командой.
2. Какой коммит внутри образа:
   `docker image inspect control/connector-opc-ua:pilot --format '{{ index .Config.Labels "org.opencontainers.image.revision" }}'`.

## Перенос на ПК заказчика

Скопировать в папку установки Control:

- `package/docker-compose.opc-ua.yml` — рядом с `docker-compose.prod.yml`;
- `dist/images/connector-opc-ua.tar` — в `images\`.

Затем в папке установки: `docker load -i images\connector-opc-ua.tar`
(`1-load-images.bat` тоже загрузит его вместе с остальными).

## Порядок установки

1. **Control** — обновлён до версии с лицензиями коннекторов и запущен.
2. **Лицензия** — в Control создать шаблон (тип коннектора `opc-ua`) и ТПА с псевдонимом коннектора
   (адрес станка: `192.168.1.101`, `host:4841` или `opc.tcp://…`). Получить лицензию типа `opc-ua`
   на `INSTALLATION_ID` из `.env` и `Imm.Id` этих ТПА, загрузить в Настройки → «Лицензии коннекторов».
3. **Коннектор**:

   ```powershell
   docker compose -f docker-compose.prod.yml -f docker-compose.opc-ua.yml up -d connector-opc-ua
   ```

Лицензию и список ТПА коннектор получает из Control сам и перечитывает раз в 60 секунд. Станки должны быть
доступны из контейнера по сети (порт OPC UA, обычно 4840).

## Обновление

Собрать новый `.tar`, перенести, выполнить `docker load -i images\connector-opc-ua.tar` и повторить команду
запуска из шага 3 — контейнер пересоздастся на новом образе.

`2-start.bat` коннектор OPC UA не трогает: он работает с одним `docker-compose.prod.yml`, поэтому может
предупредить о лишнем (orphan) контейнере. Это нормально; не добавляйте `--remove-orphans`.

## Журнал

```powershell
docker compose -f docker-compose.prod.yml -f docker-compose.opc-ua.yml logs -f -t --tail 200 connector-opc-ua
```

## Том с копией настроек не удалять

Том `connector_opcua_cache` хранит последний ответ Control (лицензия и список ТПА): без него после перезапуска
при недоступном Control опрашивать нечего. Не выполняйте `docker compose down -v` — он стирает и эту копию,
и **базу данных** Control.
