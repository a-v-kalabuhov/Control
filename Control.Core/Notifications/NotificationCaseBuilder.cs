using Control.Core.Enums;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Core.Notifications;

/// <summary>MUN-09: превращает факты цеха в случаи уведомлений. Условия — спека «События и адресаты».</summary>
public static class NotificationCaseBuilder
{
    public static IReadOnlyList<NotificationCase> Build(NotificationFacts facts, NotificationRules rules, DateTime nowUtc) =>
        facts.Tasks.SelectMany(TaskCases)
            .Concat(facts.Downtimes.Select(DowntimeCase))
            .Concat(OfflineCases(facts, rules, nowUtc))
            .Concat(facts.UnplannedRuns.Select(UnplannedCase))
            .Where(c => c.OccurredAt >= rules.HorizonUtc)
            .ToList();

    public static string TaskIssuedKey(Guid taskId, DateTime issuedAt) => $"issued:{taskId:N}:{issuedAt.Ticks}";

    public static string PlanReachedKey(Guid taskId, int plan) => $"plan:{taskId:N}:{plan}";

    public static string SetupOutputKey(Guid taskId, DateTime setupStartedAt) =>
        $"setup:{taskId:N}:{setupStartedAt.Ticks}";

    private static IEnumerable<NotificationCase> TaskCases(NotificationTaskFact t)
    {
        var text = Label(t.ImmName, t.ProductLabel);

        if (t.Status == TaskStatus.Issued && t.IssuedAt is DateTime issuedAt && !string.IsNullOrEmpty(t.PersonnelId))
        {
            yield return new(NotificationType.TaskIssued, TaskIssuedKey(t.TaskId, issuedAt), null, t.ImmId, t.TaskId,
                issuedAt, text, t.PersonnelId, ToLead: false, ToManagers: false);
        }

        if (t.Status == TaskStatus.InProgress && t.PlanQuantity > 0 && t.ActualQuantity >= t.PlanQuantity
            && (t.PlanReachedAt ?? t.StartedAt) is DateTime reachedAt)
        {
            yield return new(NotificationType.PlanReached, PlanReachedKey(t.TaskId, t.PlanQuantity), null, t.ImmId,
                t.TaskId, reachedAt, $"{text} · план {t.PlanQuantity} шт.", t.PersonnelId,
                ToLead: false, ToManagers: false);
        }

        if (t.Status == TaskStatus.Setup && t.SetupStartedAt is DateTime setupStartedAt
            && t.SetupOutputReachedAt is DateTime outputAt)
        {
            yield return new(NotificationType.SetupOutput, SetupOutputKey(t.TaskId, setupStartedAt), null, t.ImmId,
                t.TaskId, outputAt, text, t.PersonnelId, ToLead: false, ToManagers: true);
        }
    }

    // Простой после выполненного плана наладчику не сообщается: ему уже пришло «Выпуск выполнен».
    private static NotificationCase DowntimeCase(NotificationDowntimeFact d) =>
        new(NotificationType.Downtime, $"downtime:{d.EventId:N}", d.EventId, d.ImmId, d.TaskId, d.StartTime,
            Label(d.ImmName, d.ProductLabel), d.PlanMet && !d.HasCountedCycleAfterStart ? null : d.PersonnelId,
            ToLead: true, ToManagers: true);

    private static IEnumerable<NotificationCase> OfflineCases(NotificationFacts facts, NotificationRules rules,
        DateTime nowUtc)
    {
        foreach (var offline in facts.Offline)
        {
            // Без перезапуска сервера обрыв считается от SinceUtc, после него — только то, что сервер видел сам.
            var observedSince = offline.SinceUtc > rules.WatchStartedAtUtc ? offline.SinceUtc : rules.WatchStartedAtUtc;
            if (nowUtc - observedSince < rules.OfflineDelay)
                continue;

            var task = facts.Tasks.FirstOrDefault(t =>
                t.ImmId == offline.ImmId && (t.Status == TaskStatus.Setup || t.Status == TaskStatus.InProgress));
            if (task is null)
                continue;

            var taskStartedAt = task.SetupStartedAt ?? task.StartedAt;
            var occurredAt = taskStartedAt > offline.SinceUtc ? taskStartedAt.Value : offline.SinceUtc;

            yield return new(NotificationType.ConnectionLost, $"offline:{offline.ImmId:N}:{offline.SinceUtc.Ticks}", null,
                offline.ImmId, task.TaskId, occurredAt, Label(task.ImmName, task.ProductLabel), task.PersonnelId,
                ToLead: true, ToManagers: true);
        }
    }

    private static NotificationCase UnplannedCase(NotificationUnplannedFact r) =>
        new(NotificationType.UnplannedRun, $"unplanned:{r.RunId:N}", r.RunId, r.ImmId, null, r.StartTime, r.ImmName,
            null, ToLead: true, ToManagers: true);

    private static string Label(string immName, string? productLabel) =>
        string.IsNullOrEmpty(productLabel) ? immName : $"{immName} · {productLabel}";
}
