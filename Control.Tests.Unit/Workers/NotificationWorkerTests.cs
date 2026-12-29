using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Infrastructure.Notifications;
using Control.Infrastructure.Workers;
using Control.Shared.Settings;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Unit.Workers;

public class NotificationWorkerTests
{
    // Очистка и сверка начинают с чтения настроек: по числу чтений видно, дошёл ли проход до сверки.
    private readonly INotificationSettingsService _settings = Substitute.For<INotificationSettingsService>();

    private NotificationWorker BuildWorker()
    {
        var options = Options.Create(new NotificationWorkerSettings());
        var scopeFactory = new ServiceCollection()
            .AddScoped(_ => new NotificationReconciler(null!, null!, _settings, null!, options))
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        return new NotificationWorker(scopeFactory, options, NullLogger<NotificationWorker>.Instance);
    }

    [Fact]
    public async Task RunOnce_CleanupFails_StillReconciles()
    {
        var reconcile = new InvalidOperationException("сверка");
        _settings.GetAsync(Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromException<NotificationSettings>(new TimeoutException("очистка")),
            _ => Task.FromException<NotificationSettings>(reconcile));

        var act = () => BuildWorker().RunOnceAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(reconcile);
    }

    [Fact]
    public async Task RunOnce_CancelledDuringCleanup_DoesNotReconcile()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _settings.GetAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromCanceled<NotificationSettings>(cts.Token));

        var act = () => BuildWorker().RunOnceAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await _settings.Received(1).GetAsync(Arg.Any<CancellationToken>());
    }
}
