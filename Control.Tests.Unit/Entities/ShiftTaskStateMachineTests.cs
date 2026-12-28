using FluentAssertions;
using Control.Core.Entities;
using Control.Core.Exceptions;
using Xunit;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Unit.Entities;

/// <summary>
/// Тесты конечного автомата задания, перенесённого из контроллера в сущность:
/// Planned → Issued → Setup → InProgress → Completed → Closed.
/// </summary>
public class ShiftTaskStateMachineTests
{
    private static ShiftTask NewTask(EntityTaskStatus status, int plan = 100) =>
        new() { Status = status, PlanQuantity = plan, PersonnelId = "adj-1" };

    // ── Успешные переходы ────────────────────────────────────────────────────

    [Fact]
    public void Issue_FromPlanned_MovesToIssued()
    {
        var task = NewTask(EntityTaskStatus.Planned);

        task.Issue();

        task.Status.Should().Be(EntityTaskStatus.Issued);
        task.IssuedAt.Should().NotBeNull();
    }

    [Fact]
    public void StartSetup_FromIssued_MovesToSetup()
    {
        var task = NewTask(EntityTaskStatus.Issued);

        task.StartSetup();

        task.Status.Should().Be(EntityTaskStatus.Setup);
        task.SetupStartedAt.Should().NotBeNull();
    }

    [Fact]
    public void CompleteSetup_FromSetup_MovesToInProgress()
    {
        var task = NewTask(EntityTaskStatus.Setup);

        task.CompleteSetup();

        task.Status.Should().Be(EntityTaskStatus.InProgress);
        task.StartedAt.Should().NotBeNull();
    }

    [Fact]
    public void CancelSetup_FromSetup_ReturnsToIssuedAndResetsMarks()
    {
        var task = NewTask(EntityTaskStatus.Setup);
        task.SetupStartedAt = DateTime.UtcNow;
        task.MoldVerifiedAt = DateTime.UtcNow;

        task.CancelSetup();

        task.Status.Should().Be(EntityTaskStatus.Issued);
        task.SetupStartedAt.Should().BeNull();
        task.MoldVerifiedAt.Should().BeNull();
    }

    [Fact]
    public void VerifyMold_FromSetup_SetsMarkWithoutChangingStatus()
    {
        var task = NewTask(EntityTaskStatus.Setup);

        task.VerifyMold();

        task.Status.Should().Be(EntityTaskStatus.Setup);
        task.MoldVerifiedAt.Should().NotBeNull();
    }

    [Fact]
    public void Complete_FromInProgress_MovesToCompleted()
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        task.Complete(actualQuantity: 100, completionReason: null);

        task.Status.Should().Be(EntityTaskStatus.Completed);
        task.ActualQuantity.Should().Be(100);
        task.CompletedAt.Should().NotBeNull();
        task.CloseReason.Should().BeNull();
    }

    [Fact]
    public void Complete_WithShortfall_RecordsCompletionReason()
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        task.Complete(actualQuantity: 80, completionReason: "Брак пресс-формы");

        task.CloseReason.Should().Be("Брак пресс-формы");
    }

    [Fact]
    public void Complete_OnPlan_IgnoresCompletionReason()
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        task.Complete(actualQuantity: 100, completionReason: "не должно записаться");

        task.CloseReason.Should().BeNull();
    }

    [Fact]
    public void Close_FromAnyStatus_MovesToClosed()
    {
        var task = NewTask(EntityTaskStatus.Completed);

        task.Close(closeReason: "Конец смены");

        task.Status.Should().Be(EntityTaskStatus.Closed);
        task.ClosedAt.Should().NotBeNull();
        task.CloseReason.Should().Be("Конец смены");
    }

    // ── PZP-08: увеличение плана в работе ────────────────────────────────────

    [Fact]
    public void AddPlannedQuantity_FromInProgress_IncreasesPlanWithoutChangingStatus()
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        task.AddPlannedQuantity(10);

        task.PlanQuantity.Should().Be(110);
        task.Status.Should().Be(EntityTaskStatus.InProgress);
    }

    [Fact]
    public void AddPlannedQuantity_MultipleCalls_Accumulate()
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        task.AddPlannedQuantity(10);
        task.AddPlannedQuantity(5);

        task.PlanQuantity.Should().Be(115);
    }

    [Theory]
    [InlineData(EntityTaskStatus.Planned)]
    [InlineData(EntityTaskStatus.Issued)]
    [InlineData(EntityTaskStatus.Setup)]
    [InlineData(EntityTaskStatus.Completed)]
    [InlineData(EntityTaskStatus.Closed)]
    public void AddPlannedQuantity_FromNonInProgress_Throws(EntityTaskStatus status)
    {
        var task = NewTask(status, plan: 100);

        var act = () => task.AddPlannedQuantity(10);

        act.Should().Throw<DomainException>();
        task.PlanQuantity.Should().Be(100); // план не изменился
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void AddPlannedQuantity_WithNonPositiveDelta_Throws(int delta)
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        var act = () => task.AddPlannedQuantity(delta);

        act.Should().Throw<DomainException>();
        task.PlanQuantity.Should().Be(100);
    }

    // ── Недопустимые переходы → DomainException ──────────────────────────────

    [Theory]
    [InlineData(EntityTaskStatus.Issued)]
    [InlineData(EntityTaskStatus.Setup)]
    [InlineData(EntityTaskStatus.InProgress)]
    [InlineData(EntityTaskStatus.Completed)]
    [InlineData(EntityTaskStatus.Closed)]
    public void Issue_FromNonPlanned_Throws(EntityTaskStatus status)
    {
        var task = NewTask(status);

        var act = () => task.Issue();

        act.Should().Throw<DomainException>();
        task.Status.Should().Be(status); // статус не изменился
    }

    [Fact]
    public void StartSetup_FromPlanned_Throws()
    {
        var task = NewTask(EntityTaskStatus.Planned);

        var act = () => task.StartSetup();

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void CompleteSetup_FromIssued_Throws()
    {
        var task = NewTask(EntityTaskStatus.Issued);

        var act = () => task.CompleteSetup();

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void Complete_FromSetup_Throws()
    {
        var task = NewTask(EntityTaskStatus.Setup);

        var act = () => task.Complete(actualQuantity: 100, completionReason: null);

        act.Should().Throw<DomainException>();
    }

    // ── PZP-05: брак при завершении ──────────────────────────────────────────

    [Fact]
    public void Complete_WithDefectInRange_StoresDefect()
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        task.Complete(actualQuantity: 100, completionReason: null, defectQuantity: 20);

        task.DefectQuantity.Should().Be(20);
        task.Status.Should().Be(EntityTaskStatus.Completed);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Complete_WithDefectOutOfRange_Throws(int defect)
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        var act = () => task.Complete(actualQuantity: 100, completionReason: null, defectQuantity: defect);

        act.Should().Throw<DomainException>();
        task.Status.Should().Be(EntityTaskStatus.InProgress); // статус не сменился
    }

    [Fact]
    public void Complete_WithoutDefect_KeepsDefectZero()
    {
        var task = NewTask(EntityTaskStatus.InProgress, plan: 100);

        task.Complete(actualQuantity: 100, completionReason: null);

        task.DefectQuantity.Should().Be(0);
    }

    // ── BL-21: завершение наладки задним числом ──────────────────────────────

    private static readonly DateTime Now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

    private static ShiftTask TaskInSetup(DateTime setupStartedAt)
    {
        var task = NewTask(EntityTaskStatus.Setup);
        task.SetupStartedAt = setupStartedAt;
        return task;
    }

    [Fact]
    public void CompleteSetup_WithPastTime_SetsStartedAtToThatTime()
    {
        var task = TaskInSetup(Now.AddHours(-1));

        task.CompleteSetup(Now.AddMinutes(-30), Now);

        task.Status.Should().Be(EntityTaskStatus.InProgress);
        task.StartedAt.Should().Be(Now.AddMinutes(-30));
    }

    [Fact]
    public void CompleteSetup_WithFutureTime_Throws()
    {
        var task = TaskInSetup(Now.AddHours(-1));

        var act = () => task.CompleteSetup(Now.AddSeconds(1), Now);

        act.Should().Throw<DomainException>().WithMessage("*не может быть в будущем*");
        task.Status.Should().Be(EntityTaskStatus.Setup);
        task.StartedAt.Should().BeNull();
    }

    [Fact]
    public void CompleteSetup_EarlierThanMinuteAfterStart_Throws()
    {
        var task = TaskInSetup(Now.AddHours(-1));

        var act = () => task.CompleteSetup(task.SetupStartedAt!.Value.AddSeconds(59), Now);

        act.Should().Throw<DomainException>().WithMessage("*раньше, чем через минуту*");
        task.Status.Should().Be(EntityTaskStatus.Setup);
    }

    [Fact]
    public void CompleteSetup_WithoutTime_AcceptsNowRightAfterStart()
    {
        var task = TaskInSetup(Now.AddSeconds(-10));

        task.CompleteSetup(null, Now);

        task.StartedAt.Should().Be(Now);
    }

    [Theory]
    [InlineData(60)]   // ровно минута после начала
    [InlineData(600)]  // ровно «сейчас»
    public void CompleteSetup_AcceptsBoundaryTime(int seconds)
    {
        var start = new DateTime(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc);
        var task = new Control.Core.Entities.ShiftTask
        {
            Status = Control.Core.Enums.TaskStatus.Setup, SetupStartedAt = start
        };

        task.CompleteSetup(start.AddSeconds(seconds), start.AddSeconds(600));

        task.StartedAt.Should().Be(start.AddSeconds(seconds));
    }

    [Theory]
    [InlineData(59)]
    [InlineData(601)]
    public void CompleteSetup_RejectsTimeOutsideBounds(int seconds)
    {
        var start = new DateTime(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc);
        var task = new Control.Core.Entities.ShiftTask
        {
            Status = Control.Core.Enums.TaskStatus.Setup, SetupStartedAt = start
        };

        var act = () => task.CompleteSetup(start.AddSeconds(seconds), start.AddSeconds(600));

        act.Should().Throw<Control.Core.Exceptions.DomainException>();
        task.Status.Should().Be(Control.Core.Enums.TaskStatus.Setup);
    }
}
