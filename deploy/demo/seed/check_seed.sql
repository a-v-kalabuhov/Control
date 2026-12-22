-- Проверки инвариантов демо-данных (deploy/demo/test-seed.ps1). Каждая строка — «проверка|нарушений»,
-- всё должно быть 0. Запускать сразу после сида и утилиты DemoTools: «будущее» в старых проверках —
-- относительно now(), в новых — относительно t0 = AppHeartbeat.LastHeartbeatAt (hb.t0).
WITH hb AS (SELECT "LastHeartbeatAt" AS t0 FROM "AppHeartbeat" WHERE "Id" = 1)
SELECT 'future_rows', (
      (SELECT count(*) FROM "ShiftTasks"
        WHERE GREATEST("IssuedAt","SetupStartedAt","MoldVerifiedAt","StartedAt","CompletedAt","ClosedAt",
                       "CreatedAt","UpdatedAt") > now()
           -- плановое начало Planned/Issued — план на будущее, оно после t0 намеренно
           OR ("Status" NOT IN (0, 1)
               AND ("PlannedDate" + COALESCE("PlannedSetupStartTime", time '00:00')) AT TIME ZONE 'Europe/Moscow' > now()))
    + (SELECT count(*) FROM "ImmCycles"        WHERE GREATEST("StartTime","EndTime","CreatedAt") > now())
    + (SELECT count(*) FROM "ImmStatusHistory" WHERE GREATEST("ChangedAt","EndedAt") > now())
    + (SELECT count(*) FROM "Events"           WHERE GREATEST("StartTime","EndTime","CreatedAt") > now())
    + (SELECT count(*) FROM "Telemetry"        WHERE "Timestamp" > now())
    -- DueDate заказа — плановая дата, может быть в будущем, поэтому здесь не проверяется
    + (SELECT count(*) FROM "Orders"           WHERE GREATEST("OrderDate","CreatedAt") > now())
    + (SELECT count(*) FROM "UnplannedRuns"    WHERE GREATEST("StartTime","ClosedAt","CreatedAt") > now()))
UNION ALL SELECT 'type_without_product', count(*) FROM "ProductTypes" pt
  WHERE NOT EXISTS (SELECT 1 FROM "Products" p WHERE p."ProductTypeId" = pt."Id")
UNION ALL SELECT 'active_type_without_active_product', count(*) FROM "ProductTypes" pt
  WHERE pt."IsActive" AND NOT EXISTS (SELECT 1 FROM "Products" p WHERE p."ProductTypeId" = pt."Id" AND p."IsActive")
UNION ALL SELECT 'full_article_clash', count(*) FROM "Products" p JOIN "ProductTypes" pt ON pt."Article" = p."FullArticle"
UNION ALL SELECT 'mold_without_type', count(*) FROM "Molds" WHERE "ProductTypeId" IS NULL
UNION ALL SELECT 'task_product_not_of_mold_type', count(*) FROM "ShiftTasks" t
  JOIN "Molds" m ON m."Id" = t."MoldId" JOIN "Products" p ON p."Id" = t."ProductId"
  WHERE p."ProductTypeId" <> m."ProductTypeId"
UNION ALL SELECT 'task_order_product_mismatch', count(*) FROM "ShiftTasks" t
  JOIN "Orders" o ON o."Id" = t."OrderId" WHERE o."ProductId" <> t."ProductId"
UNION ALL SELECT 'task_imm_incompatible', count(*) FROM "ShiftTasks" t
  WHERE EXISTS (SELECT 1 FROM "MoldCompatibleImms" c WHERE c."MoldId" = t."MoldId")
    AND NOT EXISTS (SELECT 1 FROM "MoldCompatibleImms" c WHERE c."MoldId" = t."MoldId" AND c."ImmId" = t."ImmId")
UNION ALL SELECT 'task_without_cycle_norm', count(*) FROM "ShiftTasks" WHERE COALESCE("PlannedFullCycleSeconds", 0) <= 0
UNION ALL SELECT 'task_cavities_not_positive', count(*) FROM "ShiftTasks" WHERE "Cavities" <= 0
-- ТПА останавливается по числу смыканий ⌈План/Гнёзда задания⌉, поэтому выпуск может превысить план не больше чем на гнёзда − 1
UNION ALL SELECT 'output_over_plan', count(*) FROM "ShiftTasks" t
  WHERE t."ActualQuantity" >= t."PlanQuantity" + t."Cavities"
UNION ALL SELECT 'imm_multiple_active_tasks', count(*) FROM
  (SELECT "ImmId" FROM "ShiftTasks" WHERE "Status" IN (2, 5) GROUP BY "ImmId" HAVING count(*) > 1) x
UNION ALL SELECT 'issued_without_adjuster', count(*) FROM "ShiftTasks" WHERE "Status" = 1 AND "PersonnelId" IS NULL
-- Выданное задание — у наладчика бригады, в чью смену попадает его плановое начало
UNION ALL SELECT 'issued_adjuster_not_of_crew', count(*) FROM "ShiftTasks" t
  WHERE t."Status" = 1 AND t."PersonnelId" IS DISTINCT FROM (
    SELECT CASE WHEN d."ShiftLeadId" = (SELECT "Id" FROM "Users" WHERE "UserName" = 'shiftlead')
                THEN (SELECT "Id" FROM "Users" WHERE "UserName" = 'adjuster')
                ELSE 'f3000000-0000-0000-0000-000000000002' END
    FROM "ShiftDefaultLeads" d
    WHERE d."Position" = CASE WHEN t."PlannedSetupStartTime" >= time '08:00'
                               AND t."PlannedSetupStartTime" < time '20:00' THEN 1 ELSE 2 END)
UNION ALL SELECT 'demo_adjuster_without_issued',
  CASE WHEN (SELECT count(*) FROM "ShiftTasks" t JOIN "Users" u ON u."Id" = t."PersonnelId"
             WHERE u."UserName" = 'adjuster' AND t."Status" = 1) >= 2 THEN 0 ELSE 1 END
UNION ALL SELECT 'imm_open_status_not_1', count(*) FROM "Imms" i
  WHERE (SELECT count(*) FROM "ImmStatusHistory" h WHERE h."ImmId" = i."Id" AND h."EndedAt" IS NULL) <> 1
UNION ALL SELECT 'status_overlap', count(*) FROM
  (SELECT "EndedAt", lead("ChangedAt") OVER (PARTITION BY "ImmId" ORDER BY "ChangedAt") AS nxt
   FROM "ImmStatusHistory") s
  WHERE s.nxt < COALESCE(s."EndedAt", 'infinity')
UNION ALL SELECT 'cycle_outside_task_window', count(*) FROM "ImmCycles" c JOIN "ShiftTasks" t ON t."Id" = c."TaskId"
  WHERE c."StartTime" < t."StartedAt" OR c."EndTime" > COALESCE(t."CompletedAt", now())
UNION ALL SELECT 'cycle_task_cavities_mismatch', count(*) FROM "ImmCycles" c JOIN "ShiftTasks" t ON t."Id" = c."TaskId"
  WHERE c."Cavities" <> t."Cavities"
UNION ALL SELECT 'completed_order_with_open_task', count(*) FROM "Orders" o
  JOIN "ShiftTasks" t ON t."OrderId" = o."Id" WHERE o."Status" = 1 AND t."Status" NOT IN (3, 4)
UNION ALL SELECT 'active_imm_without_recent_telemetry', count(*) FROM "Imms" i
  WHERE i."IsActive" AND NOT EXISTS
    (SELECT 1 FROM "TelemetryStreams" ts
     JOIN "Telemetry" tl ON tl."StreamId" = ts."Id"
     WHERE ts."ImmId" = i."Id" AND tl."Timestamp" > now() - interval '3 days')
UNION ALL SELECT 'no_recent_unclassified_downtime',
  CASE WHEN EXISTS (SELECT 1 FROM "Events" WHERE "ReasonId" IS NULL AND "StartTime" > now() - interval '3 hours')
       THEN 0 ELSE 1 END
UNION ALL SELECT 'too_few_orders', CASE WHEN (SELECT count(*) FROM "Orders") >= 10 THEN 0 ELSE 1 END
-- Раскладка ТПА: 6 активных машин, архивных нет
UNION ALL SELECT 'imm_layout_not_6_active',
  CASE WHEN (SELECT count(*) FROM "Imms") = 6 AND NOT EXISTS (SELECT 1 FROM "Imms" WHERE NOT "IsActive")
       THEN 0 ELSE 1 END
-- История статусов начинается в 08:00 МСК 30 заводских суток назад
UNION ALL SELECT 'history_not_about_30_days',
  CASE WHEN (SELECT min("ChangedAt") FROM "ImmStatusHistory") BETWEEN now() - interval '31 days' AND now() - interval '29 days'
       THEN 0 ELSE 1 END
UNION ALL SELECT 'type_without_company_or_packaging', count(*) FROM "ProductTypes"
  WHERE "IsActive" AND (COALESCE("Company", '') = '' OR COALESCE("PackagingUnit", 0) <= 0)
UNION ALL SELECT 'task_packaging_not_copied', count(*) FROM "ShiftTasks" t
  JOIN "Products" p ON p."Id" = t."ProductId" JOIN "ProductTypes" pt ON pt."Id" = p."ProductTypeId"
  WHERE t."PackagingUnit" IS DISTINCT FROM pt."PackagingUnit"
-- Копия рецепта: те же материалы и проценты, что у изделия, исходный материал = текущий
UNION ALL SELECT 'task_recipe_copy_mismatch', count(*) FROM "ShiftTasks" t
  WHERE (SELECT count(*) FROM "ProductRecipeIngredients" pr WHERE pr."ProductId" = t."ProductId")
        <> (SELECT count(*) FROM "ShiftTaskRecipeIngredients" r WHERE r."ShiftTaskId" = t."Id")
     OR EXISTS (SELECT 1 FROM "ShiftTaskRecipeIngredients" r
                WHERE r."ShiftTaskId" = t."Id"
                  AND (r."OriginalMaterialId" <> r."MaterialId"
                       OR NOT EXISTS (SELECT 1 FROM "ProductRecipeIngredients" pr
                                      WHERE pr."ProductId" = t."ProductId" AND pr."MaterialId" = r."MaterialId"
                                        AND pr."Percent" = r."Percent")))
-- На каждом ТПА план (Planned) уходит дальше чем на 25 суток после t0
UNION ALL SELECT 'imm_without_planned_month', count(*) FROM "Imms" i
  WHERE i."IsActive" AND NOT EXISTS (SELECT 1 FROM "ShiftTasks" t
    WHERE t."ImmId" = i."Id" AND t."Status" = 0
      AND (t."PlannedDate" + t."PlannedSetupStartTime") AT TIME ZONE 'Europe/Moscow'
          > (SELECT t0 FROM hb) + interval '25 days')
-- Конфликт плана (ADR-0022): одна ПФ на двух ТПА с пересечением планов больше 20 мин
UNION ALL SELECT 'no_mold_plan_conflict', CASE WHEN EXISTS (
    WITH w AS (
      SELECT "Id", "ImmId", "MoldId",
             ("PlannedDate" + COALESCE("PlannedSetupStartTime", time '08:00')) AT TIME ZONE 'Europe/Moscow' AS s,
             ("PlannedDate" + COALESCE("PlannedSetupStartTime", time '08:00')) AT TIME ZONE 'Europe/Moscow'
               + "PlannedSetupMinutes" * interval '1 minute'
               + ceil("PlanQuantity"::numeric / "Cavities") * "PlannedFullCycleSeconds" * interval '1 second' AS e
      FROM "ShiftTasks" WHERE "Status" IN (0, 1))
    SELECT 1 FROM w a JOIN w b ON a."MoldId" = b."MoldId" AND a."ImmId" <> b."ImmId" AND a."Id" < b."Id"
    WHERE LEAST(a.e, b.e) - GREATEST(a.s, b.s) > interval '20 minutes') THEN 0 ELSE 1 END
-- Наложение плановых заданий на одном ТПА больше 20 мин
UNION ALL SELECT 'no_imm_plan_overlap', CASE WHEN EXISTS (
    WITH w AS (
      SELECT "Id", "ImmId",
             ("PlannedDate" + COALESCE("PlannedSetupStartTime", time '08:00')) AT TIME ZONE 'Europe/Moscow' AS s,
             ("PlannedDate" + COALESCE("PlannedSetupStartTime", time '08:00')) AT TIME ZONE 'Europe/Moscow'
               + "PlannedSetupMinutes" * interval '1 minute'
               + ceil("PlanQuantity"::numeric / "Cavities") * "PlannedFullCycleSeconds" * interval '1 second' AS e
      FROM "ShiftTasks" WHERE "Status" IN (0, 1))
    SELECT 1 FROM w a JOIN w b ON a."ImmId" = b."ImmId" AND a."Id" < b."Id"
    WHERE LEAST(a.e, b.e) - GREATEST(a.s, b.s) > interval '20 minutes') THEN 0 ELSE 1 END
-- Окно без связи посреди выпуска задания (в рапорте нужен ручной ввод выпуска)
UNION ALL SELECT 'no_offline_inside_task', CASE WHEN EXISTS (
    SELECT 1 FROM "ImmStatusHistory" h
    WHERE h."Status" = 'Offline' AND h."EndedAt" IS NOT NULL
      AND EXISTS (SELECT 1 FROM "ShiftTasks" t WHERE t."ImmId" = h."ImmId"
                    AND t."StartedAt" < h."ChangedAt" AND COALESCE(t."CompletedAt", 'infinity') > h."EndedAt"))
  THEN 0 ELSE 1 END
-- Две бригады: ровно две позиции старших по умолчанию, одна из них — shiftlead
UNION ALL SELECT 'default_leads_not_two_crews',
  CASE WHEN (SELECT count(*) FROM "ShiftDefaultLeads") = 2
        AND (SELECT count(*) FROM "ShiftDefaultLeads" d JOIN "Users" u ON u."Id" = d."ShiftLeadId"
             WHERE u."UserName" = 'shiftlead') = 1
       THEN 0 ELSE 1 END
UNION ALL SELECT 'heartbeat_not_t0',
  CASE WHEN (SELECT t0 FROM hb) <= now() THEN 0 ELSE 1 END
-- ===== Операционный слой смен (утилита DemoTools); время — от hb.t0, не от now() =====
-- Каждая завершённая к t0 смена истории материализована
UNION ALL SELECT 'past_shift_not_materialized', count(*) FROM
  generate_series((SELECT min("ChangedAt") FROM "ImmStatusHistory"), (SELECT t0 FROM hb) - interval '12 hours',
                  interval '12 hours') g(s)
  WHERE NOT EXISTS (SELECT 1 FROM "ShiftPlanItems" i WHERE i."StartAtUtc" = g.s)
-- Закрыты все завершённые смены, кроме одной (pending)
UNION ALL SELECT 'ended_shift_open_not_exactly_one', abs(1 - (SELECT count(*) FROM "ShiftPlanItems" i
  LEFT JOIN "ShiftClosures" c ON c."ShiftPlanItemId" = i."Id"
  WHERE i."EndAtUtc" <= (SELECT t0 FROM hb) AND (c."Id" IS NULL OR c."State" <> 1)))
-- Эффективный старший pending — shiftlead
UNION ALL SELECT 'pending_lead_not_shiftlead', count(*) FROM "ShiftPlanItems" i
  LEFT JOIN "ShiftClosures" c ON c."ShiftPlanItemId" = i."Id"
  LEFT JOIN "ShiftDefaultLeads" d ON d."Position" = i."Position"
  WHERE i."EndAtUtc" <= (SELECT t0 FROM hb) AND (c."Id" IS NULL OR c."State" <> 1)
    AND COALESCE(i."ShiftLeadId", d."ShiftLeadId") IS DISTINCT FROM (SELECT "Id" FROM "Users" WHERE "UserName" = 'shiftlead')
-- Pending готова к живому закрытию: черновика нет, литейщики назначены
UNION ALL SELECT 'pending_has_draft_or_no_operators', count(*) FROM "ShiftPlanItems" i
  LEFT JOIN "ShiftClosures" c ON c."ShiftPlanItemId" = i."Id"
  WHERE i."EndAtUtc" <= (SELECT t0 FROM hb) AND (c."Id" IS NULL OR c."State" <> 1)
    AND (c."Id" IS NOT NULL
         OR NOT EXISTS (SELECT 1 FROM "ShiftImmOperatorAssignments" a WHERE a."ShiftPlanItemId" = i."Id"))
-- В текущей смене на каждом активном ТПА есть литейщик с границей по умолчанию
UNION ALL SELECT 'current_shift_imm_without_operator', count(*) FROM "Imms" m
  WHERE m."IsActive" AND NOT EXISTS (SELECT 1 FROM "ShiftImmOperatorAssignments" a
    JOIN "ShiftPlanItems" i ON i."Id" = a."ShiftPlanItemId"
    WHERE a."ImmId" = m."Id" AND a."UnassignedAt" IS NULL
      AND i."StartAtUtc" <= (SELECT t0 FROM hb) AND i."EndAtUtc" > (SELECT t0 FROM hb))
-- Будущие смены (в том числе ближайшая смена shiftlead) без назначений
UNION ALL SELECT 'future_shift_with_assignments', count(*) FROM "ShiftImmOperatorAssignments" a
  JOIN "ShiftPlanItems" i ON i."Id" = a."ShiftPlanItemId" WHERE i."StartAtUtc" > (SELECT t0 FROM hb)
UNION ALL SELECT 'closed_closure_without_entries', count(*) FROM "ShiftClosures" c
  WHERE c."State" = 1 AND NOT EXISTS (SELECT 1 FROM "ShiftClosureEntries" e WHERE e."ShiftClosureId" = c."Id")
-- Σ долей литейщиков = автоматический выпуск строки (orphan = 0)
UNION ALL SELECT 'closure_shares_mismatch', count(*) FROM "ShiftClosureEntries" e
  JOIN "ShiftClosures" c ON c."Id" = e."ShiftClosureId"
  WHERE c."State" = 1 AND e."AutomaticOutputQuantity" <>
        COALESCE((SELECT sum(s."Quantity") FROM "ShiftClosureOutputShares" s WHERE s."ShiftClosureEntryId" = e."Id"), 0)
UNION ALL SELECT 'shift_rows_after_t0',
    (SELECT count(*) FROM "ShiftClosures" WHERE GREATEST("CreatedAt", "ClosedAt") > (SELECT t0 FROM hb))
  + (SELECT count(*) FROM "ShiftImmOperatorAssignments" WHERE GREATEST("CreatedAt", "UpdatedAt") > (SELECT t0 FROM hb));
