# CONN-04: сквозная проверка лицензирования USR-Modbus (`Source=control`)

Ручной сценарий для локального стенда: PostgreSQL + Mosquitto (`docker-compose.dev.yml`), Control
(API + migrations), коннектор USR-Modbus с `Connector__Source=control` и (для пунктов с опросом)
эмулятор USR-Modbus. Спека: `docs/superpowers/specs/2026-12-01-conn-04-usr-modbus-licensing-design.md`,
решение — ADR-0037.

Пункты, которым нужна **боевая лицензия** (подпись production-ключом поставщика), помечены
`требует ключа поставщика`: исполнитель без ключа их пропускает, их проходит поставщик/интегратор.

> Тестовый `INSTALLATION_ID=11111111-1111-1111-1111-111111111111` из `docker-compose.dev.yml`
> допустим только на локальном стенде; на реальной установке используется свой GUID.

---

## 0. Подготовка стенда

```powershell
# из корня репозитория Control
docker compose -f docker-compose.dev.yml up -d postgres mosquitto
dotnet run --project Control.Migrations      # применяет схему и сохраняет InstallationId (Installation:Id)
$env:ASPNETCORE_ENVIRONMENT = "Development"          # DemoMode: admin / Admin123!
dotnet run --project Control.API --no-launch-profile --urls http://localhost:5050
```

Завести в Control ТПА с коннектором `usr-modbus` (через UI или API; GUID — как в `machines.json`
интегратора): шаблон с `ConnectorType = usr-modbus`, ТПА с `ConnectorAlias = machine-01`.
На стенде допустимо `INSERT` в `Templates`/`Imms` напрямую.

Коннектор (из каталога репозитория коннектора):

```powershell
$env:Connector__Source = "control"
$env:Connector__InstallationId = "11111111-1111-1111-1111-111111111111"
$env:Connector__ConfigDir = "..\Control.Connector.UsrModbus.Emulator\config"   # alias machine-01
$env:Connector__BootstrapCachePath = "<каталог>\cache.json"                    # вне репозитория
$env:Mqtt__BrokerHost = "localhost"
dotnet run --project Control.Connector.UsrModbus --no-launch-profile
```

Эмулятор (отдельное окно, интерактивный TUI):
`dotnet run --project Control.Connector.UsrModbus.Emulator -- --config-dir Control.Connector.UsrModbus.Emulator\config`.

Наблюдение за служебным обменом:
`docker exec wtctrl-dev-mosquitto mosquitto_sub -t "control/connectors/usr-modbus/bootstrap/#" -v`.

---

## 1. `InstallationId` совпадает в трёх местах (`требует ключа поставщика` для выпуска лицензии)

1. `.env`/runner: значение `Installation__Id` (в dev compose — как выше), сохранённое migrations-runner
   (лог `InstallationId сохранён: …`).
2. Control: `GET /api/settings/licensing` (Manager/Admin) — поле `installationId`; либо секция
   «Лицензии коннекторов» в настройках.
3. Коннектор: `Connector__InstallationId` — тот же GUID; в bootstrap-ответе поле `installationId`.

Ожидается: везде один GUID. Затем поставщик выпускает лицензию на этот GUID **production**-ключом с
`--imm-ids` = GUID ТПА стенда. Утилита лежит в репозитории общего пакета лицензирования (опции — в его
`docs/SUPPLIER.md`), команда запускается из его корня:

```powershell
dotnet run --project Control.Connector.Licensing.Cli -- issue `
  --private-key <хранилище>\control-usr-modbus-2026-1.pem --kid control-usr-modbus-2026-1 `
  --connector-type usr-modbus `
  --installation-id <INSTALLATION_ID стенда> --imm-ids <GUID ТПА стенда> `
  --expires-on <ГГГГ-ММ-ДД> --time-zone Europe/Moscow `
  --out <каталог вне репозитория>\stand-usr-modbus.jwt
```

## 2. Без лицензии

- Лицензию не загружать. В bootstrap-ответе `token: null`, `machines` содержит ТПА стенда.
- Ожидается: в логе коннектора первое согласование пишет `Лицензия: Blocked/Missing, …`; коннектор не опрашивает ТПА, телеметрии в
  `control/imm/+/telemetry` нет (`mosquitto_sub -t "control/imm/+/telemetry"` пусто); файл кеша
  содержит `"token": null` и список ТПА.
- Вручную: ТПА в дашборде через таймаут уходит в «Нет связи» (автотест
  `BlockedConnector_EventuallyProducesOrdinaryOffline`); остальное приложение работает.

## 3. Загрузка лицензии без restart (`требует ключа поставщика`)

1. Настройки → «Лицензии коннекторов» → выбрать `.jwt` → предпросмотр (статус `Valid`) → подтвердить.
2. Не перезапуская коннектор, ждать ≤ 60 с до следующего согласования.
3. Ожидается: в логе коннектора `Лицензия: Valid/…, jti=…, exp=…, ТПА в списке: N`; запускается опрос
   (при работающем эмуляторе в `control/imm/<immId>/telemetry` идут сообщения).

## 4. Остановка Control и restart коннектора

1. Остановить Control (API). Коннектор через ≤ 60 с пишет
   `bootstrap не получен (таймаут) — используется последний авторитетный snapshot: True`; при
   действующей лицензии (пункт 3) опрос продолжается по кешу.
2. Перезапустить коннектор при остановленном Control: он читает `Connector__BootstrapCachePath` и
   продолжает по кешу (с лицензией — опрос; без — `Blocked`).
3. Запустить Control — следующий цикл получает авторитетный ответ.

## 5. Запрещающий snapshot не воскресает

1. С действующей лицензией (пункт 3) удалить строку `ConnectorLicenses`:
   `docker exec wtctrl-dev-postgres psql -U postgres -d ControlDb -c 'delete from "ConnectorLicenses"'`
   (эмуляция `token: null`).
2. Ожидается: на следующем цикле `Лицензия: Blocked/Missing`, опрос прекращается; кеш перезаписан
   со `"token": null`.
3. Перезапустить коннектор (Control остановить или нет): остаётся `Blocked`, прежний JWT не используется.

## 6. Поддельный ответ

Остановить Control (чтобы не было настоящего ответа) и отвечать на каждый request своим ответом с
`requestId` из запроса и фиктивным/чужим JWT (`mosquitto_pub -q 1 -t
control/connectors/usr-modbus/bootstrap/response -m '{"requestId":"<id>","installationId":"<id установки>","token":"<jwt>","machines":[…]}'`).

Ожидается: поддельный JWT без подписи ключа поставщика даёт `Blocked/Invalid` и прав не расширяет;
JWT другой установки/с чужим `kid` — то же. Права может сузить (заблокировать), но не расширить.

## 7. `machines.json` в `Source=control`

Положить в контейнер/каталог коннектора `machines.json` с другим ТПА (и/или с битым JSON). Ожидается:
файл не читается и не валидируется; состав ТПА определяется только bootstrap (и его кешем).

## 8. Перезапуск брокера

`docker restart wtctrl-dev-mosquitto`. Ожидается в логе коннектора: `MQTT disconnected … — reconnecting`,
затем `MQTT reconnected to localhost:1883`; во время обрыва цикл согласования пишет
`bootstrap не получен (публикация: MQTT не подключён) — используется последний авторитетный snapshot`;
после реконнекта коннектор заново подписан на `…/bootstrap/response` и новые циклы не заканчиваются
таймаутом (в `mosquitto_sub` видна пара request/response).

---

## 9. Баннер предупреждений (критерии приёмки 9, 17, 20)

Нужны пользователи по ролям: Admin, Manager, Observer, Operator, Adjuster, ShiftLead. Баннер опрашивает
`GET /api/dashboard/license-warning` раз в 60 с; после изменения данных ждать до 60 с или обновить страницу.

### 9.1. Роли и раскладки (критерий 9)

1. При активном ТПА `usr-modbus` и без лицензии (пункт 2) войти по очереди под Admin, Manager,
   Observer, Operator на десктопной раскладке.
2. Ожидается: у всех четырёх ролей вверху рабочей области жёлтый баннер со строкой
   «USR-Modbus: не обнаружена действующая лицензия».
3. `/mobile` (мобильная раскладка, единственный интерфейс Adjuster) и `/shift-lead` (контур старшего смены): баннера нет, запросов
   `license-warning` в Network нет.
4. ShiftLead: баннера нет; прямой `GET /api/dashboard/license-warning` возвращает 403.
5. Ссылка «Открыть настройки лицензий» есть только у Manager и Admin; у Observer и Operator вместо неё
   «Сообщите администратору».
6. Остановить API: баннер не исчезает и не заменяется ложным сообщением, layout работает (ошибка API
   не создаёт сообщения).

### 9.2. Создание и архивирование ТПА (критерий 17)

1. Архивировать (`IsActive = false`) все активные ТПА `usr-modbus` -> через <= 60 с баннер исчезает
   (`configuredImmCount = 0` -> в ответе `[]`, даже при отсутствии лицензии).
2. Создать или вернуть из архива ТПА `usr-modbus` -> через <= 60 с появляется `Missing`.
3. Заархивировать его снова -> баннер исчезает.
4. Баннер строится по сохранённой в Control лицензии и не подтверждает работу коннектора: при `Source=file` с локальным JWT
   и без загруженной копии в Control баннер `Missing` допустим при работающем коннекторе.

### 9.3. Окно ExpiringSoon и переход в Expired (критерий 20)

`требует ключа поставщика`; сроки и ожидание - `⚠️ требует пользователя`.

1. Лицензия со всеми активными ТПА и сроком действия > 14 дней: баннера нет.
2. Лицензия со сроком ровно 14 суток до `exp` и менее: баннер «USR-Modbus: лицензия действует по
   <дата>, осталось дней: N», N = 1...14.
3. Лицензия со сроком > 14 суток минус 1 тик до `exp`: баннера нет; на границе 14x24 ч - баннер есть.
4. `⚠️ требует пользователя`: лицензию с `exp` через 2-3 минуты выдаёт поставщик; наблюдать, как баннер
   `ExpiringSoon` через <= 60 с после `exp` меняется на «USR-Modbus: срок действия лицензии истёк (<дата>)» (в момент `now = exp` - уже `Expired`).
5. Лицензия, в которой не все активные ТПА: «USR-Modbus: без лицензии N из M ТПА»; если не лицензирован
   ни один - «USR-Modbus: лицензия не распространяется на подключённые ТПА». Если до окончания срока осталось
   <= 14 дней, в ту же строку через «;» добавляется «лицензия действует по <дата>, осталось дней: N».
6. Подлинная лицензия без единого активного ТПА USR-Modbus: баннера нет (нулевой набор подавляет баннер).

---

## Очистка

Остановить процессы коннектора, эмулятора и API; `docker compose -f docker-compose.dev.yml down`
(`-v`, если нужно удалить БД стенда). Кеш и логи в репозиторий не коммитить.
