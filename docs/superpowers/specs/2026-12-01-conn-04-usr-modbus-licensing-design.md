# CONN-04 — лицензирование USR-Modbus

- **Дата:** 2026-12-01
- **Статус:** дизайн согласован; финальное ревью 2026-12-03 пройдено, правки внесены
- **Область:** Wintime Control, Wintime.Connector.UsrModbus, MQTT-брокер, внутренний CLI выпуска лицензий
- **Основные решения:** полностью offline; JWS/JWT ES256; публичные ключи встроены в код Control и коннектора; подписанный `exp` — единственный авторитетный момент окончания; постоянный `InstallationId` из общей конфигурации деплоя; подписанный список `licensed_imm_ids`; стабильные `ImmId`, задаваемые вручную при создании ТПА; без льготного периода; awaitable MQTT-публикация внутри tick; двухэтапная загрузка с предпросмотром; служебный MQTT bootstrap; автономный `Source=file`; минимум restart engine; при запрете опроса автомат цикла переходит в `S6_Stopped` (CONN-05), при restart создаётся заново.
- **Зависимость:** CONN-05 — состояние `S6_Stopped` в `MachineStateMachine` USR-Modbus (отдельный пункт беклога, реализуется до фазы 2A; спека — в репозитории коннектора).

**Как читать.** Каждое правило формулируется один раз в разделах 5–8; сценарии (раздел 3), сводка ошибок (10.1), тесты (11) и документы (13.2) ссылаются на них, а не повторяют.

## 1. Контекст

Wintime Control остаётся бессрочным и без функциональных ограничений: справочники, задания, отчёты и данные доступны при любом состоянии лицензии.

Платный USR-Modbus коннектор ограничивается **сроком** и **подписанным списком `licensed_imm_ids`** — конкретных ТПА, которые разрешено обслуживать. Число лицензированных ТПА равно длине списка; выбора «первых N» нет. Любое изменение состава — только перевыпуск JWT. Архивный или отсутствующий в конфигурации `ImmId` остаётся в списке до перевыпуска.

Без разрешения коннектор не запускает новые Modbus-опросы; телеметрия прекращается, и Control переводит ТПА в обычный `Offline` по таймауту. Нового состояния ТПА нет.

Режимы коннектора:

- **`Source=control`** — лицензия хранится в Control и вместе со списком активных ТПА выдаётся коннектору через служебный MQTT bootstrap request/response (не REST).
- **`Source=file`** — коннектор автономно читает локальные JWT и `machines.json`; Control не нужен.

В обоих режимах коннектор получает постоянный ожидаемый `Connector__InstallationId` из общего `INSTALLATION_ID` деплоя. Для позднего подключения Control к файловой установке Manager/Admin может явно задать `Imm.Id` при создании ТПА (UC-12).

Control проверяет сохранённую лицензию только для предупреждений в UI. Коннектор независимо проверяет JWT и является единственным авторитетом разрешения на сбор. MQTT-контракт телеметрии не меняется.

**Сторонние коннекторы.** Лицензия — условие использования официального USR-Modbus коннектора, а не условие приёма телеметрии в Control. Сторонний коннектор к ТПА, публикующий телеметрию по открытому контракту Control, условий лицензии не нарушает и угрозой её обхода не считается: это легитимная интеграция (на практике редкая — собственный коннектор написать сложно). Поэтому Control не проверяет JWT на входящих MQTT-сообщениях, а защита лицензии ограничивается самим USR-Modbus коннектором. Сторонний коннектор подключается к брокеру как часть периметра установки — так же, как официальные (например, контейнером в той же Docker network).

**Доверенная среда.** Брокер, Control, коннектор и локальная конфигурация — один периметр доверия. По умолчанию брокер доступен только в Docker network установки, порт на host/LAN не публикуется. Заказчик, самостоятельно настраивающий установку, может опубликовать порт под свою ответственность: для лицензии это не угроза, поскольку лицензионную границу обеспечивает JWS, а не MQTT. Аутентификация и topic ACL для bootstrap не требуются.

## 2. Цели и границы

### 2.1. Цели

1. Работа без интернета и сервера поставщика.
2. Невозможность подделать условия лицензии без приватного ключа.
3. Привязка к конкретной установке.
4. Ограничение срока и состава `ImmId` на всю установку: копирование JWT в несколько процессов не расширяет объединённый набор разных ТПА.
5. Двухэтапная загрузка Manager/Admin: предпросмотр, затем подтверждение только действующей лицензии.
6. Предупреждения в desktop-контуре и dashboard Operator, только если USR-Modbus применим по конфигурации Control; без баннера в `/mobile` и `/shift-lead`.
7. Немедленное прекращение новых опросов без разрешения; offline-работа только по кешированной действующей лицензии.
8. Служебный обмен по MQTT без REST API коннектора и обязательной MQTT-аутентификации.
9. Автономный `Source=file` с hot reload только содержимого лицензии и машинных JSON каждые 60 с (6.6).
10. Позднее подключение Control без перевыпуска JWT за счёт сохранения исходных `ImmId`.
11. Offline-ротация ключей через обновление обоих приложений с одновременным доверием старому и новому `kid`.

### 2.2. Не входит в первую реализацию

- Лицензирование Control, эмулятора, OpcUa, Keba и других коннекторов; общий NuGet-пакет лицензирования.
- Лицензионная проверка входящей телеметрии: сторонние коннекторы легитимны (раздел 1).
- Клиентский портал, online-активация и online-отзыв.
- Аппаратный отпечаток, защита от перевода часов, obfuscation .NET-кода.
- Передача фактического состояния лицензии/heartbeat от коннектора в Control.
- REST для служебного обмена Control ↔ USR-Modbus (пользовательские settings/warning API остаются REST).
- Несколько установок Control на одном брокере.
- Обязательная MQTT-аутентификация и ACL; существующие broker credentials можно использовать, но они не лицензионная граница. Защита брокера при публикации порта — ответственность заказчика, настраивающего установку.
- Изменение `licensed_imm_ids` в Control.
- Feature flags Control (ROS-07); настройка, отключающая лицензирование в production.
- Hot reload startup-only настроек (6.6) и встроенных ключей.
- Snapshot/restore `MachineStateMachine` при restart и приостановке опроса.
- Изменение автомата цикла: состояние `S6_Stopped` реализуется в CONN-05, эта спека только вызывает его (6.4).
- Изменение `Imm.Id` существующей записи, перенос истории и слияние дубликатов: при расхождении JWT перевыпускают на существующий ID.

## 3. Акторы и сценарии (use cases)

### 3.1. Акторы

- **Поставщик** — выпускает лицензию CLI, хранит приватный ключ.
- **Интегратор** — генерирует `INSTALLATION_ID` и стабильные `ImmId`, готовит деплой, обновляет Control и коннектор согласованно.
- **Manager/Admin** — получает `InstallationId`, просматривает и подтверждает лицензию.
- **USR-Modbus** — получает snapshot по MQTT или читает файлы, проверяет лицензию, ограничивает опросы.
- **Control** — хранит установку и JWT, отвечает на bootstrap, рассчитывает предупреждения.
- **Observer/Operator** — видят только баннер в dashboard-контуре.
- **Adjuster** — баннера не видит: его интерфейс — только `/mobile`.
- **ShiftLead** — баннера не видит, контур `/shift-lead` не расширяется.

### UC-01. Первичная выдача и установка

**Актор:** Manager/Admin, поставщик.

1. Интегратор один раз генерирует `INSTALLATION_ID` в постоянном `.env`; migrations-runner сохраняет его в `InstallationSettings`, коннектор получает его как `Connector__InstallationId` (8.1). Для файловой установки интегратор также генерирует GUID каждого ТПА.
2. Manager/Admin копирует `InstallationId` из настроек (или поставщик получает его от интегратора).
3. Поставщик запускает CLI с `InstallationId`, `usr-modbus`, полным списком `ImmId`, датой окончания и IANA-зоной; CLI вычисляет `exp` и подписывает JWT (5.1).
4. Manager/Admin загружает файл: предпросмотр, затем подтверждение только `Valid` (8.3).
5. Коннектор получает JWT в bootstrap (8.4) или читает его по `LicenseFilePath` (7.3) и применяет после собственной проверки (6.3).

**Альтернативы:** невалидный/истёкший файл виден в предпросмотре, но не подтверждается; отмена, ошибка и несовпадение хешей не меняют текущую лицензию; файл > 64 КиБ отклоняется.

**API:** `GET /api/settings/licensing`, `POST /api/settings/licensing/usr-modbus/preview`, `PUT /api/settings/licensing/usr-modbus`; MQTT bootstrap либо файлы.

**Тесты:** `LicenseIssuerTests.IssuedLicense_RoundTrips`, `LicensingApiTests.PreviewValidLicense_DoesNotChangeCurrent`, `LicensingApiTests.ConfirmValidLicense_ReplacesCurrent`, `UsrModbusLicenseIntegrationTests.NewLicense_AppliesWithoutRestart`.

### UC-02. Штатная работа без интернета и без Control

**Актор:** USR-Modbus. Коннектор не обращается к поставщику. В `Source=control` при transport/envelope failure работает по последнему авторитетному snapshot (6.1.1); без первого ответа и кеша сбор не начинается, trial нет. В `Source=file` Control не нужен (7.3).

**Тесты:** `PollingSupervisorTests.ControlUnavailable_UsesCachedBootstrap`, `PollingSupervisorTests.NoInitialControlResponse_DoesNotStartPolling`, `PollingSupervisorTests.FileMode_WorksWithoutControl`.

### UC-03. Ограничение состава и количества ТПА

**Актор:** USR-Modbus, пользователи Control. Опрашиваются только описания ТПА, чьи `ImmId` входят в `licensed_imm_ids`; порядок строк не влияет (6.3, 7.1, 7.2). Изменение состава — только перевыпуск. Два процесса с одним JWT не расширяют объединение; одновременный опрос одного `ImmId` исключается эксплуатационным инвариантом одного активного USR-Host на установку. Control показывает активные ТПА вне списка (8.5).

**Тесты:** `LicensePolicyTests.UnlistedImm_IsNotPolled`, `LicensePolicyTests.OnlyListedImms_AreSelectedRegardlessOfOrder`, `LicensePolicyTests.SameJwtInTwoProcesses_CannotExpandUnionOfLicensedImms`, `LicensePolicyTests.ChangedLicensedSet_RequiresReplacementJwt`, `MachineSelectionTests.MalformedFileInFileMode_DoesNotFallback`.

### UC-04. Лицензия отсутствует или невалидна

**Актор:** Control, USR-Modbus. Разрешения нет сразу, льготного периода нет (6.2). Перезапуск, удаление кеша и замена невалидной лицензии другой невалидной разрешения не создают. Авторитетный response с `token: null`/невалидным JWT — запрещающий snapshot, а не transport failure (6.1.1). Control показывает Critical при активных USR-Modbus (8.5).

**Тесты:** `LicensePolicyTests.MissingLicense_DoesNotStartPolling`, `LicensePolicyTests.InvalidLicense_DoesNotStartPolling`, `LicensePolicyTests.RestartWithoutValidLicense_RemainsBlocked`, `LicensingApiTests.PreviewInvalidLicense_DoesNotChangeCurrent`.

### UC-05. Подлинная лицензия истекла

**Актор:** USR-Modbus, Control. Ровно в `exp` следующий tick не запускается; начатый завершается (6.4). Истёкшая и невалидная различаются в Control, но обе дают `Blocked`. Поздний запуск, удаление JWT и недоступность Control разрешение не восстанавливают.

**Тесты:** `LicensePolicyTests.BeforeExp_AllowsPolling`, `LicensePolicyTests.AtExp_DoesNotStartNextPolling`, `LicensePolicyTests.ExpiredCachedLicense_RemainsBlockedOffline`, `LicensingApiTests.ConfirmExpiredLicense_DoesNotChangeCurrent`.

### UC-06. Продление или исправление лицензии

**Актор:** Manager/Admin, USR-Modbus. Предпросмотр показывает отличия от текущей лицензии (8.3); после подтверждения коннектор применяет JWT на очередном согласовании. Продление не вызывает restart engine (6.5). Если лицензию уже заменили после предпросмотра — HTTP 409, нужен новый предпросмотр (включая первую загрузку с `baseTokenSha256 = null`).

**Тесты:** `LicensePolicyTests.ValidUnexpiredLicense_ResumesPolling`, `LicensingApiTests.CancelledPreview_DoesNotChangeCurrent`, `LicensingApiTests.ChangedBaseLicense_ReturnsConflict`, `UsrModbusLicenseIntegrationTests.ValidReplacement_ResumesPollingWithoutRestart`.

### UC-07. Начатый tick завершается до остановки

**Актор:** USR-Modbus. Начатый tick со всеми `ReadBlock` и не более чем одной awaitable-публикацией завершается, следующий не запускается; остановка engine ждёт drain (6.4).

**Тесты:** `PollingSupervisorTests.PollCompletedBeforeBlock_PublishesButDoesNotPollAgain`, `ConnectorEngineTests.ExpiryBetweenBlocks_CompletesStartedTickAndPublishesAtMostOnce`, `PollingSupervisorTests.StopDuringDrain_DoesNotCancelCurrentPublishAttempt`, `ConnectorEngineTests.PublishTimeout_EqualsPollInterval`, `ConnectorEngineTests.SlowPublish_TimesOutAndCompletesTick`, `ConnectorEngineTests.BlockedNextTick_DoesNotStart`.

### UC-08. Предупреждения для ролей

**Актор:** Admin, Manager, Observer, Operator. Баннер через `GET /api/dashboard/license-warning` по матрице 8.5; без активных USR-Modbus — `null`. Ссылка в настройки — только Manager/Admin, остальным — «Сообщите администратору». `/mobile` и `/shift-lead` баннер не показывают и endpoint не опрашивают (9.2).

**Тесты:** `LicenseWarningApiTests.NoActiveUsrModbusAndMissingLicense_ReturnsNull`, `LicenseWarningApiTests.NoActiveUsrModbusAndExpiredLicense_ReturnsNull`, `LicenseWarningApiTests.ArchivingLastUsrModbus_ClearsWarning`, `LicenseWarningApiTests.ValidLicense_AllActiveUnlicensed_ReturnsUnlicensedWarning`, `LicenseWarningApiTests.Operator_CanReadDashboardWarningOnly`, `LicenseWarningApiTests.ShiftLead_CannotReadDashboardWarning`, `DefaultLayout.licenseWarning.spec.js`, `MobileLayout.noLicenseWarning.spec.js`, `ShiftLeadLayout.noLicenseWarning.spec.js`.

### UC-09. Control пытается выдать разрешение без действующей лицензии

**Актор:** модифицированный/ошибочный Control. Коннектор сам проверяет подпись, claims, `now < exp` и тройное совпадение ID установки (6.3); флага разрешения от Control нет. Согласованные envelope и JWT другой установки не авторизуют. Действующий кеш работает до `exp`, пока не получен авторитетный запрещающий snapshot.

**Тесты:** `LicensePolicyTests.ModifiedControl_CannotAuthorizeWithoutValidJwt`, `LicensePolicyTests.ForeignInstallationResponse_DoesNotAuthorizeMatchingForeignEnvelopeAndJwt`, `LicensePolicyTests.DeletedLocalState_DoesNotStartTrial`.

### UC-10. Приложение работает после блокировки

**Актор:** любой пользователь. Никаких redirect, logout, скрытия функций или удаления данных; только обычный `Offline`. Телеметрия сторонних коннекторов принимается как обычно (раздел 1).

**Тесты:** `LicensingApiTests.BlockedLicense_DoesNotRestrictApplicationData`, `UsrModbusLicenseIntegrationTests.BlockedConnector_EventuallyProducesOrdinaryOffline`, `MqttPipelineTests.ThirdPartyTelemetry_WithoutUsrModbusLicense_IsAccepted`.

### UC-11. Hot reload сохраняет engine; запрет опроса приостанавливает FSM, restart создаёт его заново

**Актор:** PollingSupervisor, ConnectorEngine. Правила сохранения/restart engine — 6.5, перевод FSM в `S6_Stopped` — 6.4.

**Тесты:** `PollingSupervisorTests.LicenseRenewal_PreservesEngineAndFsm`, `PollingSupervisorTests.TimeoutAndDuplicateSnapshot_DoNotRestartEngine`, `PollingSupervisorTests.FormattingOnlyConfigChange_DoesNotRestartEngine`, `PollingSupervisorTests.SemanticConfigChange_RestartsOnlyAffectedImmAfterDrain`, `PollingSupervisorTests.GlobalBlockedAndResume_PreserveEngine`, `ConnectorEngineTests.DeniedTick_StopsFsmWithoutRestartingEngine`, `ConnectorEngineTests.FirstAllowedTick_ResumesFromS0AndProcessesSnapshot`, `ConnectorEngineTests.Restart_DoesNotFabricateLastCycle`.

### UC-12. Позднее подключение Control с исходными `ImmId`

**Актор:** интегратор, Manager/Admin, поставщик. **Предусловие:** `Source=file` работает со стабильными GUID, JWT выпущен на них и общий `InstallationId`.

1. Control инициализируется тем же `INSTALLATION_ID`.
2. Каждый ТПА создаётся через `POST /api/imm` с явным исходным `id` (8.1, 9.3).
3. Тот же JWT подтверждается в Control без перевыпуска; при переходе на `Source=control` bootstrap передаёт те же ID.

**Альтернативы:** пустой `id` — автогенерация; `Guid.Empty`/невалидный — 400; занятый (включая архивный) — 409 `immIdConflict`; ID существующего ТПА не меняется; если ТПА уже создан с другим ID — перевыпуск JWT.

**Тесты:** `ImmApiTests.CreateWithExplicitId_UsesRequestedId`, `ImmApiTests.CreateWithoutId_GeneratesId`, `ImmApiTests.CreateWithDuplicateActiveOrArchivedId_Returns409`, `ImmApiTests.ConcurrentCreateWithSameId_OnlyOneSucceedsOther409`, `ImmApiTests.Update_DoesNotChangeId`, `LicensingApiTests.LateControlConnectionWithOriginalImmIds_AcceptsExistingJwt`, `ImmDictionary.create.spec.js`.

## 4. Архитектура компонентов

### 4.1. Внутренний CLI поставщика

Отдельный консольный проект в решении USR-Modbus: выпуск JWT, проверка аргументов, расчёт `exp` (5.1), внешний файл приватного ключа, экспорт публичного ключа в base64 X.509 SubjectPublicKeyInfo для встраивания в код. Приватный ключ не попадает в исходники, образы, JWT, логи и `.env` заказчика.

### 4.2. Control

- **LicensingService** — preview/confirm, проверка по встроенным ключам, сравнение версий, состояние и предупреждения.
- **InstallationSettings** — постоянный ID установки (8.1).
- **ConnectorLicenses** — текущий JWT и метаданные загрузки (8.1).
- **Imm creation API** — необязательный явный `Imm.Id` (8.1).
- **ConnectorBootstrapService** — snapshot: установка, JWT, активные ТПА с `Template.ConnectorType = usr-modbus`.
- **MqttConnectorRequestHandler** — принимает bootstrap-запросы и отвечает с `requestId` (8.4).
- **Warning API** — dashboard-контур поверх `LicensingService` (8.5).

Control не получает heartbeat, список engine или подтверждение применения лицензии. REST `/api/connectors/usr-modbus/license` не создаётся; новый коннектор не использует REST `/machines`.

### 4.3. USR-Modbus Host

- **LicenseValidator** — криптографическая и семантическая проверка JWT по встроенным ключам (5).
- **LicensePolicy** — `Valid`/`Blocked`, `now < exp`, совпадение ID установки, пересечение с `licensed_imm_ids` (6.2–6.3).
- **MqttBootstrapClient** — request/response, общий `BootstrapTimeout`, разбор и классификация ответа (6.1, 6.1.1).
- **LocalConfigurationLoader** — валидация startup-only конфигурации (включая пути к файлам) при запуске и перечитывание содержимого файлов из whitelist на цикле (6.6).
- **AliasConfigurationLoader** — единая безопасная проверка alias и пути (7.4).
- **LicenseStateStore** — кеш последнего авторитетного snapshot для `Source=control` (6.1.1).
- **PollingSupervisor** — 60-секундное согласование, карта engine по `ImmId`, `ConfigurationReady`, restart и drain (6.4–6.5).
- **ConnectorEngine** — таймер, tick `PollOnce`, один долгоживущий `MachineStateMachine`, per-tick барьер с переводом FSM в `S6_Stopped`, awaitable-публикация (6.4–6.5).

Отдельного `MachineOrdering` и `LicenseStatusPublisher` нет. MQTT-контракт телеметрии не меняется; добавляются только служебные topic. REST-клиент Control в коннекторе больше не используется.

## 5. Контракт лицензии и ключи

### 5.1. JWS/JWT

Компактный JWT с подписью ES256 (P-256 + SHA-256), без шифрования. Заголовок: `typ = JWT`, `alg = ES256`, `kid`.

| Claim | Обяз. | Правило |
| --- | --- | --- |
| `ver` | Да | Ровно `1` |
| `jti` | Да | Непустой уникальный ID лицензии |
| `installation_id` | Да | GUID установки |
| `connector_type` | Да | Ровно `usr-modbus` |
| `licensed_imm_ids` | Да | Непустой массив уникальных GUID ≠ `Guid.Empty` |
| `customer_name` | Нет | До 200 символов |
| `expires_on` | Да | `YYYY-MM-DD`, дата окончания включительно (для выпуска и отображения) |
| `time_zone` | Да | Непустая IANA-зона до 100 символов; разрешается через tzdb только CLI |
| `exp` | Да | NumericDate, **единственный авторитетный UTC-момент окончания** |
| `iat` | Да | NumericDate выпуска |

**Расчёт `exp` (только CLI).** Локальное `00:00` дня, следующего за `expires_on`, в `time_zone`: ambiguous local time — более ранний UTC-момент; invalid local time — первый существующий локальный момент после `00:00`. Пример: `2026-12-31`, `Europe/Moscow` → `exp = 2027-01-01T00:00:00+03:00`.

Validators Control и коннектора проверяют наличие и формат claims, но **не пересчитывают** `exp` по `expires_on`/`time_zone` и не обращаются к системной tzdb; разные версии tzdb не меняют результат. При расхождении полей разрешение определяет только `exp`.

`licensed_imm_ids` сравниваются как GUID в канонической форме (`D`, нижний регистр); неразбираемая строка делает claim невалидным. Claim `max_imms` нет: `maxImms = licensed_imm_ids.Count`. Перевыпуск передаёт полный список, а не дельту.

**Два этапа проверки:** (1) подпись, `kid`, алгоритм (allowlist только `ES256`; `alg=none`, неизвестный `kid`, неверный тип ключа отклоняются), обязательные claims и формат; (2) срок по `exp`. Поэтому подлинная истёкшая лицензия (`Expired`) отличается от невалидной (`Invalid`).

**Требования к реализации проверки** (обе стороны; Control уже использует `Microsoft.IdentityModel.Tokens`/`System.IdentityModel.Tokens.Jwt`, у которых по умолчанию `ClockSkew = 5 мин`, а истёкший токен — исключение проверки):

- встроенная проверка срока библиотеки отключена (`ValidateLifetime = false`, `ClockSkew = TimeSpan.Zero`); этап 1 выполняется без учёта времени, этап 2 — собственное сравнение `now < exp` без допуска;
- `iat` и `nbf` не участвуют в разрешении: `iat` в будущем (расхождение часов поставщика и площадки) не делает лицензию `Invalid`; `nbf`, если присутствует, игнорируется;
- `licensed_imm_ids` и прочие claims читаются из исходного JSON payload с проверкой JSON-типа, а не через `ClaimsIdentity`: там массив из одного элемента превращается в строку. Строка вместо массива — `Invalid`; CLI всегда пишет массив;
- `exp`/`iat` — целые NumericDate; дробное или нечисловое значение — `Invalid`.

### 5.2. Доверие к ключам и ротация

- Приватный ключ — только у поставщика во внешнем защищённом хранилище.
- Набор доверенных публичных ключей **встроен в исходный код Control и USR-Modbus**; не загружается из `.env`, JSON, JWT, MQTT, файла лицензии или `machines.json`. Подмена требует модификации приложения.
- Элемент набора: непустой уникальный `Kid`, `Algorithm = ES256`, ключ P-256 в base64 SPKI; корректность проверяется тестами сборки.

**Ротация** (hot reload ключей нет):

1. Выпустить и развернуть обе версии со старым и новым ключом; старые JWT продолжают работать.
2. Только после этого выпускать JWT с новым `kid`. Обновлён только Control — коннектор отклонит JWT; только коннектор — Control отклонит preview/confirm.
3. Когда все установки получили новый JWT, удалить старый ключ отдельным обновлением обоих приложений. После этого неистёкший JWT со старым `kid` становится `Invalid`.

Online-отзыва нет; естественное ограничение старого JWT — `exp`.

## 6. Политика разрешения USR-Modbus

### 6.1. Периодическая синхронизация

Каждые **60 с** `PollingSupervisor` выполняет согласование; период отсчитывается от начала цикла. **Первое согласование выполняется сразу при старте** (после валидации startup-only настроек и подключения к брокеру, но без ожидания периода); до его завершения engine не создаются и опросы не идут. В `Source=control` при отсутствии ответа на первый запрос сразу используется кеш (6.1.1). `BootstrapTimeout` по умолчанию **10 с**, обязан быть меньше периода; новый request не публикуется, пока не завершён предыдущий.

**`BootstrapTimeout` охватывает и публикацию request, и ожидание response.** Отсчёт — непосредственно перед `PublishAsync`; связанный cancellation token передаётся в обе операции. MQTT-клиент обязан соблюдать отмену публикации — внешнего `WaitAsync` над неотменяемым `Task` недостаточно. Timeout — transport failure; на следующем цикле новый `requestId`, поздний ответ отбрасывается.

**`Source=control`:** опубликовать request с новым `requestId` → дождаться response → классифицировать (6.1.1) → применить авторитетный snapshot независимо от валидности JWT, либо при transport/envelope failure — последний авторитетный snapshot (в памяти процесса, а после запуска — из кеша) → атомарно сохранить каждый новый авторитетный snapshot. Локальный `machines.json` не читается.

**`Source=file`:** заново прочитать содержимое JWT, `machines.json` и `<alias>.json` по путям, заданным при запуске (6.6); Control и bootstrap-кеш не используются.

**Далее в обоих режимах:** проверить JWT и политику на текущее время (6.3) → вычислить разрешённый набор как пересечение доступных описаний с `licensed_imm_ids` → сверить карту engine (6.5) → перед каждым tick применять барьер (6.4).

#### 6.1.1. Авторитетный response, fallback и кеш

**Response авторитетен**, если одновременно: получен до timeout для текущего запроса; `retained=false`; `requestId` совпадает; JSON-envelope структурно валиден — `installationId` непустой GUID, `token` — `null` или строка, `machines` — массив, где каждый `immId` — валидный GUID ≠ `Guid.Empty`, уникальный после нормализации к канонической форме (5.1), с тем же правилом, что в `machines.json` (7.2), а также строковым `immName` и `connectorAlias` типа string/null. Первый такой response завершает ожидание, повторные отбрасываются.

**Разбор.** Ответ десериализуется `System.Text.Json` с настройками по умолчанию: имена с учётом регистра, комментарии и висящие запятые запрещены, неизвестные свойства игнорируются и не попадают в snapshot/кеш. Поля `requestId`, `installationId`, `token`, `machines` и `immId`, `immName`, `connectorAlias` объявлены обязательными (`required`); `token` и `connectorAlias` допускают `null`, но не отсутствие. Любая ошибка десериализации — envelope failure. Повторяющиеся свойства отдельно не проверяются (действует last-value-wins): Control их не генерирует, а подделка ответа в доверенной среде уже принята (8.4). Настройки существующих загрузчиков коннектора (`PropertyNameCaseInsensitive`, комментарии) для bootstrap не используются. Строгая схема `machines.json` (7.2) — отдельное правило для файла, который правит человек.

**В авторитетность не входят** проверка JWT, совпадение `installationId` с ожидаемым и грамматика alias (последняя изолируется на ТПА, 7.4). Авторитетный response применяется и сохраняется как единственный актуальный snapshot:

| Содержимое | Результат |
| --- | --- |
| `installationId` ≠ локального `Connector__InstallationId` | `Blocked/Invalid` при любом `token` |
| `token: null` | `Blocked/Missing` |
| Невалидный JWT, JWT другой установки или типа | `Blocked/Invalid` |
| Подлинный JWT, `now >= exp` | `Blocked/Expired` |
| Действующий JWT, `installation_id` = ожидаемому = envelope | Разрешение для `licensed_imm_ids` |

Пустой `machines` тоже авторитетен (6.5). После запрещающего авторитетного snapshot прежний JWT не используется в текущем процессе, а после успешной записи snapshot — и после перезапуска.

**Прежний snapshot используется только при transport/envelope failure** (в памяти процесса; сразу после запуска — загруженный из кеша): timeout (включая отмену зависшей публикации), disconnect, ошибка публикации, нет ответа; поздний, чужой, повторный или retained response; ошибка десериализации — повреждённый JSON, отсутствующие или неверно типизированные поля; невалидный `installationId`; структурно невалидные или дублирующиеся по `immId` машины. Актуальный snapshot при этом не меняется; если его нет (первый запуск без пригодного кеша), опросы не запускаются.

**Хранение (только `Source=control`):**

- `Connector__BootstrapCachePath`, по умолчанию `/app/data/usr-modbus-bootstrap.json`; `/app/data` — постоянный Docker volume.
- Envelope: `schemaVersion = 1`, информационный `savedAtUtc` (не продлевает лицензию), `installationId`, `token`, `machines`; сохранённого `Valid` нет.
- При чтении `installationId` кеша и `installation_id` JWT сверяются с ожидаемым ID; несовпадение — `Blocked/Invalid`. Ожидаемый ID из кеша не перенимается.
- Запись: временный файл в том же каталоге и атомарный rename поверх активного файла; отдельной инвалидации прежнего snapshot нет. На диске в любой момент целиком лежит либо прежний, либо новый snapshot. Временные файлы при запуске не используются.
- Отсутствие кеша — штатное начальное состояние. Повреждённый, неполный или с неподдерживаемым `schemaVersion` — ошибка в лог, опросы запрещены до нового авторитетного ответа. Структурно валидный кеш с плохим JWT — запрещающий snapshot, а не повреждение.
- **Применение не зависит от записи.** Новый авторитетный snapshot применяется в памяти сразу после классификации и становится актуальным snapshot процесса; при последующем transport/envelope failure в текущем процессе используется именно он, а не файл на диске.
- **Ошибка записи или rename** не меняет разрешение: коннектор пишет ошибку в лог и продолжает работать по snapshot в памяти, `Blocked` из-за ошибки хранения не наступает. На следующем цикле записывается новый авторитетный snapshot, а при transport/envelope failure повторяется запись актуального snapshot из памяти. На диске остаётся прежний snapshot; если процесс перезапустится до успешной записи, он стартует по прежнему snapshot до первого авторитетного ответа — осознанное ограничение (10.3).

### 6.2. Состояния

| Ситуация | Состояние | Опрашиваются |
| --- | --- | --- |
| Подлинная подходящая лицензия, `now < exp` | `Valid` | Настроенные ТПА из `licensed_imm_ids` |
| То же, `now >= exp` | `Blocked/Expired` | Нет |
| Лицензии нет | `Blocked/Missing` | Нет |
| Невалидна или другой установки/типа | `Blocked/Invalid` | Нет |

`UnlicensedImms` (есть ТПА вне списка) и `ExpiringSoon` (`0 < exp - now <= 14 дней`) — только предупреждения Control (8.5), не состояния коннектора. Нелицензированные ТПА не блокируют лицензированные; до `exp` раннего ограничения и grace period нет.

### 6.3. Вычисляемое разрешение

Накопительного состояния нет: ни trial, ни льготного периода, ни монотонного deadline, ни защёлки `Blocked`. В `Source=control` хранится только кеш 6.1.1, в `Source=file` — ничего. При каждой оценке:

1. JWT проходит полную проверку 5.1 (`connector_type`, `installation_id`, `licensed_imm_ids`, `kid`, остальные claims). Ожидаемый `Connector__InstallationId` обязан совпасть с `installation_id`, а в `Source=control` — ещё и с `installationId` envelope. Ожидаемый ID никогда не берётся из проверяемых данных.
2. Разрешение — только при успешной проверке и `now < exp`, ровно на `licensed_imm_ids`.
3. Иначе новые опросы запрещены.
4. Действующая замена возобновляет сбор; невалидная или истёкшая прав не даёт.
5. Недоступность Control не меняет кеш: действующий работает до `exp`.
6. Удаление кеша или локальных файлов лишает разрешения, но не создаёт trial.

### 6.4. Барьер: один tick, drain и публикация

**Единица опроса — один tick `ConnectorEngine.PollOnce`** со всеми `ReadBlock`; проверок перед отдельными `ReadBlock` нет.

**Перед tick** (после срабатывания таймера, до создания/использования reader и первого `ReadBlock`) engine проверяет через делегаты, читающие состояние в памяти (без MQTT и файлового I/O):

- есть действующее лицензионное разрешение и `now < exp` по `TimeProvider` engine;
- собственный `ImmId` входит в разрешённый набор;
- `ConfigurationReady = true`: `ImmId` в актуальной валидной топологии, не-null alias прошёл 7.4, `<alias>.json` прочитан и валиден, не ожидается остановка или restart;
- polling loop не остановлен.

Состояние делегатов обновляет supervisor на 60-секундном согласовании. При отказе tick не начинается; это **не Modbus-ошибка**: нет `Disconnected`, `StateUpdated` и синтетической телеметрии. Engine сохраняется или удаляется только по 6.5.

**Перевод FSM в `S6_Stopped` (контракт CONN-05).** На каждом запрещённом tick engine вызывает идемпотентный `MachineStateMachine.Stop()`: автомат переходит в `S6_Stopped` (новый номер: `S5` уже занят существующим `S5_Cooldown`), сбрасывая незавершённый цикл, кеш сигналов, таймеры и Offline/Alarm-историю. На первом разрешённом tick автомат переходит `S6_Stopped → S0_Start` и в том же tick обрабатывает свежий снимок. Вход и выход не создают `StateUpdated`, MQTT-сообщений и `lastCycle`. Поэтому любая пауза опроса — даже на одно согласование — отбрасывает незавершённый цикл, а `SeriesGapMs` сохраняет единственный смысл порога между циклами серии.

**После начала tick** блокировка (наступление `exp`, замена лицензии, потеря `ConfigurationReady`) не прерывает оставшиеся `ReadBlock`; следующий tick не запускается. Ошибки Modbus обрабатывает существующий FSM.

**Публикация — awaitable-часть tick.** Tick публикует не более одного сообщения: если FSM не вернул состояние или состояние не публикуется (`Offline` — по контракту телеметрии), публикации нет. Для полученного публикуемого результата — одна штатная попытка, контракт возвращает `Task` (`Func<..., Task>`); fire-and-forget запрещён. Tick не завершается, пока попытка не закончится успехом, ошибкой или таймаутом — нет параллельных публикаций, порядок сохраняется. Повторной лицензионной проверки перед публикацией нет.

- **`PublishTimeout = PollIntervalMs`** текущей проверенной конфигурации, отсчитывается по `TimeProvider` от начала попытки; отдельной настройки нет. MQTT-клиент обязан соблюдать отмену.
- Timeout или ошибка — сообщение теряется без очереди и ретраев.
- Медленный broker может отложить следующий tick не более чем на `PublishTimeout`; пропущенные срабатывания `PeriodicTimer` схлопываются, догоняющей серии и параллельных tick нет.

**Drain.** Остановка/замена engine: сначала запрет следующего tick, затем ожидание текущего tick вместе с публикацией. Token polling loop публикацию не отменяет; используется отдельный drain-token, связанный с `PublishTimeout`.

### 6.5. Жизненный цикл engine

**Ключ engine — стабильный `ImmId`.** Supervisor хранит карту engine и их последних валидных семантических конфигураций; безусловное пересоздание на каждом цикле запрещено. Семантическое сравнение — над проверенными типизированными конфигурациями (device connection, poll interval, registers, batching, state-machine settings), а не над байтами JSON.

| Событие | Engine |
| --- | --- |
| Повторный/неизменный snapshot, timeout, disconnect, reconnect, fallback на кеш | Сохраняется |
| Продление JWT, смена `jti`/`exp`/`licensed_imm_ids` при сохранении разрешения `ImmId` | Сохраняется |
| Глобальный `Blocked` и последующее восстановление | Сохраняется для ID в актуальном валидном описании; tick запрещает барьер, FSM в `S6_Stopped` (6.4). Отбор по `licensed_imm_ids` при `Blocked` не пересчитывается (см. ниже) |
| Изменение `immName`; formatting-only правка; порядок свойств | Сохраняется |
| Временно отсутствующий/повреждённый `machines.json` или `<alias>.json`; `connectorAlias: null` или неверный alias в bootstrap | Сохраняется с последней валидной конфигурацией, `ConfigurationReady = false`; после исправления — сохранение или один restart по семантике |
| Смена `connectorAlias`; реальное семантическое изменение `ConnectorConfig` | Restart только этого `ImmId` после drain, с причиной в логе |
| Новый разрешённый настроенный `ImmId` | Новый engine |
| `ImmId` удалён, архивирован, отсутствует в валидном источнике или вне `licensed_imm_ids` | Запрет tick → drain → удаление; повторное появление — новый engine и FSM |
| **Валидный авторитетный `machines: []`** (файл или bootstrap) | Удаляются все engine после drain, **с приоритетом над глобальным `Blocked`**; повторно появившийся ID получает новый engine и FSM. Missing/unreadable/invalid — не `[]` |

**Лицензионный набор при `Blocked`.** Строка «вне `licensed_imm_ids`» применяется только к списку из **действующего** (`Valid`) JWT. Пока состояние `Blocked` (`Missing`/`Invalid`/`Expired`, в том числе истёкший JWT с другим списком), лицензионный набор карты engine заморожен на последнем `Valid` текущего процесса: engine не создаются и не удаляются из-за лицензии. Удаление при `Blocked` происходит только по топологии — исчезновение ID из валидного описания или `[]`. При следующем `Valid` набор пересчитывается по его списку: ID вне нового списка — drain и удаление, новые настроенные ID — новый engine. После restart процесса в `Blocked` engine не создаются до первого `Valid`.

**Restart** (engine или процесса) создаёт новый FSM без snapshot/restore.

**Принятое последствие** restart или перевода FSM в `S6_Stopped` во время физического цикла: `lastCycle` с прежними `(CycleNumber, StartTime)` может не прийти, открытая строка `ImmCycle` остаётся с `EndTime = null` — исключена из выпуска и агрегатов, но учитывается в износе ПФ. Коннектор не реконструирует цикл и не публикует искусственное закрытие; Control при молчании ставит обычный `Offline`. Сброс счётчика допустим благодаря составной идентичности цикла.

### 6.6. Границы hot reload

**Исчерпывающий whitelist** (применяется на следующем 60-секундном цикле):

| Область | Что |
| --- | --- |
| Лицензия `Source=file` | Содержимое JWT по `LicenseFilePath` |
| Лицензия `Source=control` | JWT из нового авторитетного snapshot или кеша |
| Список ТПА `Source=file` | Содержимое `machines.json` |
| Alias-конфигурации | Содержимое `ConfigDir/<alias>.json` в обоих режимах, включая появление и удаление файлов |
| Машинная конфигурация | Device connection, poll interval, registers, state-machine settings; restart — по 6.5 |

**Горячо перечитывается только содержимое файлов, а не пути к ним.** `LicenseFilePath`, путь к `machines.json` и `ConfigDir` — startup-only настройки, как и остальная конфигурация процесса; отдельного hot-reload JSON нет. Смена пути (например, перенос каталога) выполняется штатным restart. `.env` и environment процесса не отслеживаются.

**`pollIntervalMs`:** после default 500 мс обязано выполняться **`50 <= pollIntervalMs < 900000`** (целое; `50` и `899999` допустимы). Нижняя граница 50 мс гарантирует производному `PublishTimeout` достаточное время на публикацию в локальный брокер и не даёт перегрузить Modbus-устройство. Ошибка изолирует ТПА (`ConfigurationReady = false`, engine с паузой); `PeriodicTimer` и `PublishTimeout` до успешной валидации не создаются, исключение не роняет процесс.

**Startup-only** (материализуются при запуске, изменение требует штатного restart с drain; автоматического reconnect нет):

| Группа | Настройки |
| --- | --- |
| Режим | `Connector__Source` (`control`/`file`) |
| Установка | `INSTALLATION_ID`, `Connector__InstallationId` |
| Кеш | `Connector__BootstrapCachePath` |
| MQTT | Host/port, ClientId, credentials, TLS |
| Transport | Reconnect delays MQTT, `Connector__BootstrapTimeoutMs`, тайминги request/response |
| Пути к файлам | `Connector__LicenseFilePath`, `Connector__MachinesFilePath`, `Connector__ConfigDir` |

Обычный сетевой reconnect использует те же startup-only параметры. Restart не разрешает смену `InstallationId` существующей установки (8.1). Далее в тексте `LicenseFilePath`, «путь к `machines.json`» и `ConfigDir` означают эти ключи.

**Переход со старых настроек коннектора.** Текущие `ConnectorSettings` (`Source = "api"|"file"` с умолчанием `api`, двойного назначения `SourcePath`, `ApiKey`, `ReconnectDelayMs` загрузки списка) заменяются целиком, без совместимости (legacy-данных нет):

| Было | Стало |
| --- | --- |
| `Source = "api"` (умолчание) | `Connector__Source = control`; умолчания нет, ключ обязателен |
| `Source = "file"` | `Connector__Source = file` |
| `SourcePath` (URL Control) | Удаляется: обмен только по MQTT (8.4) |
| `SourcePath` (путь к `machines.json`) | `Connector__MachinesFilePath` |
| `ApiKey` | Удаляется |
| `ReconnectDelayMs` | Удаляется: повтор — следующее 60-секундное согласование (6.1) |
| `ConfigDir` | `Connector__ConfigDir` без изменений смысла |

Отсутствующий `Connector__Source`, значение `api` или любое другое кроме `control`/`file`, а также оставшиеся `SourcePath`/`ApiKey` — ошибка конфигурации при старте: процесс завершается с ненулевым кодом и понятным сообщением, опросы не начинаются. Тихой интерпретации старых ключей нет.

## 7. Источники конфигурации и состав ТПА

### 7.1. `Source=control`

- `Connector__InstallationId=${INSTALLATION_ID}` обязателен.
- Единственный источник описаний — bootstrap snapshot или его кеш; локальный `machines.json` не читается и не валидируется.
- Control включает все активные ТПА `usr-modbus`, включая нелицензированные; отбор по `licensed_imm_ids` делает коннектор.
- Подписанный ID без описания или архивный не создаёт кандидата и не заменяется другим ТПА.
- `connectorAlias: null` — активный, но ненастроенный ТПА; неверный alias изолирует свой `ImmId` (7.4, 6.5).

### 7.2. `Source=file`: схема `machines.json`

Обязательный UTF-8 файл — **JSON-массив полных объектов** (без `schemaVersion`):

```json
[
  { "immId": "3fa85f64-5717-4562-b3fc-2c963f66afa6", "immName": "ТПА-01", "connectorAlias": "machine-01" }
]
```

| Свойство | Правила |
| --- | --- |
| `immId` | Обязательное; валидный GUID ≠ `Guid.Empty` |
| `immName` | Обязательное; не пустое и не whitespace; используется trimmed; уникальность не требуется |
| `connectorAlias` | Обязательное; соответствует грамматике 7.4 |

**Строго:** имена case-sensitive; missing/`null` свойство, корень `null`/объект/скаляр, `null`-элемент, unknown fields (включая `templateConfig`), comments, trailing commas — невалидны. Повторяющиеся свойства внутри объекта отдельно не проверяются (last-value-wins), как и в bootstrap (6.1.1): разбор — `System.Text.Json` с запретом неизвестных полей, без собственного прохода по JSON-дереву. Дубликаты `immId` после нормализации и `connectorAlias` по `OrdinalIgnoreCase` — невалидны. Ошибка любого элемента делает невалидным весь файл (all-or-nothing). Ошибка логируется с JSON path (`$[2].immId`) и причиной. Коннектор не пропускает строки, не исправляет файл, не генерирует GUID.

| Состояние | Применение |
| --- | --- |
| `[]` | Валидный пустой набор, приоритет над `Blocked` (6.5) |
| Файл отсутствует/недоступен | Пауза tick, engine сохраняются; это не `[]` |
| Невалидный по схеме | Файл отклоняется, пауза tick всех файловых ТПА, engine map сохраняется |
| Валидный непустой | Применяется целиком → пересечение с `licensed_imm_ids` → сверка 6.5 |

Схема отделена от лицензии и alias-файлов: строка вне `licensed_imm_ids` валидна, но не опрашивается; лицензированный ID без строки — не ошибка; отсутствующий/повреждённый `<alias>.json` изолирует только свой ТПА. Порядок строк ни на что не влияет.

### 7.3. Автономный файловый режим

Конфигурация (вся задаётся при запуске): `Connector__Source = file`, `Connector__InstallationId` (обязателен), `Connector__LicenseFilePath`, `Connector__MachinesFilePath`, `Connector__ConfigDir`, настройки MQTT (6.6). На цикле перечитывается только содержимое файлов (6.6). Control и его API не нужны.

| Ошибка | Последствие |
| --- | --- |
| `Connector__InstallationId` отсутствует/невалиден; JWT отсутствует, повреждён, чужой или истёк | Запрещены опросы всех ТПА |
| `machines.json` отсутствует/недоступен | Пауза tick, engine сохраняются |
| `machines.json` нарушает схему 7.2 | Файл отклоняется целиком, пауза всех |
| `<alias>.json` отсутствует/повреждён, `pollIntervalMs` вне диапазона | Пауза только этого ТПА |

Исправление применяется на следующем согласовании. Интегратор заменяет JSON и JWT атомарно (временный файл + rename).

**Архивирование.** Коннектор не читает `Imm.IsActive` Control: пока строка в валидном `machines.json` и ID лицензирован, опрос продолжается. Для вывода ТПА интегратор удаляет строку → drain и удаление engine (6.5); удаление последней строки даёт `[]`. Подписанный список и лицензионная позиция не меняются до перевыпуска.

### 7.4. Безопасный alias и путь

Не-null `connectorAlias` (в `machines.json` и bootstrap) — логическое имя, не путь. До любого файлового доступа он обязан соответствовать:

```regex
^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$
```

Непроверенный alias не передаётся в `Path.Combine`, `File.Exists` или загрузчик. Далее допустим только путь `ConfigDir/<alias>.json`, при этом:

- полный нормализованный путь — **непосредственный child** нормализованного `ConfigDir`;
- имя файла сопоставляется с `<alias>.json` по `Ordinal` на всех ОС (файл `Machine-01.json` не подходит для `machine-01`);
- проверка повторяется при каждом перечитывании, поскольку alias и содержимое `ConfigDir` могут измениться.

| Источник | Область ошибки |
| --- | --- |
| Неверный alias в `machines.json` | Весь файл (7.2) |
| `connectorAlias: null` в bootstrap | Валидный ненастроенный ТПА; response авторитетен |
| Неверная строка alias в bootstrap | Только этот `ImmId`; response авторитетен, кешируется, после restart изоляция повторяется без fallback к прежнему alias |
| Валидный alias, проблемный `<alias>.json` | Только этот ТПА |

Принятые упрощения: уникальность alias между `ImmId` в bootstrap обеспечивает интегратор (коннектор и Control не проверяют); Windows reserved names (`CON`, `NUL`, `COM1`…) не отклоняются — невозможность открыть файл обрабатывается как обычная ошибка `<alias>.json`.

## 8. Хранение и интерфейсы Control

### 8.1. Модель данных

Все `DateTime` — UTC; схему применяет только migrations-runner.

**InstallationSettings** (singleton `Id = 1`): `Id`, `InstallationId: Guid`. ID задаётся извне, БД его не генерирует (нет `gen_random_uuid()`/`HasData`).

| Потребитель | Источник |
| --- | --- |
| `.env` деплоя | `INSTALLATION_ID=<GUID>` |
| `Wintime.Control.Migrations` | `Installation__Id=${INSTALLATION_ID}` |
| USR-Modbus (оба режима) | `Connector__InstallationId=${INSTALLATION_ID}` |
| Control API | Сохранённое значение из `InstallationSettings` |

Migrations-runner при каждом запуске требует валидный непустой GUID: нет строки (новая или существующая БД при апгрейде) — создаёт после применения схемы; совпадает — продолжает; не совпадает или параметр отсутствует/невалиден — ненулевой код без перезаписи и fallback, API по Compose не стартует. API не генерирует и не меняет ID, включая demo/bootstrap-сиды.

| Среда | Источник `INSTALLATION_ID` |
| --- | --- |
| Реальный деплой | Интегратор генерирует один раз; deploy-скрипт — только при отсутствии переменной |
| Демо-VPS | `deploy.ps1` генерирует при отсутствии и сохраняет в постоянном `.env` |
| Integration-тесты | Фиксированный `11111111-1111-1111-1111-111111111111` |
| Локальная разработка | Тот же GUID из appsettings.Development/user-secrets |

Тестовый GUID не должен попадать в реальные деплои. `Guid.Empty` запрещён везде. При восстановлении БД в `.env` возвращается её прежний ID; новая БД с другим ID — новая установка и новая лицензия.

**Стабильный `Imm.Id`.** `POST /api/imm` (Manager/Admin) получает необязательное `CreateImmRequestDto.Id: Guid?`:

- `null`/нет поля — серверная автогенерация; явный непустой GUID — сохраняется ровно он; 201 возвращает фактический ID;
- `Guid.Empty` или неразбираемый текст — 400;
- ID, занятый любой строкой `Imms` (включая архивную), — 409 `immIdConflict` (предварительная проверка);
- при гонке только `PostgresException` `23505` с `ConstraintName = PK_Imms` → 409 `immIdConflict`; `IX_Imms_InventoryNumber` → 409 `inventoryNumberConflict`; прочие `23505` на эти коды не отображаются.

`PUT /api/imm/{id}` PK не меняет, архивирование ID не освобождает. Миграция не нужна.

**ConnectorLicenses** (строка на `ConnectorType`): `ConnectorType` (PK, `usr-modbus`), `Token` (`text`, исходный compact JWT; предел — лимит загрузки 64 КиБ), `UploadedAtUtc`, `UploadedById`. Строка создаётся при первом подтверждении (до этого `Missing`). Claims не дублируются, истории нет. `Valid`/`Blocked` вычисляется из JWT и серверного времени при каждом чтении.

**Mutex подтверждений** — `SELECT ... FROM InstallationSettings WHERE Id = 1 FOR UPDATE` в начале транзакции; все записи `ConnectorLicenses` через API используют его. Работает и при первой загрузке без строки лицензии; достаточно `READ COMMITTED`. Порядок — 8.3.

### 8.2. `GET /api/settings/licensing`

**Доступ:** `ManagerOrAdmin`. Возвращает:

- `InstallationId`;
- claims без полного JWT, если подпись проверена (включая истёкшую);
- `state` (`Valid`/`Blocked`), `reason` (`null`/`Missing`/`Invalid`/`Expired`);
- `configuredImmCount` — активные ТПА `usr-modbus`;
- `licensedImmIds` и `maxImms` — если подпись проверена;
- `unlicensedImms` (ID и имена активных вне списка) и `unlicensedImmCount`;
- `inactiveLicensedImmIds` — подписанные ID без активного подходящего ТПА (лицензию не инвалидируют);
- `expiringSoon`, `daysRemaining`.

**Формула срока** (общая для settings, preview и warning): для `Valid` `remaining = exp - now > 0`, `daysRemaining = ceil(remaining.TotalDays)`, `expiringSoon = remaining <= TimeSpan.FromDays(14)` — фиксированные 14×24 ч, не настройка, без tzdb и часов браузера. Для не-`Valid` — `false`/`null`. Settings считает это независимо от числа активных ТПА.

### 8.3. Двухэтапная загрузка

Оба endpoint'а — `ManagerOrAdmin`, multipart до **64 КиБ**, результат клиента не доверяется. **Нормализация** одинакова: удаляются начальный UTF-8 BOM и ведущие/завершающие whitespace (`Trim()`), внутреннее содержимое не меняется; SHA-256 считается от нормализованной строки. Серверной сессии предпросмотра нет: браузер держит `File` в памяти и отправляет повторно.

**`POST /api/settings/licensing/usr-modbus/preview`** — ничего не пишет в БД:

- полная проверка (5.1, установка, тип); `status`: `Valid` (проверка + `now < exp`), `Expired` (подлинная, `now >= exp`), `Invalid` (прочее);
- `expiringSoon`/`daysRemaining` по формуле 8.2; короткий остаток подтверждению не мешает;
- claims только для подлинной подписи;
- отличия от текущей: заказчик, `jti`, `expires_on`, `time_zone`, добавленные/удалённые `licensedImmIds`, признаки сокращения срока и состава;
- `candidateTokenSha256`, `baseTokenSha256` (или `null`);
- `configuredImmCount`, `unlicensedImms`/`unlicensedImmCount` и `inactiveLicensedImmIds` для кандидата; новые ID без ТПА — «ожидают конфигурации»;
- нет файла/превышен размер — 400; `Invalid`/`Expired` — 200 с причиной.

**`PUT /api/settings/licensing/usr-modbus`** — файл + `candidateTokenSha256` + `baseTokenSha256`:

1. Проверить файл, нормализовать, сравнить хеш с `candidateTokenSha256`; несовпадение — 409 `licensePreviewMismatch`. (Хеш защищает от подмены файла на клиенте, а не подлинность: её даёт шаг 4.)
2. Начать транзакцию, взять mutex (8.1).
3. Прочитать `ConnectorLicenses`, сравнить фактический base-хеш (или `null`) с ожидаемым; несовпадение — 409 и rollback.
4. Полностью проверить кандидата, включая `now < exp` на момент после ожидания блокировки; невалидный/истёкший — 400 и rollback.
5. INSERT при отсутствии строки и `base = null`, иначе UPDATE прочитанной строки (`Token`, `UploadedAtUtc`, `UploadedById`).
6. Commit; ответ — DTO 8.2.

Вторая параллельная транзакция после ожидания видит новое состояние и получает 409 до записи; гонка первых загрузок не даёт 500. Неожиданный `23505` → rollback и 409 `licensePreviewMismatch`; `ON CONFLICT DO UPDATE` запрещён. Отмена предпросмотра — только на клиенте; DELETE нет.

### 8.4. Служебный MQTT bootstrap

Topic: `control/connectors/usr-modbus/bootstrap/request` (публикует коннектор), `control/connectors/usr-modbus/bootstrap/response` (публикует Control).

```json
{ "requestId": "guid" }
```

```json
{
  "requestId": "guid",
  "installationId": "guid",
  "token": "compact-jwt-or-null",
  "machines": [ { "immId": "guid", "immName": "string", "connectorAlias": "string-or-null" } ]
}
```

- `machines` — все активные ТПА `usr-modbus`; без лицензии `token: null`, описания не скрываются; рассчитанного разрешения в ответе нет.
- Snapshot не транзакционен: смешанное состояние (новая лицензия / изменение ТПА между чтениями) допустимо и сходится на следующем цикле.
- QoS 1, `retained=false`; повторная доставка request идемпотентна.
- Каждый цикл — новый случайный `requestId`; разбор, авторитетность и fallback — 6.1.1; alias — 7.4; timeout — 6.1.
- Один брокер — одна установка; порт по умолчанию не публикуется (раздел 1); прикладной аутентификации нет — `requestId` даёт корреляцию, не подлинность. Прежний `X-Api-Key` не переносится. Broker credentials/ACL необязательны.

JWS защищает условия лицензии даже при подделке ответа; `machines` подписью не защищены. Клиент с доступом к брокеру может скрыть/исказить кандидатов, вернуть `token: null` или старый действующий JWT и закешировать это, но не может добавить ID вне списка, продлить `exp` или читать вне `ConfigDir`.

### 8.5. Warning API

`GET /api/dashboard/license-warning` — Admin, Manager, Adjuster, Observer, Operator; `null` либо warning DTO. Для Operator это осознанно дополнительный разрешённый endpoint к уже открытым ему dashboard-endpoint'ам (включая `imm-card` и `task-results`; CLAUDE.md, 13.2); settings/licensing API Operator недоступны. ShiftLead endpoint недоступен.

Активный набор `A` — `Imm.IsActive = true` с `Template.ConnectorType = usr-modbus`; `configuredImmCount = |A|`. Локальный `machines.json`, engine и применённый коннектором snapshot не учитываются. `U` — ID из `A` вне подписанного списка (только для подлинной подписи); `unlicensedImmCount = |U|`.

| `configuredImmCount` | Сохранённая лицензия | Результат |
| --- | --- | --- |
| `0` | Любая | `null` |
| `> 0` | Нет JWT | Critical `Missing` |
| `> 0` | Невалидна, чужая установка/тип | Critical `Invalid` |
| `> 0` | Подлинная, `now >= exp` | Critical `Expired` |
| `> 0` | Действующая, `unlicensedImmCount > 0` | Warning `UnlicensedImms` (+ `expiringSoon`/`daysRemaining`, если применимо) |
| `> 0` | Действующая, все в списке, `remaining <= 14 дней` | Warning `ExpiringSoon` |
| `> 0` | Действующая, все в списке, `remaining > 14 дней` | `null` |

Приоритет: причина `Blocked` → `UnlicensedImms` → `ExpiringSoon`. При `Blocked` с подлинной подписью `unlicensedImmCount` возвращается как дополнительный признак. `UnlicensedImms` остаётся Warning и при `U = A`. На границе `remaining = 14×24 ч` — уже `ExpiringSoon`; `daysRemaining` в диапазоне 1…14; при `now = exp` — `Expired`. Архивные/неизвестные ID в списке баннер не создают (видны в settings).

**DTO** (без готового текста): `severity`, `reason`, `expiresOn`/`timeZone`/`maxImms` (если claims известны, иначе `null`), `configuredImmCount`, `unlicensedImmCount` (или `null`), `expiringSoon`, `daysRemaining`. JWT, `InstallationId`, полный список ID и автор загрузки не включаются; полный `U` — только settings.

Warning описывает только сохранённую лицензию и конфигурацию Control и не подтверждает доставку, запуск engine или фактический polling. Scheduler нет: пересчёт на каждый GET, frontend опрашивает раз в 60 с. **`Source=file`:** Control не знает локальные JWT и `machines.json`; без загруженной копии JWT возможен Critical `Missing` при работающем коннекторе, а `unlicensedImmCount` — не число остановленных engine.

## 9. UI

### 9.1. Настройки

В `SettingsView` секция **«Лицензии коннекторов»** (Manager/Admin, доступна и при `configuredImmCount = 0`):

- `InstallationId` с копированием; выбор `.jwt` и предпросмотр;
- заказчик, `jti`, полный `licensedImmIds`, число лицензированных и настроенных ТПА;
- активные ТПА вне списка и подписанные ID без активного ТПА;
- «действует по дату включительно» в исходной IANA-зоне и отдельно `exp`;
- `state`/`reason`; при `expiringSoon` — пометка у даты без счётчика дней.

**Панель предпросмотра:** имя выбранного файла (полный путь браузер не отдаёт) и «Выбрать другой»; статус и причина; старые/новые заказчик, `jti`, дата, зона; добавленные/удалённые `ImmId` с именами известных ТПА; индикаторы сокращения состава и срока; предупреждение о коротком остатке без счётчика; ТПА, остающиеся без лицензии, и ID, ожидающие конфигурации; подтверждение (только `Valid`) и отмена. При 409 — сообщение об изменении файла/лицензии и требование нового предпросмотра.

Календарная дата — в зоне лицензии; `exp` и прочие моменты — в поясе браузера. Frontend не пересчитывает `exp` и не зависит от tzdb браузера.

### 9.2. Баннеры

Компонент только в `DefaultLayout`, опрос каждые 60 с; `MobileLayout` и `ShiftLeadLayout` не рендерят и не опрашивают. Всё определяет DTO 8.5, frontend JWT не интерпретирует и порог не считает:

- `null` — баннера нет;
- `Missing`/`Invalid` — «Не обнаружены действующие лицензии»; `Expired` — «Срок действия лицензии истёк» с датой;
- `ExpiringSoon` — `expiresOn` и `daysRemaining`;
- `UnlicensedImms` — число активных ТПА вне списка; при `U = A` — отдельный текст «Лицензия не распространяется на подключённые ТПА», без утверждения об истечении/невалидности; при `expiringSoon` дополнительно дата и дни;
- фон всегда жёлтый: это предупреждение, а не ошибка, `severity` на вид не влияет;
- ссылка «Открыть настройки лицензий» — только Manager/Admin; остальным ролям — «Сообщите администратору»;
- ошибка API не блокирует layout и не создаёт ложного сообщения.

Тексты короткие, для обычного пользователя: без технических оговорок о конфигурации Control и `Source=file` (решение по итогам ручного теста 2026-12-26). Ограничения проекции описаны в 8.5.

### 9.3. Создание ТПА со стабильным ID

В форме «Новый ТПА» — необязательное поле **«ID ТПА»** в расширенных/технических настройках: пусто — автогенерация (`id` опускается или `null`); можно вставить GUID из списка интегратора. При редактировании ID read-only. Ошибки: 400 — неверный GUID; 409 `immIdConflict` — «ТПА с таким ID уже существует» (включая архивный); 409 `inventoryNumberConflict` — занятый инвентарный номер. Кнопка генерации GUID необязательна.

## 10. Ошибки и модель угроз

### 10.1. Сводка эксплуатационных ситуаций

| Ситуация | Поведение | Правило |
| --- | --- | --- |
| Control не отвечает / публикация request зависла | Кеш до `exp`, новый `requestId` на следующем цикле | 6.1, 6.1.1 |
| Нет первого ответа и кеша | Опросов нет, trial нет | 6.1.1 |
| Авторитетный запрещающий ответ (`null`, плохой/чужой/истёкший JWT, чужой `installationId`) | `Blocked`, кеш заменён, после restart не воскресает | 6.1.1 |
| Поздний/чужой/retained ответ, ошибка десериализации | Отброшен, кеш без изменений | 6.1.1 |
| Повреждённый кеш при запуске | `Blocked` до нового авторитетного ответа | 6.1.1 |
| Ошибка записи кеша | Работа по snapshot в памяти, лог, повтор записи; после restart до записи — прежний snapshot | 6.1.1, 10.3 |
| `INSTALLATION_ID` отсутствует/не совпадает с БД | Runner падает, API не стартует; вернуть исходный ID | 8.1 |
| Явный `Imm.Id` или инвентарный номер занят | 409 `immIdConflict` / `inventoryNumberConflict` | 8.1 |
| Файлы `Source=file` отсутствуют/невалидны | Изоляция по уровню | 7.2, 7.3 |
| Неверный alias / проблемный `<alias>.json` / `pollIntervalMs` вне диапазона | Пауза одного ТПА | 6.6, 7.4 |
| ТПА архивирован только в Control при `Source=file` | Опрос продолжается до удаления строки | 7.3 |
| Новый `kid` только в одном приложении; старый ключ удалён | Отказ на необновлённой стороне; старый JWT `Invalid` | 5.2 |
| Блокировка до / во время tick | Tick не начинается без FSM-событий / завершается с не более чем одной публикацией | 6.4 |
| Broker медленный/недоступен | Публикация теряется по `PublishTimeout`, без ретраев | 6.4 |
| Запрет опроса, restart | FSM в `S6_Stopped` / новый FSM, `ImmCycle` остаётся открытым, обычный `Offline` | 6.4, 6.5 |
| Изменены MQTT/`Source`/cache path/пути к файлам на ходу | Не применяется до restart | 6.6 |
| Порог 14 дней / наступил `exp` | Только Warning / Critical `Expired`; коннектор останавливается сам | 8.5, 6.4 |
| Нет активных USR-Modbus | Warning `null`, settings работает | 8.5 |
| Разные tzdb; DST в полночь | Не влияет; правила CLI | 5.1 |
| Разные часы Control и коннектора | Каждый по своим; возможно небольшое расхождение | — |
| Перевод часов назад | Не блокируется (ломает и телеметрию) | 2.2 |

### 10.2. Что защищается

- Изменение срока, `licensed_imm_ids`, установки или типа без приватного ключа; самостоятельный выпуск лицензии.
- Подмена набора ключей через JWT, MQTT, файлы, `.env` или hot reload.
- Расширение набора разных ТПА копированием JWT в несколько процессов.
- Разрешение из отсутствующего, невалидного или истёкшего JWT; использование JWT другой установки с согласованным envelope.
- Создание разрешения подделкой MQTT-ответа.
- Сохранение невалидной/истёкшей лицензии через API; подтверждение не того файла или по устаревшему сравнению.

### 10.3. Осознанные ограничения

- Модифицированный Control или клиент брокера может остановить/исказить сбор и испортить кеш, но не расширить подписанные права (8.4).
- Телеметрия тоже без аутентификации издателей, поэтому изолированный ACL для bootstrap не вводится. Публикация порта брокера заказчиком лицензионные права не расширяет; защита брокера в этом случае — его ответственность.
- Уникальность alias в bootstrap и пригодность имени для ОС — ответственность интегратора (7.4).
- Сброс кеша останавливает `Source=control` до ответа Control, но trial не создаёт.
- Если запись кеша не удалась и процесс перезапустился до успешной записи, прежний snapshot (возможно, разрешающий) применяется до первого авторитетного ответа; durable tombstone не вводится (6.1.1).
- Модификация кода коннектора (замена ключей, отключение проверки) обходит защиту — принимается.
- Обновления выполняет только интегратор; временная работа старого коннектора через REST `/machines` во время rollout — не обход.
- Клонирование установки вместе с `INSTALLATION_ID` неотличимо от исходной (нет аппаратной привязки).
- Список ограничивает логические `ImmId`, не устройства; параллельный опрос одного ID исключается инвариантом одного USR-Host.
- Мгновенного отзыва нет; разные действующие JWT с разными списками друг друга не ограничивают.

## 11. Тестовая стратегия и критерии приёмки

### 11.1. Автоматические тесты

Каждая группа проверяет все правила указанных разделов, включая границы и негативные случаи; ниже — обязательные акценты сверх имён тестов из раздела 3.

**CLI и криптография (xUnit) — 5:** roundtrip; tampering каждого критического claim; `alg=none`, чужой алгоритм/ключ, неизвестный `kid`; валидность встроенного набора (уникальные `Kid`, ES256, SPKI P-256) в обоих приложениях; ротация (оба `kid` при совместном доверии, `Invalid` после удаления старого, невозможность подмены набора через JWT/MQTT/`.env`/файлы); формат и обязательность claims; срок без допуска библиотеки (`ClockSkew = 0`, `ValidateLifetime = false`, истёкший — `Expired`, а не исключение проверки); `iat` в будущем не даёт `Invalid`; `licensed_imm_ids` из одного элемента остаётся массивом, строка вместо массива — `Invalid`; дробный `exp` — `Invalid`; DST (обычная, ambiguous, invalid полночь); CLI отклоняет неизвестную зону, validators принимают любую непустую; результат не зависит от tzdb и определяется только `exp`, даже при несогласованных `expires_on`/`time_zone`; отсутствие приватного ключа в артефактах.

**USR-Modbus (xUnit, управляемый `TimeProvider`, fakes):**

- *Политика — 6.2–6.3:* `now < exp` / `now = exp` перед каждым `PollOnce`; отсутствующий/невалидный/чужой/истёкший JWT; тройная сверка ID установки (envelope, JWT, кеш), ожидаемый ID не берётся из данных и не hot-reload; нет trial после restart/удаления состояния; отбор только по списку, независимо от порядка; два процесса не расширяют объединение.
- *Bootstrap — 6.1, 6.1.1, 8.4:* корреляция, поздние/повторные/retained ответы; `BootstrapTimeout` отменяет зависший `PublishAsync` (fake получает token, `WaitAsync` без отмены не засчитывается), следующий цикл восстанавливает обмен; разбор: повреждённый JSON, отсутствующее обязательное поле (включая `token`, отличая его от `token: null`) и неверный тип — envelope failure без изменения snapshot; `immId` в `machines` — невалидный GUID, `Guid.Empty`, дубликат после нормализации (разный регистр) — envelope failure; unknown fields игнорируются и не кешируются; `NullToken_IsAuthoritativeBlockedSnapshot`, `InvalidJwt_IsAuthoritativeBlockedSnapshot`.
- *Кеш — 6.1.1:* `BlockedSnapshot_RemainsBlockedAfterRestart`, `BlockedSnapshot_DoesNotResurrectPreviousJwtAfterRestart`; истёкший кеш запрещает; `schemaVersion`/повреждение/неполнота; `savedAtUtc` не продлевает; атомарная замена без инвалидации, игнор временных файлов; snapshot применяется в памяти до записи; ошибка записи/rename не блокирует (разрешающий snapshot работает, запрещающий блокирует), логируется и повторяется на следующем цикле, fallback при transport failure берёт snapshot из памяти; restart до успешной записи стартует по прежнему файлу.
- *Барьер и публикация — 6.4:* запрещённый tick не трогает reader/`ReadBlock`, не создаёт `Disconnected`/`StateUpdated`/телеметрию и вызывает `Stop()` (повторно — идемпотентно); первый разрешённый tick выходит в `S0_Start` и обрабатывает снимок в том же tick; `ConfigurationReady = false` запрещает tick при действующей лицензии; делегаты без I/O, состояние обновляется только на согласовании; блокировка между `ReadBlock` завершает tick; не более одной awaitable-публикации без fire-and-forget и параллельности (FSM без состояния и `Offline` — без публикации); `PublishTimeout` = текущий `PollIntervalMs` по `TimeProvider`; таймаут без очереди/ретраев; схлопывание `PeriodicTimer`; drain не отменяется polling token.
- *Engine и FSM — 6.5:* каждая строка таблицы событий 6.5; при `Blocked` (включая истёкший JWT с другим списком) engine не удаляются из-за лицензии, при следующем `Valid` набор пересчитывается; restart в `Blocked` не создаёт engine; `[]` при одновременном `Blocked`; переход в `S6_Stopped` из `S2_Confirmed` без пересоздания engine/reader и без публикаций, после возобновления с `MoldOpened = true` старый `lastCycle` не публикуется; длинный цикл при непрерывных опросах не сбрасывается; открытый `ImmCycle` не закрывается искусственно. Сами переходы `S6_Stopped` покрывает CONN-05.
- *Hot reload — 6.6:* перечитывается только содержимое файлов из whitelist; изменения MQTT/`Source`/cache path и путей `LicenseFilePath`/`machines.json`/`ConfigDir` не применяются до restart и не вызывают reconnect; reconnect использует старые параметры; первое согласование сразу при старте, без ожидания периода; переход со старых настроек 6.6 — отсутствующий `Connector__Source`, `api`, оставшиеся `SourcePath`/`ApiKey` завершают процесс с ошибкой; обязательность `Connector__Source`/`Connector__InstallationId`, необязательность credentials/TLS и bootstrap-настроек в `Source=file`; `pollIntervalMs`: default 500, `50`, `899999` валидны, `49`, `0`, отрицательные, `900000`+ изолируют ТПА без падения.
- *Файлы и alias — 7.2–7.4:* каждое нарушение схемы 7.2 отклоняет весь файл с JSON path; дубликаты `immId`/`connectorAlias`; таблица `[]`/missing/invalid; нелицензированная строка и отсутствующий ID — не ошибка схемы; `machines.json` игнорируется в `Source=control`; архивирование в Control не влияет на `Source=file`, удаление строки — влияет; regex и запрет traversal/абсолютных путей/разделителей до файлового API; path containment и `Ordinal`-имя на Windows; bootstrap `null` и неверный alias — изоляция, кеширование и повтор после restart.
- Отсутствие heartbeat/license-status и неизменность контракта телеметрии.

**Control (xUnit + PostgreSQL/MQTT integration):**

- *Runner — 8.1:* создание на пустой и существующей БД, идемпотентность, отказ при отсутствии/`Guid.Empty`/несовпадении без перезаписи; тестовый GUID принимается; API не меняет ID.
- *Ключи — 5.2:* только встроенный набор; поведение preview/PUT при ротации.
- *`Imm.Id` — 8.1:* все ветки, включая гонку по `PK_Imms` и отдельный `inventoryNumberConflict`, без 500.
- *Preview/PUT — 8.2–8.3:* статусы, claims, отличия без изменения БД; одинаковая нормализация BOM/whitespace; срок только по `exp`; `maxImms`, `unlicensedImms`, `inactiveLicensedImmIds`; `ConcurrentReplacement_SameBase_OnlyOneSucceedsOther409`, `ConcurrentFirstUpload_NullBase_OnlyOneInsertOther409`; появление строки при `base = null`; истечение во время ожидания mutex; 409 и освобождение блокировки; позднее подключение с исходными ID.
- *Bootstrap — 8.4:* содержимое ответа, `token: null`, идемпотентность, QoS/retained на реальном брокере без аутентификации; end-to-end `null`/небезопасный alias; поддельный ответ не расширяет права.
- *Warning — 8.5:* каждая строка матрицы; `ExpiringSoon_AtExactly14Days_ReturnsWarning`; `daysRemaining` (14 → 14, < 24 ч → 1); `NoActiveUsrModbus_ReturnsNull` для всех состояний; архивирование/реактивация; частичный и полный `UnlicensedImms`; совмещение с `ExpiringSoon`; недоверенные claims не используются; Control-only поведение `Source=file`; роли и лимит размера на каждом endpoint.
- Доступность данных при `Blocked`; приём телеметрии стороннего коннектора без JWT.

**Frontend (Vitest) — 9:** форма ТПА (пустой ID, GUID без изменений, read-only при редактировании, три разных сообщения об ошибках); секция настроек и предпросмотр (список, отличия, нелицензированные и ожидающие ID, подтверждение только `Valid`, повтор после 409, короткий остаток без счётчика, дата в зоне лицензии и `exp` в поясе браузера); баннер по каждой строке матрицы 8.5, тексты `UnlicensedImms` (включая полный), `ExpiringSoon` без утверждения об остановке, оговорка «по конфигурации Control», отсутствие собственных расчётов, переход `ExpiringSoon → Expired` после опроса, скрытие при `null`; опрос 60 с только в `DefaultLayout`; ролевая ссылка; ошибка API не ломает layout.

Vitest и integration не запускаются параллельно: сначала Vitest до зелёного, затем integration.

### 11.2. Приёмка (release checklist)

1. Лицензия на реальный `InstallationId` и фактические `ImmId` проходит preview/confirm и доставляется коннектору по bootstrap без интернета; три ID установки совпадают.
2. `Source=file` работает без Control; whitelist 6.6 применяется без restart; локально добавленный нелицензированный ID не опрашивается.
3. Невалидный и истёкший файлы показывают причину в preview и не сохраняются; такой локальный JWT запрещает опросы.
4. Из двух ТПА опрашивается только тот, что в списке, независимо от порядка; `machines.json` в `Source=control` не влияет.
5. Два файловых процесса с одним JWT в сумме опрашивают только подмножество списка.
6. Следующий tick останавливается ровно в `exp`; поддельный ответ не создаёт разрешения; ответ «установка B + JWT B» не авторизует коннектор A и сохраняет `Blocked/Invalid` после restart.
7. После блокировки опросы прекращаются, ТПА — обычный `Offline`, приложение и история доступны.
8. Действующая замена (preview/confirm или локальный файл) применяется без restart; engine и FSM ведут себя по 6.5; состав меняется только новым JWT.
9. Admin, Manager, Observer и Operator видят предупреждение по матрице 8.5; `/mobile` и `/shift-lead` — нет.
10. Позднее подключение Control с исходными `Imm.Id` принимает выданный JWT без перевыпуска; ветки 8.1 (автогенерация, 409, неизменность PK, `inventoryNumberConflict`); повторный деплой не меняет ID, runner с другим GUID падает.
11. Установка работает без MQTT credentials/ACL; поддельный ответ не расширяет права.
12. Запрещающий авторитетный ответ после действующего кеша A сразу блокирует, заменяет кеш, A не воскресает после restart; timeout и envelope failure (включая ошибку десериализации) snapshot не меняют, unknown fields игнорируются.
13. Volume сохраняет кеш при restart/пересоздании; повреждённый кеш запрещает опросы до нового ответа; ошибка записи не останавливает работу по snapshot в памяти (6.1.1).
14. Блокировка между `ReadBlock` завершает tick не более чем с одной публикацией в пределах `PublishTimeout`, без параллельных публикаций и догоняющих tick; запрещённый tick переводит FSM в `S6_Stopped` без телеметрии; drain не отменяется polling token.
15. Продление, короткий timeout и formatting-only правка сохраняют engine и FSM; `Blocked` сохраняет engine, а FSM уходит в `S6_Stopped` и после возобновления не публикует `lastCycle` прерванного цикла (проверено в `S2_Confirmed`); семантический restart затрагивает только один `ImmId`.
16. Содержимое лицензии и машинных JSON применяется без restart; MQTT/`Source`/cache path/transport и пути к файлам — только после restart; `InstallationId` неизменяем.
17. Без активных USR-Modbus баннера нет; создание/архивирование включает/очищает его; в `Source=file` ограничения Control-only проекции и вывод ТПА удалением строки.
18. Параллельные замены с одним base и параллельные первые загрузки: один 200, один 409, одна строка, без 500; кандидат, истёкший в ожидании, не сохраняется.
19. Схема `machines.json` 7.2 (all-or-nothing), приоритет `[]` над `Blocked` в обоих режимах, пауза при missing/invalid, изоляция `<alias>.json` и `pollIntervalMs` (`50…899999`), игнор файла в `Source=control`.
20. Граница `ExpiringSoon` ровно 14×24 ч, `daysRemaining` 1…14, в `exp` — Critical `Expired`; нулевой набор подавляет баннер; совмещение с `UnlicensedImms`.
21. Bootstrap применяет к alias те же правила 7.4; `null` — ненастроенный ТПА; неверный alias изолирует один ТПА и кешируется без fallback.
22. CLI детерминированно считает `exp` по 5.1; validators используют только `exp`, результат не зависит от tzdb.
23. Ключи встроены в оба приложения и не подменяются конфигурацией; ротация по 5.2 проверена, включая отказ при обновлении одной стороны; приватного ключа в дистрибутиве нет.

## 12. Фазы реализации

Фаза 1 фиксирует контракт и тест-векторы; затем **2A и 2B независимы**. Фаза 2A дополнительно требует завершённого CONN-05 (`S6_Stopped`); фазы 1 и 2B от него не зависят. Фаза 3 зависит от обеих фаз 2; фаза 4 — только от 2B и может идти параллельно с 3.

**Правило приёмки.** Критерии 1–23 из 11.2 — итоговый release checklist, фазам целиком не назначаются. Каждая фаза получает компонентный gate (`cli`, `connector`, `file`, `control`, `bootstrap`, `warning`, `end-to-end`); смешанные критерии 19, 22 и 23 делятся по этим суффиксам. Полный checklist выполняется после всех обязательных фаз.

### Фаза 1 — Контракт, CLI и тест-векторы

- JWT, claims, `kid`, доверие к ключам (5).
- CLI: выпуск/проверка, внешний приватный ключ, экспорт SPKI, расчёт `exp` (4.1, 5.1).
- Канонические тест-векторы с ожидаемыми результатами для обоих приложений: действующий, истёкший, другая установка, tampering, `alg=none`, неизвестный `kid`, старый/новый ключ, разные `expires_on`/`time_zone` при неизменном `exp`.

**Gate `cli`:** группа «CLI и криптография» 11.1; `22-cli`, issuer/crypto-часть 23.

### Фаза 2A — Автономный `Source=file`

- `LicenseValidator`/`LicensePolicy` на тест-векторах (5, 6.2–6.3).
- Per-tick барьер с вызовом `Stop()`, awaitable-публикация, drain (6.4). **Зависит от CONN-05.**
- `PollingSupervisor`: карта engine, семантическое сравнение, `[]` (6.5).
- Startup-only и whitelist hot reload, схема `machines.json`, `AliasConfigurationLoader`, `pollIntervalMs` (6.6, 7.2–7.4); вывод ТПА удалением строки (7.3).

**Gate `connector`/`file`:** файловые части групп 11.1; критерии 2, 5; коннекторные части 7, 14, 15; `19-file`, `22-connector`, `23-connector`; файловые части 4, 6, 8, 16. Доступность Control при `Blocked` — в 2B, сквозной `Offline` — в 3.

### Фаза 2B — Управление лицензией в Control

- `InstallationSettings`, runner, `INSTALLATION_ID` по средам (8.1).
- Явный `Imm.Id` в API и форме (8.1, 9.3).
- `ConnectorLicenses`, settings API, preview/PUT с mutex (8.2–8.3).
- `LicensingService` со встроенными ключами (4.2, 5).
- UI Manager/Admin (9.1).

**Gate `control`:** runner, settings API, конкурентные подтверждения, validator, Vitest; критерии 3, 18; Control- и UI-части 7, 10; `22-control`, `23-control`; загрузочная часть 1.

### Фаза 3 — `Source=control`: bootstrap, кеш, сквозная интеграция

- `ConnectorBootstrapService`, `MqttConnectorRequestHandler` (4.2, 8.4).
- `MqttBootstrapClient` (6.1, 6.1.1).
- Alias 7.4 для bootstrap, `ConfigurationReady`, архивирование, `machines: []` (6.4–6.5, 7.1).
- `LicenseStateStore` (6.1.1).
- Отказ нового Host от REST `/machines`.
- Сквозная проверка тест-векторов, ротации и одного JWT в обоих приложениях.

**Gate `bootstrap`/`end-to-end`:** MQTT- и кеш-части 11.1; критерии 1, 11–13, 21; bootstrap-части 4, 6, 8, 15, 16; `19-bootstrap`, `23-end-to-end`; регрессия сценариев 2A. До завершения фазы обновлённый коннектор работает только в `Source=file`; затем переключается тестовый стенд, боевое переключение пилота — после всех обязательных фаз и 13.1.

### Фаза 4 — Предупреждения и ролевой UI

- Warning API с матрицей и расширением контура Operator (8.5).
- Баннер в `DefaultLayout` (9.2).

**Gate `warning`:** warning-части 11.1; критерии 9, 17, 20.

```text
CONN-05 (S6_Stopped) ───┐
                         ▼
Фаза 1 ─┬─ Фаза 2A (Source=file) ─────┐
        │                             ├─ Фаза 3 (Source=control)
        └─ Фаза 2B (Control) ─────────┤
                                      └─ Фаза 4 (warnings/UI)
```

## 13. Внедрение и документация

### 13.1. Порядок развёртывания

**`Source=control`:**

1. Сгенерировать `INSTALLATION_ID` в постоянном `.env`.
2. Запустить runner с `Installation__Id=${INSTALLATION_ID}`, проверить сохранённый ID.
3. Развернуть Control с новыми API и bootstrap-handler; убедиться, что встроенный набор содержит `kid` лицензии.
4. Выпустить, просмотреть и подтвердить лицензию.
5. Обновить USR-Modbus: `Connector__Source=control` (старые `Source=api`, `SourcePath`, `ApiKey` удалить — 6.6), `Connector__InstallationId=${INSTALLATION_ID}`, `Connector__BootstrapCachePath`, volume `/app/data`; проверить `kid`.
6. Проверить bootstrap, предупреждения, выбранный набор и работу по кешу, включая restart и запрещающий snapshot.

Control разворачивается раньше коннектора: без первого ответа и кеша сбор не начинается.

**`Source=file`:**

1. Сгенерировать `INSTALLATION_ID` и стабильные `ImmId`, сохранить список GUID; выпустить лицензию.
2. Передать `Connector__InstallationId`, настроить `LicenseFilePath`, `machines.json`, `ConfigDir`, MQTT.
3. Атомарно разместить JWT и запустить коннектор.
4. При подключении Control — инициализировать его тем же ID и создать ТПА с исходными `Imm.Id` (без автогенерации; при дубликате остановиться и разобраться).
5. Подтвердить тот же JWT в Control для корректных предупреждений.

**Общее.** Действующая лицензия должна быть доступна до запуска обновлённого коннектора (grace нет). `.env` входит в резервную копию, обновления не перегенерируют `INSTALLATION_ID`. Ротация ключей — по 5.2. Откат после внедрения не поддерживается; rollout ведёт только интегратор; REST `/machines` временно обслуживает старые коннекторы на период rollout, но не является rollback-каналом: «старый Control + новый коннектор `Source=control`» неработоспособна.

### 13.2. Документы при реализации

- **ADR** об offline JWS-лицензировании USR-Modbus: решения разделов 5–8 — встроенные ключи и ротация, авторитетный `exp`, независимый ожидаемый `InstallationId`, `licensed_imm_ids`, явный `Imm.Id`, доверенная среда MQTT, авторитетный snapshot и разбор ответа, кеш и его ограничения, per-tick барьер и awaitable-публикация, жизненный цикл engine и использование `S6_Stopped` (само состояние документирует CONN-05), hot reload, alias, mutex подтверждений, отсутствие grace.
- **CLAUDE.md:** инвариант неограниченного Control, правила USR-Modbus, дополнительный разрешённый Operator endpoint `GET /api/dashboard/license-warning`.
- **Руководство администратора:** создание ТПА с явным ID и конфликты (8.1, 9.3), установка лицензии и предпросмотр (8.3, 9.1), предупреждения и их ограничения (8.5, 9.2).
- **Руководство интегратора:** `INSTALLATION_ID` и mappings (8.1), режимы и файлы (7), alias (7.4), hot reload и startup-only (6.6), вывод ТПА в `Source=file` (7.3), rollout и ротация (5.2, 13.1), восстановление с прежним ID.
- **Руководство поставщика:** выпуск и расчёт `exp` (5.1), полный состав списка и перевыпуск, ротация ключей (5.2).
- **`ARCHITECTURE.md`/`CONFIGURATION.md` коннектора:** разделы 4.3, 6, 7 и служебные topic 8.4.
- Документация служебных MQTT request/response; контракт телеметрии не меняется, heartbeat/license-status не добавляются.
