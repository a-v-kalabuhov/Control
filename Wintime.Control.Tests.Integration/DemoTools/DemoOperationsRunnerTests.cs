using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Constants;
using Wintime.Control.Core.DTOs.ShiftStaffing;
using Wintime.Control.Core.Entities;
using Wintime.Control.Core.Enums;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.DemoTools;
using Wintime.Control.DemoTools.Running;
using Wintime.Control.DemoTools.Time;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;
using TaskStatus = Wintime.Control.Core.Enums.TaskStatus;

namespace Wintime.Control.Tests.Integration.DemoTools;

/// <summary>
/// Мини-набор: 2 ТПА, история с 08:00 МСК 8.12 до t0 = 12:00 МСК 10.12, задания с циклами, одно окно
/// Offline в дневной смене 9.12. Ночь 9.12 — последняя завершённая, поэтому позиция 2 — бригада shiftlead.
/// </summary>
[Collection("Integration")]
public class DemoOperationsRunnerTests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime HistoryStart = new(2026, 12, 8, 5, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OfflineFrom = new(2026, 12, 9, 7, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OfflineTo = OfflineFrom.AddHours(1);

    [Fact]
    public async Task Run_ClosesPastShiftsLeavesPendingForShiftLeadStaffsCurrentAndRejectsRerun()
    {
        await using var database = await IntegrationPostgresServer.CreateLatestDatabaseAsync();
        await using var provider = new ServiceCollection()
            .AddDemoTools(database.ConnectionString, new DemoRunOptions(PastSubstitutions: 1, FutureSubstitutions: 1))
            .BuildServiceProvider();
        var shiftLeadId = await SeedMiniDatasetAsync(provider);

        await provider.GetRequiredService<DemoOperationsRunner>().RunAsync(CancellationToken.None);

        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var items = await db.ShiftPlanItems.AsNoTracking()
            .Include(i => i.Day).Include(i => i.Closure).Include(i => i.OperatorAssignments)
            .ToListAsync();
        ShiftPlanItem Item(int day, int position) =>
            items.Single(i => i.Day.ShiftDate == new DateOnly(2026, 12, day) && i.Position == position);
        var activeImmIds = await db.Imms.Where(i => i.IsActive).Select(i => i.Id).ToListAsync();

        // 8.12 день/ночь и 9.12 день закрыты сервером
        new[] { Item(8, 1), Item(8, 2), Item(9, 1) }.Should()
            .OnlyContain(i => i.Closure != null && i.Closure.State == ShiftClosureState.Closed);

        // Ночь 9.12 — pending бригады shiftlead: состав есть, черновика нет, explicit-старшего нет
        var pending = Item(9, 2);
        pending.Closure.Should().BeNull();
        pending.OperatorAssignments.Should().NotBeEmpty();
        pending.ShiftLeadId.Should().BeNull();

        // Текущая смена укомплектована по умолчанию, на одном ТПА пара; ближайшая смена shiftlead пустая
        var current = Item(10, 1);
        current.OperatorAssignments.Should().OnlyContain(a => a.UnassignedAt == null);
        current.OperatorAssignments.Select(a => a.ImmId).Distinct().Should().BeEquivalentTo(activeImmIds);
        current.OperatorAssignments.GroupBy(a => a.ImmId).Should().Contain(g => g.Count() == 2);
        Item(10, 2).OperatorAssignments.Should().BeEmpty();

        // Σ долей = автоматический выпуск; при Offline ручной выпуск = автоматическому
        var entries = await db.ShiftClosureEntries.AsNoTracking().Include(e => e.OutputShares).ToListAsync();
        entries.Should().NotBeEmpty();
        entries.Should().OnlyContain(e => e.OutputShares.Sum(s => s.Quantity) == e.AutomaticOutputQuantity);
        entries.Should().Contain(e => e.IsManualFallbackRequired && e.AutomaticOutputQuantity > 0
            && e.ManualGoodQuantity == e.AutomaticOutputQuantity && e.ManualDefectQuantity == 0);

        // Ничего позже t0
        (await db.ShiftClosures.AnyAsync(c => c.CreatedAt > T0 || c.ClosedAt > T0)).Should().BeFalse();
        (await db.ShiftImmOperatorAssignments.AnyAsync(a => a.CreatedAt > T0)).Should().BeFalse();

        // На t0 у shiftlead ровно одна pending-смена
        provider.GetRequiredService<DemoTime>().UtcNow = T0;
        var pendingForLead = await scope.ServiceProvider.GetRequiredService<IShiftClosureService>()
            .GetPendingAsync(new StaffingCaller(shiftLeadId, IsShiftLead: true, IsManagerOrAdmin: false), CancellationToken.None);
        pendingForLead.Select(p => p.ShiftPlanItemId).Should().Equal(pending.Id);

        // Повторный запуск отклоняется
        var rerun = () => provider.GetRequiredService<DemoOperationsRunner>().RunAsync(CancellationToken.None);
        await rerun.Should().ThrowAsync<DemoToolsException>();
    }

    /// <summary>Возвращает Id пользователя shiftlead.</summary>
    private static async Task<string> SeedMiniDatasetAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        // Клон эталонной БД содержит смену по умолчанию, которую создаёт API: заменяем графиком демо
        db.Shifts.RemoveRange(await db.Shifts.ToListAsync());
        db.Shifts.AddRange(
            new Shift { StartMinutes = 480, DurationMinutes = 720, BreakStartMinutes = 840, BreakDurationMinutes = 30, TimeZoneId = "Europe/Moscow" },
            new Shift { StartMinutes = 1200, DurationMinutes = 720, BreakStartMinutes = 120, BreakDurationMinutes = 30, TimeZoneId = "Europe/Moscow" });

        await EnsureUserAsync(db, "demo-manager", DemoSeedIds.ManagerLogin, "Начальник цеха", UserRole.Manager);
        var shiftLeadId = await EnsureUserAsync(db, "demo-shiftlead", DemoSeedIds.ShiftLeadLogin, "Старший смены Тестовый", UserRole.ShiftLead);
        await EnsureUserAsync(db, DemoSeedIds.SecondCrewLeadId, null, "Ковалёв Сергей Петрович", UserRole.ShiftLead);
        var operators = DemoSeedIds.ShiftLeadCrewOperatorIds.Concat(DemoSeedIds.SecondCrewOperatorIds).ToList();
        for (var i = 0; i < operators.Count; i++)
            await EnsureUserAsync(db, operators[i], null, $"Литейщик {i + 1}", UserRole.Operator);
        db.ShiftDefaultLeads.AddRange(
            new ShiftDefaultLead { Position = 1, ShiftLeadId = DemoSeedIds.SecondCrewLeadId },
            new ShiftDefaultLead { Position = 2, ShiftLeadId = shiftLeadId });

        var template = new Template { Name = "Demo", JsonConfig = """{"device_timeout_seconds":30,"sensors":[]}""", UpdatedAt = HistoryStart };
        var imms = new[] { "ДЕМО-ТПА-01", "ДЕМО-ТПА-02" }
            .Select(name => new Wintime.Control.Core.Entities.Imm { Name = name, TemplateId = template.Id, IsActive = true }).ToList();
        var type = new ProductType { Article = "ДЕМО", Name = "Демо-изделие", IsActive = true, PackagingUnit = 100 };
        var product = new Product
        {
            ProductTypeId = type.Id, Article = "0", Name = "По умолчанию", FullArticle = "ДЕМО.0",
            PartWeightGrams = 5, RunnerWeightGrams = 2, IsActive = true
        };
        var mold = new Mold { Name = "ПФ демо", FormId = "ДЕМО-1", Cavities = 2, IsActive = true, ProductTypeId = type.Id };
        db.Templates.Add(template);
        db.Imms.AddRange(imms);
        db.ProductTypes.Add(type);
        db.Products.Add(product);
        db.Molds.Add(mold);

        foreach (var (imm, index) in imms.Select((imm, index) => (imm, index)))
        {
            var task = new ShiftTask
            {
                ImmId = imm.Id, MoldId = mold.Id, ProductId = product.Id, PlanQuantity = 100000, Cavities = 2,
                PartWeightGrams = 5, PackagingUnit = 100, Status = TaskStatus.InProgress,
                PlannedDate = new DateOnly(2026, 12, 8), PlannedSetupStartTime = new TimeOnly(8, 0),
                PlannedSetupMinutes = 30, PlannedFullCycleSeconds = 300,
                IssuedAt = HistoryStart.AddHours(-2), SetupStartedAt = HistoryStart, StartedAt = HistoryStart.AddMinutes(30),
                CreatedAt = HistoryStart.AddDays(-1)
            };
            db.ShiftTasks.Add(task);

            for (var start = task.StartedAt.Value; start.AddSeconds(280) <= T0; start = start.AddMinutes(5))
            {
                if (index == 0 && start < OfflineTo && start.AddSeconds(280) > OfflineFrom)
                    continue;
                db.ImmCycles.Add(new ImmCycle
                {
                    ImmId = imm.Id, TaskId = task.Id, MoldId = mold.Id, StartTime = start,
                    EndTime = start.AddSeconds(280), DurationSeconds = 280, Cavities = 2, IsSuccessful = true
                });
            }

            db.ImmStatusHistory.Add(new ImmStatusHistory { ImmId = imm.Id, Status = ImmStatus.Manual, ChangedAt = HistoryStart, EndedAt = task.StartedAt });
            if (index == 0)
            {
                db.ImmStatusHistory.Add(new ImmStatusHistory { ImmId = imm.Id, Status = ImmStatus.Auto, ChangedAt = task.StartedAt.Value, EndedAt = OfflineFrom });
                db.ImmStatusHistory.Add(new ImmStatusHistory { ImmId = imm.Id, Status = ImmStatus.Offline, ChangedAt = OfflineFrom, EndedAt = OfflineTo });
                db.ImmStatusHistory.Add(new ImmStatusHistory { ImmId = imm.Id, Status = ImmStatus.Auto, ChangedAt = OfflineTo, EndedAt = null });
            }
            else
            {
                db.ImmStatusHistory.Add(new ImmStatusHistory { ImmId = imm.Id, Status = ImmStatus.Auto, ChangedAt = task.StartedAt.Value, EndedAt = null });
            }
        }

        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AppHeartbeat" ("Id", "LastHeartbeatAt") VALUES (1, {T0})
            ON CONFLICT ("Id") DO UPDATE SET "LastHeartbeatAt" = EXCLUDED."LastHeartbeatAt"
            """);
        return shiftLeadId;
    }

    private static async Task<string> EnsureUserAsync(
        ControlDbContext db, string id, string? login, string fullName, UserRole role)
    {
        var user = login != null
            ? await db.Users.SingleOrDefaultAsync(u => u.UserName == login)
            : await db.Users.SingleOrDefaultAsync(u => u.Id == id);
        if (user == null)
        {
            user = new User
            {
                Id = id, UserName = login, NormalizedUserName = login?.ToUpperInvariant(),
                SecurityStamp = Guid.NewGuid().ToString(), CreatedAt = HistoryStart.AddDays(-30)
            };
            db.Users.Add(user);
        }
        user.FullName = fullName;
        user.Role = role;
        user.IsActive = true;
        return user.Id;
    }
}
