using FluentAssertions;
using Control.Core.Entities;
using Control.Core.Exceptions;
using Xunit;

namespace Control.Tests.Unit.Entities;

public class NotificationSettingsTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 7, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void New_IsSingletonWithDefaults()
    {
        var s = new NotificationSettings();

        s.Id.Should().Be(NotificationSettings.SingletonId);
        s.RetentionDays.Should().Be(90);
        s.SetupOutputThresholdMinutes.Should().Be(30);
        s.CasesFrom.Should().BeNull();
        s.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void Update_Valid_SetsValuesAndAudit()
    {
        var s = new NotificationSettings();

        s.Update(30, 45, "user-1", Now);

        s.RetentionDays.Should().Be(30);
        s.SetupOutputThresholdMinutes.Should().Be(45);
        s.UpdatedAt.Should().Be(Now);
        s.UpdatedById.Should().Be("user-1");
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(365, 240)]
    public void Update_Boundaries_Accepted(int retention, int threshold)
    {
        var s = new NotificationSettings();

        s.Update(retention, threshold, null, Now);

        s.RetentionDays.Should().Be(retention);
        s.SetupOutputThresholdMinutes.Should().Be(threshold);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public void Update_RetentionOutOfRange_ThrowsAndKeepsValues(int retention)
    {
        var s = new NotificationSettings();

        var act = () => s.Update(retention, 30, "user-1", Now);

        act.Should().Throw<DomainException>()
            .WithMessage("Срок хранения уведомлений должен быть от 1 до 365 дней");
        s.RetentionDays.Should().Be(90);
        s.UpdatedAt.Should().BeNull();
    }

    [Theory]
    [InlineData(4)]
    [InlineData(241)]
    public void Update_ThresholdOutOfRange_ThrowsAndKeepsValues(int threshold)
    {
        var s = new NotificationSettings();

        var act = () => s.Update(30, threshold, "user-1", Now);

        act.Should().Throw<DomainException>()
            .WithMessage("Порог выпуска в наладке должен быть от 5 до 240 минут");
        s.RetentionDays.Should().Be(90);
        s.SetupOutputThresholdMinutes.Should().Be(30);
        s.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void HorizonUtc_WithoutCasesFrom_IsRetentionBoundary()
    {
        new NotificationSettings().HorizonUtc(Now).Should().Be(Now.AddDays(-90));
    }

    [Fact]
    public void HorizonUtc_RecentCasesFrom_Wins()
    {
        var s = new NotificationSettings { CasesFrom = Now.AddHours(-1) };

        s.HorizonUtc(Now).Should().Be(Now.AddHours(-1));
    }

    [Fact]
    public void Update_RetentionIncreased_MovesCasesFromToOldBoundary()
    {
        var s = new NotificationSettings { RetentionDays = 5, CasesFrom = Now.AddDays(-100) };

        s.Update(90, 30, null, Now);

        s.CasesFrom.Should().Be(Now.AddDays(-5));
    }

    [Fact]
    public void Update_RetentionIncreased_RecentCasesFrom_IsKept()
    {
        var s = new NotificationSettings { RetentionDays = 5, CasesFrom = Now.AddHours(-1) };

        s.Update(90, 30, null, Now);

        s.CasesFrom.Should().Be(Now.AddHours(-1));
    }

    [Fact]
    public void Update_RetentionDecreased_KeepsCasesFrom()
    {
        var s = new NotificationSettings { CasesFrom = Now.AddDays(-100) };

        s.Update(5, 30, null, Now);

        s.CasesFrom.Should().Be(Now.AddDays(-100));
    }
}
