-- ============================================================
-- Control — данные публичного демо (controldemo.ru), BL-51
-- Период   : история от p_start (08:00 МСК, 30 заводских суток назад) до t0 = момента загрузки.
--            После t0 — только плановые задания (Planned/Issued с началом после t0) и сроки заказов.
-- Состав   : 2 шаблона, 6 ТПА, 13 материалов (1 в архиве), 8 типов изделий (1 в архиве) с изделиями и
--            рецептами, 10 ПФ (1 в архиве), график 2 × 12 ч, две постоянные бригады (старший, наладчик,
--            3 литейщика), заказы, задания на 30 суток назад и вперёд, циклы, простои, телеметрия.
-- Логины   : только демо-аккаунты API (admin / manager / adjuster / shiftlead / emulator). Сид их не
--            создаёт, а ищет manager, adjuster, shiftlead по UserName. Сотрудники сида — без логина.
-- Бригады  : бригада shiftlead (демо shiftlead + демо adjuster + Л-011…013) закреплена за позицией
--            смены, которая последней завершилась к t0; вторая (С-001 + Н-002 + Л-021…023) — за другой.
-- Порядок  : сид → утилита Control.DemoTools (план смен, литейщики, сменные рапорты) → API.
--            Сид пишет ShiftDefaultLeads, но не ShiftPlanDays/Items, назначения литейщиков и рапорты.
-- Находки  : что показывают по сценарию продажника (BL-56), проверяет check_seed.sql:
--            сквозной заказ З-100 (колпачок, ТПА-02), замена материала в текущем задании ТПА-03, вчерашний
--            простой 100 мин «Ожидание сырья» на ТПА-04, ТПА-06 загружен на 40–47 %, ПФ-201 — остаток ресурса
--            8 %, ПФ-209 — подходит ТО-1. Обе ПФ на момент t0 не работают: иначе числа уплыли бы за сутки.
-- Запуск   : свежая БД после первого старта API (миграции + демо-аккаунты), API остановлен — reset-db.sh:
--   docker exec -i wtctrl-demo-postgres psql -U postgres -d ControlDb -v ON_ERROR_STOP=1 -q < seed_demo.sql
-- Параметры: _cfg ниже — days (история, сутки), ppc (точек телеметрии на датчик на цикл, 1..6).
--            Время загрузки и размер БД печатает deploy/demo/test-seed.ps1.
-- ============================================================
SET synchronous_commit = off;

CREATE TEMP TABLE _cfg AS
SELECT t0, p_start, days, ppc,
       -- Позиция бригады shiftlead — смена, которая последней завершилась к t0 (1 — день 08–20, 2 — ночь)
       CASE WHEN loc::time >= time '08:00' AND loc::time < time '20:00' THEN 2 ELSE 1 END AS pos_a,
       -- Начало ближайшей смены бригады shiftlead = конец текущей смены второй бригады
       (date_trunc('day', loc) + CASE WHEN loc::time < time '08:00' THEN interval '8 hours'
                                      WHEN loc::time < time '20:00' THEN interval '20 hours'
                                      ELSE interval '32 hours' END) AT TIME ZONE 'Europe/Moscow' AS next_a,
       -- Намеренный конфликт ПФ (ADR-0022): через 6 суток, 09:00 МСК
       (date_trunc('day', loc) + interval '6 days 9 hours') AT TIME ZONE 'Europe/Moscow' AS conflict_at,
       -- Вчерашние сутки завода: в них длинный простой ТПА-04 для «Картины рабочего дня»
       (date_trunc('day', loc) - interval '1 day') AT TIME ZONE 'Europe/Moscow' AS yday_a,
       date_trunc('day', loc) AT TIME ZONE 'Europe/Moscow' AS yday_b
FROM (SELECT t0, t0 AT TIME ZONE 'Europe/Moscow' AS loc, days, ppc,
             (date_trunc('day', t0 AT TIME ZONE 'Europe/Moscow') - days * interval '1 day' + interval '8 hours')
               AT TIME ZONE 'Europe/Moscow' AS p_start
      FROM (SELECT date_trunc('minute', now()) AS t0, 30 AS days, 6 AS ppc) s0) s;

DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM "Imms") OR EXISTS (SELECT 1 FROM "ShiftTasks") THEN
    RAISE EXCEPTION 'БД не пустая — сид грузится только в свежую БД (reset-db.sh)';
  END IF;
  IF (SELECT count(*) FROM "Users" WHERE "UserName" IN ('manager', 'adjuster', 'shiftlead') AND "IsActive") <> 3 THEN
    RAISE EXCEPTION 'Нет демо-аккаунтов manager/adjuster/shiftlead — сначала запустите API с DemoMode=true';
  END IF;
END $$;

-- ============================================================
-- Справочники
-- ============================================================
INSERT INTO "Templates" ("Id","Name","Manufacturer","Model","Version","Author","JsonConfig","IsActive","CreatedAt","UpdatedAt")
SELECT v.id::uuid, v.name, v.maker, v.model, '1.0', 'Control',
       -- Сигналы — как у коннектора USR-Modbus (роли MoldClosed/Injection/MoldOpened/InjectionPosition,
       -- сырые мВ, scale 1.0); подушка (Cushion) приходит не датчиком, а в блоке цикла — ImmCycles.Cushion
       '{"device_timeout_seconds":30,"sensors":['
       || '{"name":"Смыкание формы","field":"MoldClosed","type":"boolean"},'
       || '{"name":"Впрыск","field":"Injection","type":"boolean"},'
       || '{"name":"Раскрытие формы","field":"MoldOpened","type":"boolean"},'
       || '{"name":"Положение шнека, мВ","field":"InjectionPosition","type":"float","threshold":0.5},'
       || '{"name":"Положение платформы, мВ","field":"MoldPosition","type":"float","threshold":0.5}]}',
       true, c.t0 - interval '90 days', c.t0 - interval '90 days'
FROM _cfg c,
     (VALUES ('a3000000-0000-0000-0000-000000000001','Haitian Mars III','Haitian','MA III'),
             ('a3000000-0000-0000-0000-000000000002','KraussMaffei CX','KraussMaffei','CX')) v(id, name, maker, model);

-- kind: run — выпуск на t0 (начат в прошлых сменах), setup — наладка, free — свободен, очередь Issued
CREATE TEMP TABLE _imm AS
SELECT n, ('b3000000-0000-0000-0000-0000000000' || lpad(n::text, 2, '0'))::uuid AS id,
       name, tpl, kind, cur_mold, p_short, p_alarm
FROM (VALUES
  (1, 'ТПА-01 Haitian MA1600',      1, 'run',   2,    0.80, 0.97),
  (2, 'ТПА-02 Haitian MA1600',      1, 'run',   3,    0.55, 0.88),
  (3, 'ТПА-03 Haitian MA2500',      1, 'run',   5,    0.75, 0.95),
  (4, 'ТПА-04 KraussMaffei CX 200', 2, 'run',   7,    0.75, 0.95),
  (5, 'ТПА-05 KraussMaffei CX 300', 2, 'setup', 8,    0.75, 0.95),
  (6, 'ТПА-06 Haitian MA1200',      1, 'free',  NULL, 0.80, 0.96)) v(n, name, tpl, kind, cur_mold, p_short, p_alarm);

INSERT INTO "Imms" ("Id","Name","InventoryNumber","TemplateId","IsActive","CommissioningDate","CreatedAt")
SELECT i.id, i.name, 'ИН-' || lpad(i.n::text, 3, '0'),
       ('a3000000-0000-0000-0000-00000000000' || i.tpl)::uuid, true,
       timestamptz '2018-03-01 00:00+00' + i.n * interval '150 days', c.t0 - interval '90 days'
FROM _imm i, _cfg c;

-- Материалы (ADR-0023): пластики и красители; ПП-21030 в архиве (на него ссылается рецепт архивного изделия)
INSERT INTO "Materials" ("Id","Type","Article","Name","Manufacturer","ColorName","ColorCode","IsActive","CreatedAt")
SELECT gen_random_uuid(), v.type, v.art, v.name, v.maker, v.color, v.code, v.active, c.t0 - interval '90 days'
FROM _cfg c,
     (VALUES (0,'ПП-01030','ПП 01030 (гомополимер)', 'ПолимерСнаб', NULL,      NULL,       true),
             (0,'ПП-Н030', 'ПП Н030 (гомополимер)',  'ПолимерСнаб', NULL,      NULL,       true),
             (0,'ПЭНД-273','ПЭНД 273-83',             'ПолимерСнаб', NULL,      NULL,       true),
             (0,'ПЭВД-158','ПЭВД 15803-020',          'ПолимерСнаб', NULL,      NULL,       true),
             (0,'АБС-2020','АБС 2020-30',             'Пласт-Импорт',NULL,      NULL,       true),
             (0,'ПС-0508', 'ПС УПМ-0508',             'Пласт-Импорт',NULL,      NULL,       true),
             (0,'ПА6-210', 'ПА 6-210/310',            'Пласт-Импорт',NULL,      NULL,       true),
             (0,'ПП-21030','ПП 21030 (сополимер)',    'ПолимерСнаб', NULL,      NULL,       false),
             (1,'КК-БЕЛ',  'Суперконцентрат белый',   'Колор-Мастер','Белый',   'RAL 9010', true),
             (1,'КК-ЧЕР',  'Суперконцентрат чёрный',  'Колор-Мастер','Чёрный',  'RAL 9005', true),
             (1,'КК-КРС',  'Суперконцентрат красный', 'Колор-Мастер','Красный', 'RAL 3020', true),
             (1,'КК-СИН',  'Суперконцентрат синий',   'Колор-Мастер','Синий',   'RAL 5005', true),
             (1,'КК-СЕР',  'Суперконцентрат серый',   'Колор-Мастер','Серый',   'RAL 7035', true))
       v(type, art, name, maker, color, code, active);

-- Типы изделий: заказчик (PZP-23) и тарная единица (PZP-29) у всех; тип 8 в архиве
INSERT INTO "ProductTypes" ("Id","Article","Name","Company","PackagingUnit","IsActive","CreatedAt")
SELECT ('e3000000-0000-0000-0000-0000000000' || lpad(v.n::text, 2, '0'))::uuid, v.art, v.name, v.company, v.pu,
       v.n <> 8, c.t0 - interval '90 days'
FROM _cfg c,
     (VALUES (1,'КР28','Крышка флип-топ 28 мм','ООО «Аква-Ресурс»',      500),
             (2,'КП38','Колпачок 38 мм',       'АО «Молочный двор»',     1000),
             (3,'КФ01','Корпус фильтра',       'ООО «ЭкоФильтр»',          40),
             (4,'РВ05','Ручка ведра',          'ООО «Тара-Сервис»',       200),
             (5,'ВД05','Ведро 5 л',            'ООО «Тара-Сервис»',        20),
             (6,'КВ05','Крышка ведра 5 л',     'ООО «Тара-Сервис»',        50),
             (7,'ВТ20','Втулка d20',           'ООО «Мебель-Комплект»',  2000),
             (8,'ШБ08','Шайба 8 мм',           'ООО «Крепёж-Снаб»',      5000)) v(n, art, name, company, pu);

-- У каждого типа есть изделие «0», у части — варианты. Полный артикул ТИП.ЧАСТЬ (ADR-0020).
-- Вес детали, литника и эталон цикла литья — атрибуты изделия (PZP-24); sample — физический образец (PZP-29).
INSERT INTO "Products" ("Id","ProductTypeId","Article","Name","FullArticle","PartWeightGrams","RunnerWeightGrams",
                        "PlannedInjectionCycleSeconds","HasSample","IsActive","CreatedAt")
SELECT gen_random_uuid(), pt."Id", v.part, v.name, pt."Article" || '.' || v.part, v.pw, v.rw, v.inj, v.sample,
       pt."IsActive", pt."CreatedAt"
FROM "ProductTypes" pt
JOIN (VALUES (1,'0','По умолчанию',3.2,4.0,4,true),  (1,'Б','Белая',3.2,4.0,4,false), (1,'Ч','Чёрная',3.2,4.0,4,true),
             (2,'0','По умолчанию',4.1,6.0,4,true),  (2,'К','Красный',4.1,6.0,4,false),
             (3,'0','По умолчанию',38.0,9.0,8,true),
             (4,'0','По умолчанию',6.5,5.0,5,false), (4,'С','Серая',6.5,5.0,5,true),
             (5,'0','По умолчанию',210.0,12.0,9,true),
             (6,'0','По умолчанию',95.0,8.0,7,false),
             (7,'0','По умолчанию',1.9,7.0,3,true),  (7,'Н','Натуральная',1.9,7.0,3,false),
             (8,'0','По умолчанию',0.4,3.0,3,false)) v(n, part, name, pw, rw, inj, sample)
  ON pt."Id" = ('e3000000-0000-0000-0000-0000000000' || lpad(v.n::text, 2, '0'))::uuid;

-- PZP-36: умолчание гнёздности изделия меньше максимума ПФ (ПФ-204 — 2 гнезда)
UPDATE "Products" SET "Cavities" = 1 WHERE "FullArticle" = 'КФ01.0';

-- Рецепты (ADR-0023, RecipeRules): пластик 100 % + краситель; КФ01.0 — два пластика 70/30;
-- ВТ20.Н — рецепт пустой (в карточке изделия видно предупреждение); ШБ08.0 — архивный материал
INSERT INTO "ProductRecipeIngredients" ("Id","ProductId","MaterialId","Percent","SortOrder","CreatedAt")
SELECT gen_random_uuid(), p."Id", m."Id", v.pct, v.ord, p."CreatedAt"
FROM (VALUES ('КР28.0','ПП-01030',100.00,0),
             ('КР28.Б','ПП-01030',100.00,0),('КР28.Б','КК-БЕЛ',2.00,1),
             ('КР28.Ч','ПП-01030',100.00,0),('КР28.Ч','КК-ЧЕР',1.50,1),
             ('КП38.0','ПЭНД-273',100.00,0),
             ('КП38.К','ПЭНД-273',100.00,0),('КП38.К','КК-КРС',2.00,1),
             ('КФ01.0','АБС-2020', 70.00,0),('КФ01.0','ПС-0508', 30.00,1),
             ('РВ05.0','ПП-01030',100.00,0),('РВ05.0','КК-СИН',1.00,1),
             ('РВ05.С','ПП-01030',100.00,0),('РВ05.С','КК-СЕР',1.50,1),
             ('ВД05.0','ПЭНД-273',100.00,0),('ВД05.0','КК-СИН',2.00,1),
             ('КВ05.0','ПЭВД-158',100.00,0),('КВ05.0','КК-СИН',2.00,1),
             ('ВТ20.0','ПА6-210', 100.00,0),
             ('ШБ08.0','ПП-21030',100.00,0)) v(art, mat, pct, ord)
JOIN "Products" p ON p."FullArticle" = v.art
JOIN "Materials" m ON m."Article" = v.mat;

-- ct — длительность полного цикла, с; inj — время литья, с; mov/robot/conv — особенности ПФ (PZP-26)
CREATE TEMP TABLE _mold AS
SELECT n, ('c3000000-0000-0000-0000-0000000000' || lpad(n::text, 2, '0'))::uuid AS id,
       ('e3000000-0000-0000-0000-0000000000' || lpad(t::text, 2, '0'))::uuid AS type_id,
       name, cav, ct, inj, mov, robot, conv
FROM (VALUES
  (1, 1, 'Крышка флип-топ 28 мм',          8, 26,  4, false, false, false),
  (2, 1, 'Крышка флип-топ 28 мм (16 гн.)', 16, 30,  4, false, true,  true),
  (3, 2, 'Колпачок 38 мм',                12, 28,  4, true,  false, false),
  (4, 3, 'Корпус фильтра',                 2, 48,  8, true,  true,  false),
  (5, 4, 'Ручка ведра',                    4, 34,  5, false, false, false),
  (6, 5, 'Ведро 5 л',                      1, 55,  9, false, true,  false),
  (7, 6, 'Крышка ведра 5 л',               1, 42,  7, false, false, false),
  (8, 7, 'Втулка d20',                    32, 25,  3, false, false, false),
  (9, 2, 'Колпачок 38 мм (8 гн.)',         8, 27,  4, false, false, false),
  (10,8, 'Шайба 8 мм',                    48, 22,  3, false, false, false)) v(n, t, name, cav, ct, inj, mov, robot, conv);

INSERT INTO "Molds" ("Id","FormId","Name","Cavities","MaxResourceCycles","To1Cycles","To2Cycles","IsActive","MoldStatus",
                     "ProductTypeId","HasMovingParts","RequiresRobot","RequiresConveyor","CreatedAt")
SELECT m.id, 'ПФ-' || (200 + m.n), m.name, m.cav, 1000000, 300000, 600000, m.n <> 10, 0, m.type_id,
       m.mov, m.robot, m.conv, c.t0 - interval '90 days'
FROM _mold m, _cfg c;

-- Какие ПФ ставятся на какой ТПА (история и будущий план). У ТПА-06 три ПФ: все они общие с другими ТПА,
-- а с двумя он часто ждал бы свободную
CREATE TEMP TABLE _pool (imm int, mold int);
INSERT INTO _pool VALUES (1,1),(1,2),(2,3),(2,9),(3,5),(3,4),(4,6),(4,7),(5,8),(5,3),(6,9),(6,1),(6,8);

-- Совместимость (ADR-0018): у ПФ 1–7 список = ТПА их пулов, у остальных пусто (любой ТПА)
INSERT INTO "MoldCompatibleImms" ("MoldId","ImmId")
SELECT DISTINCT m.id, i.id FROM _pool p JOIN _mold m ON m.n = p.mold JOIN _imm i ON i.n = p.imm WHERE p.mold <= 7;

INSERT INTO "DowntimeReasons" ("Id","Name","Type","IsActive","CreatedAt")
SELECT v.id::uuid, v.name, v.type, true, c.t0 - interval '90 days'
FROM _cfg c,
     (VALUES ('d3000000-0000-0000-0000-000000000001','Неисправность оборудования',   'Emergency'),
             ('d3000000-0000-0000-0000-000000000002','Неисправность пресс-формы',    'Emergency'),
             ('d3000000-0000-0000-0000-000000000003','Ожидание сырья',               'Planned'),
             ('d3000000-0000-0000-0000-000000000004','Отсутствие оператора',         'Planned'),
             ('d3000000-0000-0000-0000-000000000005','Подналадка технологии',        'Planned'),
             ('d3000000-0000-0000-0000-000000000006','Смена материала / цвета',      'Planned')) v(id, name, type);

-- График: 08:00–20:00 (перерыв 14:00) и 20:00–08:00 (перерыв 02:00) по Москве, перерыв 30 мин.
-- API при первом старте создаёт смену по умолчанию 08:00–17:00 — заменяем её графиком демо.
DELETE FROM "Shifts";
INSERT INTO "Shifts" ("Id","StartMinutes","DurationMinutes","BreakStartMinutes","BreakDurationMinutes","TimeZoneId","CreatedAt")
SELECT gen_random_uuid(), v.s, 720, v.b, 30, 'Europe/Moscow', c.t0 - interval '90 days'
FROM _cfg c, (VALUES (480, 840), (1200, 120)) v(s, b);

UPDATE "PlanningDefaults" SET "SetupMinutes" = 90, "ReleaseBufferFixedMinutes" = 30, "ReleaseBufferPercent" = 10,
                              "UpdatedAt" = (SELECT t0 FROM _cfg)
WHERE "Id" = 1;

-- Сотрудники сида — без логина и пароля (войти нельзя). Id — контракт с утилитой (DemoSeedIds).
-- Роли: 2 — наладчик, 5 — литейщик, 6 — старший смены
INSERT INTO "Users" ("Id","FullName","Role","EmployeeId","IsActive","UserName","NormalizedUserName","Email","NormalizedEmail",
                     "EmailConfirmed","PasswordHash","SecurityStamp","ConcurrencyStamp",
                     "PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled","AccessFailedCount","CreatedAt")
SELECT v.id, v.fio, v.role, v.emp, true, NULL, NULL, NULL, NULL, false,
       NULL, gen_random_uuid()::text, gen_random_uuid()::text, false, false, true, 0, c.t0 - interval '90 days'
FROM _cfg c,
     (VALUES ('f3000000-0000-0000-0000-000000000001','Ковалёв Сергей Петрович',   6,'С-001'),
             ('f3000000-0000-0000-0000-000000000002','Сидоров Олег Иванович',     2,'Н-002'),
             ('f3000000-0000-0000-0000-000000000011','Гусев Павел Андреевич',     5,'Л-011'),
             ('f3000000-0000-0000-0000-000000000012','Морозов Илья Викторович',   5,'Л-012'),
             ('f3000000-0000-0000-0000-000000000013','Лебедев Артём Сергеевич',   5,'Л-013'),
             ('f3000000-0000-0000-0000-000000000021','Орлов Денис Николаевич',    5,'Л-021'),
             ('f3000000-0000-0000-0000-000000000022','Кузнецова Анна Михайловна', 5,'Л-022'),
             ('f3000000-0000-0000-0000-000000000023','Фёдоров Максим Олегович',   5,'Л-023')) v(id, fio, role, emp);

-- Старшие по умолчанию (ADR-0032): позиция бригады shiftlead и позиция второй бригады
INSERT INTO "ShiftDefaultLeads" ("Position","ShiftLeadId")
SELECT c.pos_a, (SELECT "Id" FROM "Users" WHERE "UserName" = 'shiftlead') FROM _cfg c
UNION ALL
SELECT 3 - c.pos_a, 'f3000000-0000-0000-0000-000000000001' FROM _cfg c;

-- Окна без связи внутри выпуска: первое задание ТПА после after_at теряет связь на dur ч посреди выпуска и
-- продолжается после. В рапорте этих смен сервер требует ручной ввод выпуска (IsManualFallbackRequired).
CREATE TEMP TABLE _win AS
SELECT v.imm, c.p_start + v.after_h * interval '1 hour' AS after_at, v.dur, false AS used
FROM _cfg c, (VALUES (3, 12 * 24, 4), (4, 20 * 24, 3)) v(imm, after_h, dur);

-- ============================================================
-- Вспомогательные функции (живут только в этой сессии)
-- ============================================================
CREATE FUNCTION pg_temp.rmin(lo int, hi int) RETURNS interval LANGUAGE sql VOLATILE AS
$$ SELECT ((lo + random() * (hi - lo))::int) * interval '1 minute' $$;

-- Позиция смены, в которую попадает момент: 1 — день 08:00–20:00, 2 — ночь (по Москве)
CREATE FUNCTION pg_temp.pos_at(ts timestamptz) RETURNS int LANGUAGE sql IMMUTABLE AS
$$ SELECT CASE WHEN (ts AT TIME ZONE 'Europe/Moscow')::time >= time '08:00'
                AND (ts AT TIME ZONE 'Europe/Moscow')::time <  time '20:00' THEN 1 ELSE 2 END $$;

-- Наладчик бригады, которая работает в момент ts
CREATE FUNCTION pg_temp.crew_adj(ts timestamptz) RETURNS text LANGUAGE sql STABLE AS
$$ SELECT CASE WHEN pg_temp.pos_at(ts) = c.pos_a
               THEN (SELECT "Id" FROM "Users" WHERE "UserName" = 'adjuster')
               ELSE 'f3000000-0000-0000-0000-000000000002' END
   FROM _cfg c $$;

-- Запись статуса; b = NULL — открытая (текущая) запись
-- Если последняя запись ТПА с тем же статусом заканчивается в a — продлевает её, а не добавляет подряд идущую такую же
CREATE FUNCTION pg_temp.st(p_imm uuid, p_status text, a timestamptz, b timestamptz) RETURNS void LANGUAGE plpgsql AS
$$
DECLARE v_id bigint;
BEGIN
  IF b IS NOT NULL AND b <= a THEN RETURN; END IF;
  SELECT "Id" INTO v_id FROM "ImmStatusHistory"
   WHERE "ImmId" = p_imm AND "ChangedAt" = (SELECT max("ChangedAt") FROM "ImmStatusHistory" WHERE "ImmId" = p_imm)
     AND "Status" = p_status AND "EndedAt" = a;
  IF FOUND THEN
    UPDATE "ImmStatusHistory" SET "EndedAt" = b WHERE "Id" = v_id;
  ELSE
    INSERT INTO "ImmStatusHistory" ("ImmId","Status","ChangedAt","EndedAt") VALUES (p_imm, p_status, a, b);
  END IF;
END $$;

-- Простой; p_reason = NULL — неразмеченный (причину укажет наладчик)
CREATE FUNCTION pg_temp.ev(p_imm uuid, p_task uuid, p_adj text, p_reason int, a timestamptz, b timestamptz)
RETURNS void LANGUAGE sql AS
$$ INSERT INTO "Events" ("Id","ImmId","EventType","ReasonId","ReasonName","StartTime","EndTime","PersonnelId","TaskId","IsAuto","CreatedAt")
   SELECT gen_random_uuid(), p_imm, 0, r."Id", r."Name", a, b, CASE WHEN p_reason IS NULL THEN NULL ELSE p_adj END, p_task, true, a
   FROM (SELECT 1) one
   LEFT JOIN "DowntimeReasons" r ON r."Id" = ('d3000000-0000-0000-0000-00000000000' || p_reason)::uuid
   WHERE b > a $$;

-- Циклы подряд с a, период p_ct + p_gap с, не больше p_max и не дальше b. Возвращает число циклов.
-- PauseDurationMs — от конца предыдущего цикла серии (у первого — NULL, ADR-0017).
CREATE FUNCTION pg_temp.cyc(p_imm uuid, p_task uuid, p_mold uuid, p_cav int, p_ct int, p_inj int, p_gap int,
                            a timestamptz, b timestamptz, p_no int, p_max int) RETURNS int LANGUAGE plpgsql AS
$$
DECLARE n int := LEAST(floor(extract(epoch FROM (b - a)) / (p_ct + p_gap))::int, p_max);
BEGIN
  IF n <= 0 THEN RETURN 0; END IF;
  INSERT INTO "ImmCycles" ("Id","ImmId","TaskId","MoldId","StartTime","EndTime","DurationSeconds","IsSuccessful",
                           "Cavities","InjectionDurationMs","InjectionStartTime","PauseDurationMs","Cushion",
                           "CycleNumber","CreatedAt")
  SELECT gen_random_uuid(), p_imm, p_task, p_mold,
         s.st, s.st + s.d * interval '1 second', s.d, random() > 0.005, p_cav,
         p_inj * 1000 - 200 + (random() * 400)::int,
         s.st + interval '1 second',
         CASE WHEN s.g = 0 THEN NULL ELSE ((p_ct + p_gap - s.prev_d) * 1000)::int END,
         round((800 + random() * 300)::numeric, 1),   -- подушка, мВ: минимум InjectionPosition за литьё
         p_no + s.g + 1,
         s.st + s.d * interval '1 second'
  FROM (SELECT g, st, d, lag(d) OVER (ORDER BY g) AS prev_d
        FROM (SELECT g, a + g * (p_ct + p_gap) * interval '1 second' AS st,
                     p_ct - (random() < 0.3)::int AS d
              FROM generate_series(0, n - 1) g) x) s;
  RETURN n;
END $$;

-- Задание. Изделие — случайное активное из типа ПФ; плановое начало = p_planned (дата + время по часам завода);
-- норматив наладки/буфер — снапшот PlanningDefaults (90 / 30 / 10); вес детали, гнёздность (PZP-36),
-- эталон литья и тарная единица (PZP-29) — копии из изделия и типа. Создано не позже t0.
CREATE FUNCTION pg_temp.task(p_imm uuid, p_mold int, p_adj text, p_plan int, p_status int, p_mode int,
                             p_planned timestamptz, p_issued timestamptz, p_setup timestamptz, p_started timestamptz,
                             p_completed timestamptz, p_closed timestamptz) RETURNS uuid LANGUAGE plpgsql AS
$$
DECLARE
  v_id      uuid := gen_random_uuid();
  m         record;
  p         record;
  loc       timestamp := p_planned AT TIME ZONE 'Europe/Moscow';
  v_created timestamptz := LEAST(COALESCE(p_issued, p_planned) - interval '1 day',
                                 (SELECT t0 FROM _cfg) - interval '2 hours');
BEGIN
  SELECT * INTO m FROM _mold WHERE n = p_mold;
  SELECT pr."Id", pr."PartWeightGrams", pr."RunnerWeightGrams", pr."Cavities", pr."PlannedInjectionCycleSeconds" AS inj, pt."PackagingUnit"
    INTO p
    FROM "Products" pr JOIN "ProductTypes" pt ON pt."Id" = pr."ProductTypeId"
   WHERE pr."ProductTypeId" = m.type_id AND pr."IsActive"
   ORDER BY random() LIMIT 1;
  INSERT INTO "ShiftTasks" ("Id","ImmId","MoldId","ProductId","PersonnelId","PlanQuantity","Cavities","ActualQuantity",
                            "ActualMaterialWeightGrams","PartWeightGrams","RunnerWeightGrams","Status","WorkMode","PlannedFullCycleSeconds",
                            "PlannedInjectionCycleSeconds","DefectQuantity","PlannedDate","PlannedSetupStartTime",
                            "PlannedSetupMinutes","ReleaseBufferFixedMinutes","ReleaseBufferPercent","PackagingUnit",
                            "IssuedAt","SetupStartedAt","MoldVerifiedAt","StartedAt","CompletedAt","ClosedAt",
                            "CreatedAt","UpdatedAt")
  VALUES (v_id, p_imm, m.id, p."Id", p_adj, p_plan, COALESCE(p."Cavities", m.cav), 0, 0, p."PartWeightGrams", p."RunnerWeightGrams",
          p_status, p_mode, m.ct, COALESCE(p.inj, m.inj), 0,
          loc::date, loc::time, 90, 30, 10, p."PackagingUnit",
          p_issued, p_setup,
          CASE WHEN p_setup IS NOT NULL AND random() < 0.8 THEN p_setup + interval '10 minutes' END,
          p_started, p_completed, p_closed, v_created,
          COALESCE(p_closed, p_completed, p_started, p_setup, p_issued, v_created));
  RETURN v_id;
END $$;

-- Будущее задание: Planned, а с началом в первые 48 ч после t0 — Issued наладчику бригады, в чью смену
-- попадает начало. Возвращает плановый конец (наладка 90 мин + выпуск + буфер 30 мин и 10 % выпуска,
-- как TaskPlanCalculator) и записывает окно в _fut.
CREATE TEMP TABLE _fut (imm int, mold int, task uuid, s timestamptz, e timestamptz);

CREATE FUNCTION pg_temp.fut_task(p_imm int, p_mold int, p_start timestamptz, p_hours numeric)
RETURNS timestamptz LANGUAGE plpgsql AS
$$
DECLARE
  cfg record; m record; v_task uuid; v_cav int; v_shots int; v_status int; v_end timestamptz;
BEGIN
  SELECT * INTO cfg FROM _cfg;
  SELECT * INTO m FROM _mold WHERE n = p_mold;
  v_status := CASE WHEN p_start < cfg.t0 + interval '48 hours' THEN 1 ELSE 0 END;
  v_shots  := GREATEST(floor(p_hours * 3600 / m.ct), 1)::int;
  v_task := pg_temp.task((SELECT id FROM _imm WHERE n = p_imm), p_mold, pg_temp.crew_adj(p_start), 1, v_status,
                         CASE WHEN random() < 0.2 THEN 1 ELSE 0 END, p_start,
                         CASE WHEN v_status = 1 THEN cfg.t0 - pg_temp.rmin(30, 300) END,
                         NULL, NULL, NULL, NULL);
  SELECT "Cavities" INTO v_cav FROM "ShiftTasks" WHERE "Id" = v_task;
  UPDATE "ShiftTasks" SET "PlanQuantity" = v_shots * v_cav WHERE "Id" = v_task;
  v_end := p_start + interval '120 minutes' + v_shots * m.ct * 1.1 * interval '1 second';
  INSERT INTO _fut VALUES (p_imm, p_mold, v_task, p_start, v_end);
  RETURN v_end;
END $$;

-- ============================================================
-- Генерация истории и среза «сейчас»
-- ============================================================
DO $$
DECLARE
  cfg record; im record; m record;
  v_adj text;
  n int; cno int; need int; done int; v_plan int; v_shots int; v_gap int; v_mode int; v_period int;
  r float; avail_s float;
  cur timestamptz; lim timestamptz; hist_end timestamptz; g_end timestamptz; u_a timestamptz; u_b timestamptz;
  s_beg timestamptz; s_end timestamptz; t timestamptz; b_end timestamptz; c_end timestamptz; x_end timestamptz;
  v_planned timestamptz; w_after timestamptz; v_off interval;
  v_task uuid; v_mold int; v_cav int; last_mold int; v_dt_done boolean;
  v_work float;                -- наработка ТПА, с: циклы и короткие остановки (в отчёте это «Работа»)
  v_yday_done boolean := false;   -- вчерашний простой ТПА-04 уже создан
BEGIN
  PERFORM setseed(0.19);
  SELECT * INTO cfg FROM _cfg;

  FOR im IN SELECT * FROM _imm ORDER BY n LOOP
    cur := cfg.p_start; cno := 0; last_mold := NULL; v_work := 0;
    hist_end := CASE im.kind
      WHEN 'run'   THEN cfg.t0 - pg_temp.rmin(14 * 60, 20 * 60)   -- текущее задание начато в прошлых сменах
      WHEN 'setup' THEN cfg.t0 - interval '40 minutes'
      ELSE              cfg.t0 END;

    WHILE cur < hist_end LOOP
      lim := hist_end;

      -- Пауза между заданиями: «Без задания», иногда «Работа без задания»
      g_end := LEAST(cur + pg_temp.rmin(30, 300), lim);
      -- ТПА-06 недогружен: следующее задание — не раньше, чем доля работы опустится до 43 %
      IF im.n = 6 THEN
        g_end := LEAST(GREATEST(g_end, cfg.p_start + v_work / 0.43 * interval '1 second'), lim);
      END IF;
      n := 0;
      IF last_mold IS NOT NULL AND random() < 0.2 THEN
        SELECT * INTO m FROM _mold WHERE _mold.n = last_mold;
        u_a := cur + (g_end - cur) * 0.3;
        -- ПФ не может работать на двух ТПА одновременно
        IF NOT EXISTS (SELECT 1 FROM "ShiftTasks" x
                        WHERE x."MoldId" = m.id AND x."ImmId" <> im.id
                          AND x."SetupStartedAt" < u_a + interval '90 minutes'
                          AND COALESCE(x."CompletedAt", 'infinity') > u_a) THEN
          n := pg_temp.cyc(im.id, NULL, m.id, m.cav, m.ct, m.inj, 1, u_a, LEAST(u_a + pg_temp.rmin(20, 90), g_end), cno, 1000000);
        END IF;
      END IF;
      IF n > 0 THEN
        u_b := u_a + n * (m.ct + 1) * interval '1 second';
        PERFORM pg_temp.st(im.id, 'Idle', cur, u_a);
        PERFORM pg_temp.st(im.id, 'Auto', u_a, u_b);
        INSERT INTO "UnplannedRuns" ("Id","ImmId","StartTime","ClosedAt","CreatedAt")
        VALUES (gen_random_uuid(), im.id, u_a, u_b, u_a);
        PERFORM pg_temp.st(im.id, 'Idle', u_b, g_end);
        cno := cno + n;
      ELSE
        PERFORM pg_temp.st(im.id, 'Idle', cur, g_end);
      END IF;
      cur := g_end;

      IF lim - cur < interval '4 hours' THEN
        PERFORM pg_temp.st(im.id, 'Idle', cur, lim);
        cur := lim;
        CONTINUE;
      END IF;

      -- Задание: план считается из доступного времени, ТПА остановится по плану
      -- ПФ из пула, которая не занята на другом ТПА в ближайшие 6 часов
      SELECT p.mold INTO v_mold FROM _pool p JOIN _mold pm ON pm.n = p.mold
       WHERE p.imm = im.n
         AND NOT EXISTS (SELECT 1 FROM "ShiftTasks" x
                          WHERE x."MoldId" = pm.id AND x."ImmId" <> im.id
                            AND x."SetupStartedAt" < cur + interval '6 hours'
                            AND COALESCE(x."CompletedAt", 'infinity') > cur)
       ORDER BY random() LIMIT 1;
      IF v_mold IS NULL THEN
        PERFORM pg_temp.st(im.id, 'Idle', cur, LEAST(cur + interval '2 hours', lim));
        cur := LEAST(cur + interval '2 hours', lim);
        CONTINUE;
      END IF;
      SELECT * INTO m FROM _mold WHERE _mold.n = v_mold;
      -- задание должно закончиться раньше, чем эта ПФ понадобится на другом ТПА
      lim := LEAST(lim, (SELECT min(x."SetupStartedAt") FROM "ShiftTasks" x
                          WHERE x."MoldId" = m.id AND x."ImmId" <> im.id AND x."SetupStartedAt" >= cur) - interval '1 hour');
      v_mode   := CASE WHEN random() < 0.2 THEN 1 ELSE 0 END;          -- 20% — полуавтомат
      v_gap    := CASE WHEN v_mode = 1 THEN 6 ELSE 1 END;              -- пауза между циклами, с
      v_period := m.ct + v_gap;
      s_beg    := cur;
      v_adj    := pg_temp.crew_adj(s_beg);                            -- наладчик бригады, начавшей наладку
      s_end    := s_beg + pg_temp.rmin(60, 150);
      avail_s  := extract(epoch FROM (lim - s_end)) - 3600;            -- запас на ожидание наладчика
      v_shots  := floor(LEAST((8 + random() * CASE WHEN im.n = 6 THEN 16 ELSE 52 END) * 3600, avail_s) * 0.75 / v_period)::int;
      v_plan   := (floor(v_shots * m.cav / 100.0) * 100)::int;
      IF v_plan < 100 THEN
        PERFORM pg_temp.st(im.id, 'Idle', cur, lim);
        cur := lim;
        CONTINUE;
      END IF;

      v_planned := date_bin('15 minutes', s_beg - pg_temp.rmin(0, 90), cfg.p_start);
      v_task := pg_temp.task(im.id, v_mold, v_adj, v_plan, 3, v_mode, v_planned,
                             v_planned - pg_temp.rmin(60, 720), s_beg, s_end, NULL, NULL);
      -- Фактическая рабочая копия выбранного изделия, не обязательно максимум ПФ.
      SELECT "Cavities" INTO v_cav FROM "ShiftTasks" WHERE "Id" = v_task;
      v_plan := (floor(v_shots * v_cav / 100.0) * 100)::int;
      IF v_plan < 100 THEN
        DELETE FROM "ShiftTasks" WHERE "Id" = v_task;
        PERFORM pg_temp.st(im.id, 'Idle', cur, lim);
        cur := lim;
        CONTINUE;
      END IF;
      UPDATE "ShiftTasks" SET "PlanQuantity" = v_plan WHERE "Id" = v_task;
      need := ceil(v_plan::numeric / v_cav)::int;                     -- смыканий до остановки по плану

      -- Окно без связи достаётся первому заданию ТПА после after_at
      SELECT after_at INTO w_after FROM _win
       WHERE imm = im.n AND NOT used AND after_at <= s_beg ORDER BY after_at LIMIT 1;
      IF FOUND THEN
        SELECT dur * interval '1 hour' INTO v_off FROM _win WHERE imm = im.n AND after_at = w_after;
        UPDATE _win SET used = true WHERE imm = im.n AND after_at = w_after;
      ELSE
        v_off := NULL;
      END IF;

      PERFORM pg_temp.st(im.id, 'Manual', s_beg, s_end);

      t := s_end; done := 0;
      WHILE done < need AND t < lim LOOP
        b_end := LEAST(t + pg_temp.rmin(40, 240), lim);
        n := pg_temp.cyc(im.id, v_task, m.id, v_cav, m.ct, m.inj, v_gap, t, b_end, cno, need - done);
        EXIT WHEN n = 0;
        c_end := t + n * v_period * interval '1 second';
        PERFORM pg_temp.st(im.id, 'Auto', t, c_end);
        cno := cno + n; done := done + n; t := c_end;
        v_work := v_work + n * v_period;
        EXIT WHEN done >= need OR t >= lim;

        IF v_off IS NOT NULL THEN             -- нет связи посреди выпуска: ТПА молчит, задание идёт дальше
          x_end := LEAST(t + v_off, lim);
          PERFORM pg_temp.st(im.id, 'Offline', t, x_end);
          v_off := NULL;
          t := x_end;
          CONTINUE;
        END IF;

        IF im.n = 4 AND NOT v_yday_done AND t >= cfg.yday_a AND t + interval '100 minutes' <= LEAST(cfg.yday_b, lim) THEN
          x_end := t + interval '100 minutes';
          PERFORM pg_temp.st(im.id, 'Idle', t, x_end);
          PERFORM pg_temp.ev(im.id, v_task, v_adj, 3, t, x_end);
          v_yday_done := true;
          t := x_end;
          CONTINUE;
        END IF;

        r := random();
        IF r < im.p_short THEN                -- короткая остановка, простой не фиксируется
          x_end := LEAST(t + pg_temp.rmin(2, 10), lim);
          PERFORM pg_temp.st(im.id, 'Idle', t, x_end);
          v_work := v_work + extract(epoch FROM (x_end - t));
        ELSIF r < im.p_alarm THEN             -- авария 15–90 мин
          x_end := LEAST(t + pg_temp.rmin(15, 90), lim);
          PERFORM pg_temp.st(im.id, 'Alarm', t, x_end);
          PERFORM pg_temp.ev(im.id, v_task, v_adj, CASE WHEN random() < 0.5 THEN 1 ELSE 2 END, t, x_end);
        ELSE                                  -- долгий простой 1–3 ч, 20% — без причины
          x_end := LEAST(t + pg_temp.rmin(60, 180), lim);
          PERFORM pg_temp.st(im.id, 'Idle', t, x_end);
          PERFORM pg_temp.ev(im.id, v_task, v_adj,
                             CASE WHEN random() < 0.2 THEN NULL ELSE 3 + floor(random() * 4)::int END, t, x_end);
        END IF;
        t := x_end;
      END LOOP;

      -- Остановка по плану: ТПА стоит, пока наладчик не придёт и не завершит задание
      x_end := LEAST(t + pg_temp.rmin(5, 40), lim);
      PERFORM pg_temp.st(im.id, 'Idle', t, x_end);
      IF x_end - t > interval '15 minutes' THEN
        PERFORM pg_temp.ev(im.id, v_task, v_adj, CASE WHEN random() < 0.5 THEN NULL ELSE 4 END, t, x_end);
      END IF;
      UPDATE "ShiftTasks"
         SET "CompletedAt" = x_end,
             "Status"      = CASE WHEN x_end < cfg.t0 - interval '1 day' THEN 4 ELSE 3 END,
             "ClosedAt"    = CASE WHEN x_end < cfg.t0 - interval '1 day' THEN x_end + pg_temp.rmin(30, 240) END,
             "UpdatedAt"   = x_end
       WHERE "Id" = v_task;
      UPDATE "ShiftTasks" SET "UpdatedAt" = "ClosedAt" WHERE "Id" = v_task AND "ClosedAt" IS NOT NULL;

      last_mold := v_mold;
      cur := x_end;
    END LOOP;

    -- Срез «сейчас»
    IF im.kind = 'free' THEN
      UPDATE "ImmStatusHistory" SET "EndedAt" = NULL
       WHERE "Id" = (SELECT "Id" FROM "ImmStatusHistory" WHERE "ImmId" = im.id ORDER BY "ChangedAt" DESC LIMIT 1);

    ELSIF im.kind = 'setup' THEN
      SELECT * INTO m FROM _mold WHERE _mold.n = im.cur_mold;
      v_planned := date_bin('15 minutes', hist_end - interval '30 minutes', cfg.p_start);
      v_task := pg_temp.task(im.id, im.cur_mold, pg_temp.crew_adj(hist_end), m.cav * 500, 5, 0, v_planned,
                             v_planned - interval '3 hours', hist_end, NULL, NULL, NULL);
      SELECT "Cavities" INTO v_cav FROM "ShiftTasks" WHERE "Id" = v_task;
      -- Выпуск на 60 ч, как у остальных: после завершения наладки станок не должен набрать план за время показа
      UPDATE "ShiftTasks"
         SET "PlanQuantity" = GREATEST(floor(60 * 3600 / (m.ct + 1) * v_cav / 100.0) * 100, 100)::int
       WHERE "Id" = v_task;
      PERFORM pg_temp.st(im.id, 'Manual', hist_end, NULL);

    ELSE -- run: текущее задание в работе, начато в одной из прошлых смен (переходящее)
      SELECT * INTO m FROM _mold WHERE _mold.n = im.cur_mold;
      s_beg := hist_end;
      v_adj := pg_temp.crew_adj(s_beg);
      s_end := s_beg + pg_temp.rmin(60, 120);
      v_planned := date_bin('15 minutes', s_beg - pg_temp.rmin(0, 60), cfg.p_start);
      v_task := pg_temp.task(im.id, im.cur_mold, v_adj,
                             GREATEST(floor(60 * 3600 / (m.ct + 1) * m.cav / 100.0) * 100, 100)::int, 2, 0,
                             v_planned, v_planned - pg_temp.rmin(60, 600), s_beg, s_end, NULL, NULL);
      SELECT "Cavities" INTO v_cav FROM "ShiftTasks" WHERE "Id" = v_task;
      UPDATE "ShiftTasks"
         SET "PlanQuantity" = GREATEST(floor(60 * 3600 / (m.ct + 1) * v_cav / 100.0) * 100, 100)::int
       WHERE "Id" = v_task;
      PERFORM pg_temp.st(im.id, 'Manual', s_beg, s_end);
      t := s_end; v_dt_done := false;
      LOOP
        -- ТПА-2: неразмеченный простой ~1,5 ч назад — наладчику есть что разметить на мобильном
        IF im.n = 2 AND NOT v_dt_done AND t > cfg.t0 - interval '100 minutes' AND t < cfg.t0 - interval '30 minutes' THEN
          x_end := t + interval '20 minutes';
          PERFORM pg_temp.st(im.id, 'Idle', t, x_end);
          PERFORM pg_temp.ev(im.id, v_task, v_adj, NULL, t, x_end);
          v_dt_done := true;
          t := x_end;
        END IF;
        IF im.n = 4 AND NOT v_yday_done AND t > s_end AND t >= cfg.yday_a AND t + interval '100 minutes' <= cfg.yday_b THEN
          x_end := t + interval '100 minutes';
          PERFORM pg_temp.st(im.id, 'Idle', t, x_end);
          PERFORM pg_temp.ev(im.id, v_task, v_adj, 3, t, x_end);
          v_yday_done := true;
          t := x_end;
        END IF;
        b_end := LEAST(t + pg_temp.rmin(40, 240), cfg.t0,
                       CASE WHEN im.n = 2 AND NOT v_dt_done AND t < cfg.t0 - interval '100 minutes'
                            THEN cfg.t0 - interval '90 minutes' ELSE 'infinity'::timestamptz END);
        n := pg_temp.cyc(im.id, v_task, m.id, v_cav, m.ct, m.inj, 1, t, b_end, cno, 1000000);
        cno := cno + n;
        IF b_end >= cfg.t0 THEN
          PERFORM pg_temp.st(im.id, 'Auto', t, NULL);
          EXIT;
        END IF;
        c_end := t + n * (m.ct + 1) * interval '1 second';
        PERFORM pg_temp.st(im.id, 'Auto', t, c_end);
        x_end := c_end + pg_temp.rmin(2, 10);
        IF x_end >= cfg.t0 THEN
          PERFORM pg_temp.st(im.id, 'Idle', c_end, NULL);
          EXIT;
        END IF;
        PERFORM pg_temp.st(im.id, 'Idle', c_end, x_end);
        t := x_end;
      END LOOP;
    END IF;

    RAISE NOTICE '% — готово', im.name;
  END LOOP;
END $$;

-- Выпуск, брак и материал — из фактических циклов
UPDATE "ShiftTasks" t
SET "ActualQuantity"            = q.qty,
    "DefectQuantity"            = CASE WHEN t."Status" IN (3, 4) THEN (q.qty * random() * 0.02)::int ELSE 0 END,
    "ActualMaterialWeightGrams" = round(q.qty * t."PartWeightGrams" + q.n * t."RunnerWeightGrams", 2)
FROM (SELECT "TaskId", count(*) FILTER (WHERE "IsSuccessful") AS n, COALESCE(sum("Cavities") FILTER (WHERE "IsSuccessful"), 0) AS qty
      FROM "ImmCycles" WHERE "TaskId" IS NOT NULL GROUP BY "TaskId") q
WHERE q."TaskId" = t."Id";

-- Ресурс ПФ — от фактических смыканий (как в отчёте «Активы цеха»: успешные циклы за всё время)
UPDATE "Molds" m
SET "MaxResourceCycles" = v.max_res, "To1Cycles" = v.to1, "To2Cycles" = v.to2
FROM (SELECT x."Id",
             CASE x."FormId" WHEN 'ПФ-201' THEN (ceil(c.n / 0.92 / 100) * 100)::int ELSE 1000000 END AS max_res,
             CASE x."FormId" WHEN 'ПФ-201' THEN (ceil(c.n / 0.92 / 100) * 30)::int
                             ELSE (ceil(c.n / 0.95 / 100) * 100)::int END AS to1,
             CASE x."FormId" WHEN 'ПФ-201' THEN (ceil(c.n / 0.92 / 100) * 60)::int
                             ELSE (ceil(c.n / 0.95 / 100) * 200)::int END AS to2
      FROM "Molds" x
      CROSS JOIN LATERAL (SELECT count(*)::numeric AS n FROM "ImmCycles" y
                           WHERE y."MoldId" = x."Id" AND y."IsSuccessful") c
      WHERE x."FormId" IN ('ПФ-201', 'ПФ-209')) v
WHERE m."Id" = v."Id";

-- ============================================================
-- Будущее: цепочки заданий на 30 суток вперёд на каждом ТПА
-- ============================================================
DO $$
DECLARE cfg record; im record; r record; v_res boolean; v_start timestamptz; v_hours numeric; v_mold int;
BEGIN
  SELECT * INTO cfg FROM _cfg;

  -- Текущие задания (наладка, выпуск) держат ТПА и ПФ до прогноза конца выпуска
  INSERT INTO _fut
  SELECT i.n, m.n, t."Id", t."SetupStartedAt",
         GREATEST(cfg.t0, COALESCE(t."StartedAt", t."SetupStartedAt" + interval '90 minutes'))
         + GREATEST(ceil(t."PlanQuantity"::numeric / t."Cavities")
                    - (SELECT count(*) FROM "ImmCycles" c WHERE c."TaskId" = t."Id"), 0)
           * (m.ct + 1) * interval '1 second'
  FROM "ShiftTasks" t JOIN _imm i ON i.id = t."ImmId" JOIN _mold m ON m.id = t."MoldId"
  WHERE t."Status" IN (2, 5);

  -- Намеренный конфликт ПФ: ПФ-209 на ТПА-06 и на 3 ч позже на ТПА-02, по 10 ч выпуска
  PERFORM pg_temp.fut_task(6, 9, cfg.conflict_at, 10);
  PERFORM pg_temp.fut_task(2, 9, cfg.conflict_at + interval '3 hours', 10);

  FOR im IN SELECT * FROM _imm ORDER BY n LOOP
    -- Свободный ТПА-06 ждёт ближайшую смену бригады shiftlead: его очередь — работа демо-adjuster
    v_start := COALESCE((SELECT max(e) FROM _fut WHERE imm = im.n AND s <= cfg.t0), cfg.next_a);
    v_start := date_bin('15 minutes', v_start + pg_temp.rmin(30, 90), cfg.p_start);
    WHILE v_start < cfg.t0 + interval '30 days' LOOP
      -- Ближайшее занятое окно этого ТПА (резерв конфликта), которое не кончилось к v_start
      SELECT * INTO r FROM _fut WHERE imm = im.n AND e > v_start ORDER BY s LIMIT 1;
      v_res := FOUND;
      IF v_res AND r.s <= v_start THEN
        v_start := date_bin('15 minutes', r.e + pg_temp.rmin(30, 90), cfg.p_start);
        CONTINUE;
      END IF;
      -- Первые 48 ч — короткие задания: несколько выдач в каждую смену
      v_hours := CASE WHEN v_start < cfg.t0 + interval '48 hours' THEN 3 + random() * 3 ELSE 8 + random() * 40 END;
      IF v_res THEN   -- успеть до резерва: конец = начало + 2 ч + 1,1 × часы выпуска, плюс 1 ч запаса
        v_hours := LEAST(v_hours, (extract(epoch FROM (r.s - v_start)) / 3600 - 3) / 1.1);
        IF v_hours < 2 THEN
          v_start := date_bin('15 minutes', r.e + pg_temp.rmin(30, 90), cfg.p_start);
          CONTINUE;
        END IF;
      END IF;
      -- ПФ из пула, не занятая на другом ТПА в окне задания
      SELECT p.mold INTO v_mold FROM _pool p
       WHERE p.imm = im.n
         AND NOT EXISTS (SELECT 1 FROM _fut f
                          WHERE f.mold = p.mold AND f.imm <> im.n
                            AND f.s < v_start + (2 + 1.1 * v_hours) * interval '1 hour' AND f.e > v_start)
       ORDER BY random() LIMIT 1;
      IF v_mold IS NULL THEN
        v_start := v_start + interval '6 hours';
        CONTINUE;
      END IF;
      v_start := date_bin('15 minutes', pg_temp.fut_task(im.n, v_mold, v_start, v_hours) + pg_temp.rmin(30, 180),
                          cfg.p_start);
    END LOOP;
  END LOOP;
END $$;

-- Намеренное наложение на одном ТПА: задание ТПА-04 примерно через 10 суток начинается за час до
-- конца плана предыдущего задания (план без буфера — так считает и проверка, и порог конфликта ADR-0022)
WITH x AS (SELECT task, s, lag(task) OVER (ORDER BY s) AS prev_task FROM _fut WHERE imm = 4),
     y AS (SELECT x.task,
                  ("PlannedDate" + COALESCE("PlannedSetupStartTime", time '08:00')) AT TIME ZONE 'Europe/Moscow'
                    + pt."PlannedSetupMinutes" * interval '1 minute'
                    + ceil(pt."PlanQuantity"::numeric / pt."Cavities") * pt."PlannedFullCycleSeconds" * interval '1 second'
                    AS prev_e
           FROM x JOIN "ShiftTasks" pt ON pt."Id" = x.prev_task
           WHERE x.s >= (SELECT t0 FROM _cfg) + interval '10 days'
           ORDER BY x.s LIMIT 1)
UPDATE "ShiftTasks" t
   SET "PlannedDate"           = ((y.prev_e - interval '1 hour') AT TIME ZONE 'Europe/Moscow')::date,
       "PlannedSetupStartTime" = ((y.prev_e - interval '1 hour') AT TIME ZONE 'Europe/Moscow')::time
FROM y
WHERE t."Id" = y.task;

-- Копия рецепта изделия в каждом задании (ADR-0023): исходный материал = текущий
INSERT INTO "ShiftTaskRecipeIngredients" ("Id","ShiftTaskId","MaterialId","OriginalMaterialId","Percent","SortOrder","CreatedAt")
SELECT gen_random_uuid(), t."Id", r."MaterialId", r."MaterialId", r."Percent", r."SortOrder", t."CreatedAt"
FROM "ShiftTasks" t
JOIN "ProductRecipeIngredients" r ON r."ProductId" = t."ProductId";

-- Уже заменённый материал: в текущем задании ТПА-03 (ручка ведра, всегда из ПП 01030) стоит аналог
UPDATE "ShiftTaskRecipeIngredients" r
SET "MaterialId" = (SELECT "Id" FROM "Materials" WHERE "Article" = 'ПП-Н030')
FROM "ShiftTasks" t
WHERE t."Id" = r."ShiftTaskId" AND t."Status" = 2 AND t."ImmId" = (SELECT id FROM _imm WHERE n = 3)
  AND r."MaterialId" = (SELECT "Id" FROM "Materials" WHERE "Article" = 'ПП-01030');

-- ============================================================
-- Заказы: история — две «волны» (первые 15 суток и остальное), ~¾ заданий с заказом;
-- будущие задания — все под заказы. Заказчик — компания типа изделия (PZP-23).
-- Сквозной заказ показа — З-100: текущее задание ТПА-02 и все задания того же изделия второй волны.
-- ============================================================
CREATE TEMP TABLE _main AS
SELECT "ProductId" AS product_id FROM "ShiftTasks"
WHERE "Status" = 2 AND "ImmId" = (SELECT id FROM _imm WHERE n = 2);

CREATE TEMP TABLE _tb AS
SELECT t."Id" AS task_id, t."ProductId" AS product_id,
       CASE WHEN t."Status" IN (0, 1) THEN 3
            WHEN t."PlannedDate" < (SELECT (p_start AT TIME ZONE 'Europe/Moscow')::date + 15 FROM _cfg) THEN 1
            ELSE 2 END AS bucket
FROM "ShiftTasks" t
JOIN "Products" p ON p."Id" = t."ProductId"
WHERE p."IsActive" AND (t."Status" IN (0, 1) OR t."ProductId" = (SELECT product_id FROM _main)
                        OR abs(hashtext(t."Id"::text)) % 4 <> 0);

CREATE TEMP TABLE _ord AS
SELECT gen_random_uuid() AS id, d.product_id, d.bucket,
       CASE WHEN d.bucket = 2 AND d.product_id = (SELECT product_id FROM _main) THEN 100
            ELSE row_number() OVER (ORDER BY d.bucket, p."FullArticle") END AS rn
FROM (SELECT DISTINCT product_id, bucket FROM _tb) d JOIN "Products" p ON p."Id" = d.product_id;

INSERT INTO "Orders" ("Id","Number","OrderDate","DueDate","Quantity","Status","Note","Customer","CreatedAt","ProductId")
SELECT o.id, 'З-' || lpad(o.rn::text, 3, '0'),
       min(t."CreatedAt") - interval '2 days',
       -- срок — плановая дата: у незавершённого заказа бывает в будущем (не раньше t0 + 3 суток),
       -- у завершённого — в прошлом
       CASE WHEN bool_and(t."Status" IN (3, 4))
            THEN (max(t."PlannedDate") + 5)::timestamp AT TIME ZONE 'Europe/Moscow'
            ELSE GREATEST((max(t."PlannedDate") + 5)::timestamp AT TIME ZONE 'Europe/Moscow',
                          (SELECT t0 FROM _cfg) + interval '3 days') END,
       -- количество не больше суммы планов: иначе почти у всех заказов заданий чуть не хватало бы
       CASE WHEN sum(t."PlanQuantity") >= 10000 THEN sum(t."PlanQuantity") / 1000 * 1000
            ELSE GREATEST(sum(t."PlanQuantity") / 100 * 100, 1) END::int,
       CASE WHEN bool_and(t."Status" IN (3, 4)) THEN 1 ELSE 0 END,
       NULL,
       (SELECT pt."Company" FROM "Products" p JOIN "ProductTypes" pt ON pt."Id" = p."ProductTypeId"
         WHERE p."Id" = o.product_id),
       min(t."CreatedAt") - interval '2 days', o.product_id
FROM _ord o
JOIN _tb b ON b.product_id = o.product_id AND b.bucket = o.bucket
JOIN "ShiftTasks" t ON t."Id" = b.task_id
GROUP BY o.id, o.rn, o.product_id;

UPDATE "ShiftTasks" t SET "OrderId" = o.id
FROM _tb b JOIN _ord o ON o.product_id = b.product_id AND o.bucket = b.bucket
WHERE t."Id" = b.task_id;

-- Заказчик заказа отличается от компании типа — карточка задания покажет предупреждение (PZP-23)
UPDATE "Orders" SET "Customer" = 'ООО «Хозтовары-Опт»'
WHERE "Id" = (SELECT "Id" FROM "Orders" WHERE "Status" = 0 ORDER BY "Number" LIMIT 1);

INSERT INTO "Orders" ("Id","Number","OrderDate","DueDate","Quantity","Status","Note","Customer","CreatedAt","ProductId")
SELECT gen_random_uuid(), v.num, c.t0 - v.ago * interval '1 day', c.t0 - v.due * interval '1 day', v.qty, v.status,
       v.note, v.customer, c.t0 - v.ago * interval '1 day', (SELECT "Id" FROM "Products" WHERE "FullArticle" = v.art)
FROM _cfg c,
     (VALUES ('З-900', 20, 5, 5000,  2, 'Отменён заказчиком',                   'АО «Молочный двор»',    'КП38.К'),
             ('З-901',  1, -14, 12000, 0, 'Новый заказ — задания ещё не созданы', 'ООО «Мебель-Комплект»', 'ВТ20.Н'))
       v(num, ago, due, qty, status, note, customer, art);

-- ============================================================
-- Телеметрия: ppc точек на каждый датчик на каждый цикл, по фазам цикла
-- (prio — какие фазы берутся при ppc < 6; frac — доля длительности цикла, NULL — конец литья)
-- ============================================================
DO $$ BEGIN RAISE NOTICE 'Телеметрия...'; END $$;

-- closed/inj/opened — дискретные входы; screw/platen — положение шнека и платформы, мВ
-- (screw NULL — конец литья: шнек в крайнем положении = подушка цикла)
CREATE TEMP TABLE _phase (k int, prio int, frac numeric, closed boolean, inj boolean, opened boolean,
                          screw numeric, platen numeric);
INSERT INTO _phase VALUES
  (1, 1, 0.00, true,  false, false, 4200,  350),   -- смыкание
  (2, 4, 0.04, true,  true,  false, 4150,  350),   -- начало литья
  (3, 2, NULL, true,  false, false, NULL,  350),   -- конец литья
  (4, 5, 0.60, true,  false, false, 3900,  350),   -- середина охлаждения (шнек набрал дозу)
  (5, 6, 0.92, false, false, false, 4200, 2600),   -- начало раскрытия
  (6, 3, 1.00, false, false, true,  4200, 4800);   -- раскрытие

-- Справочник потоков для всех пар «ТПА × сигнал» до основного цикла вставки (PZP-39).
INSERT INTO "TelemetryStreams" ("ImmId", "ParameterName")
SELECT DISTINCT c."ImmId", s.name
FROM "ImmCycles" c
CROSS JOIN (VALUES ('MoldClosed'), ('Injection'), ('MoldOpened'), ('InjectionPosition'), ('MoldPosition')) s(name)
ON CONFLICT ("ImmId", "ParameterName") DO NOTHING;

-- Пачками «ТПА × сутки» (~55 тыс. строк): FK Telemetry.StreamId → TelemetryStreams копит отложенную проверку
-- на каждую вставленную строку до конца оператора — одним INSERT на ~10 млн строк postgres с лимитом 384 МБ убивает OOM.
DO $$
DECLARE r record;
BEGIN
  FOR r IN SELECT DISTINCT "ImmId" AS imm, date_trunc('day', "StartTime") AS d FROM "ImmCycles" ORDER BY 1, 2 LOOP
    -- boolean — в ValueText ("true"/"false"), как пишет StoreTelemetryDataHandler; float — в ValueNumeric
    INSERT INTO "Telemetry" ("StreamId","Timestamp","ValueNumeric","ValueText")
    SELECT st."Id",
           CASE WHEN ph.frac IS NULL THEN c."InjectionStartTime" + c."InjectionDurationMs" * interval '1 millisecond'
                ELSE c."StartTime" + ph.frac * c."DurationSeconds" * interval '1 second' END,
           CASE s.name
             WHEN 'InjectionPosition' THEN round(COALESCE(ph.screw + random() * 20 - 10, c."Cushion")::numeric, 1)
             WHEN 'MoldPosition'      THEN round((ph.platen + random() * 20 - 10)::numeric, 1)
           END,
           CASE s.name
             WHEN 'MoldClosed' THEN ph.closed::text
             WHEN 'Injection'  THEN ph.inj::text
             WHEN 'MoldOpened' THEN ph.opened::text
           END
    FROM "ImmCycles" c
    CROSS JOIN (SELECT * FROM _phase WHERE prio <= (SELECT ppc FROM _cfg)) ph
    CROSS JOIN (VALUES ('MoldClosed'), ('Injection'), ('MoldOpened'), ('InjectionPosition'), ('MoldPosition')) s(name)
    JOIN "TelemetryStreams" st ON st."ImmId" = c."ImmId" AND st."ParameterName" = s.name
    WHERE c."ImmId" = r.imm AND c."StartTime" >= r.d AND c."StartTime" < r.d + interval '1 day'
      AND c."EndTime" IS NOT NULL
    ON CONFLICT ("StreamId", "Timestamp") DO NOTHING;
  END LOOP;
END $$;

-- Пульс приложения = t0: утилита DemoTools берёт отсюда t0, API при старте закроет открытые статусы
-- записью Offline сразу после t0
INSERT INTO "AppHeartbeat" ("Id","LastHeartbeatAt") SELECT 1, t0 FROM _cfg
ON CONFLICT ("Id") DO UPDATE SET "LastHeartbeatAt" = EXCLUDED."LastHeartbeatAt";

ANALYZE;

SELECT i."Name",
       (SELECT count(*) FROM "ShiftTasks" t WHERE t."ImmId" = i."Id")                     AS tasks,
       (SELECT count(*) FROM "ShiftTasks" t WHERE t."ImmId" = i."Id" AND t."Status" = 0)  AS planned,
       (SELECT count(*) FROM "ShiftTasks" t WHERE t."ImmId" = i."Id" AND t."Status" = 1)  AS issued,
       (SELECT count(*) FROM "ImmCycles" c WHERE c."ImmId" = i."Id")                      AS cycles,
       (SELECT count(*) FROM "ImmStatusHistory" h WHERE h."ImmId" = i."Id")               AS statuses,
       (SELECT count(*) FROM "Events" e WHERE e."ImmId" = i."Id")                         AS downtimes
FROM "Imms" i ORDER BY i."Name";
