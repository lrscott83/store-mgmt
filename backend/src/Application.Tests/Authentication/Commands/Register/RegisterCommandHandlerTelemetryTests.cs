using Application.Features.Authentication.Commands.Register;
using Application.Services.Notifications;
using Domain.Entities.Notifications;
using Domain.Interfaces.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Application.Tests.Authentication.Commands.Register;

/// <summary>
/// site-funnel-metrics T1: the register handler reports a COMPLETED registration to the anonymous
/// site telemetry, and only after its single commit succeeded (D2).
/// </summary>
public class RegisterCommandHandlerTelemetryTests : RegisterCommandHandlerTestFixture
{
    [Fact]
    public async Task Handle_WhenRegistrationSucceeds_RecordsRegistrationExactlyOnce()
    {
        var handler = CreateHandler();

        var result = await handler.Handle(CreateValidCommand(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        MockSiteEventRecorder.Verify(
            x => x.RecordRegistrationAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenTheCommitSavesNothing_RecordsNothing()
    {
        MockUnitOfWork
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        var handler = CreateHandler();

        var result = await handler.Handle(CreateValidCommand(), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        MockSiteEventRecorder.Verify(
            x => x.RecordRegistrationAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheServiceFails_RecordsNothing()
    {
        SetupServiceFailure("Register.PlanLoadFailed", System.Net.HttpStatusCode.InternalServerError);
        var handler = CreateHandler();

        var result = await handler.Handle(CreateValidCommand(), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        MockSiteEventRecorder.Verify(
            x => x.RecordRegistrationAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── The notice cannot take the registration down with it ─────────────

    /// <summary>
    /// The registration notice SHORT-CIRCUITS when the facts it carries are missing (a blank store
    /// name here). The registration must still succeed and the event must still be recorded: the
    /// notice is a courtesy, the funnel counter is not part of the response's precondition.
    /// </summary>
    [Fact]
    public async Task Handle_WhenTheNotificationShortCircuits_StillSucceedsAndStillRecords()
    {
        RegisterCommand commandWithBlankStoreName = new(
            Login: "newuser",
            Password: "SecurePassword123!",
            FullName: "New User",
            CellPhone: "+1234567890",
            Email: "newuser@example.com",
            StoreName: "   ",
            Code: null);
        var handler = CreateHandler();

        var result = await handler.Handle(commandWithBlankStoreName, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        MockOwnerRegistrationNotificationService.Verify(
            x => x.NotifyAsync(It.IsAny<OwnerRegistrationNotification.OwnerRegistrationTarget>(),
                It.IsAny<CancellationToken>()),
            Times.Never,
            "an unresolvable notice target is skipped, never sent half-empty");
        MockSiteEventRecorder.Verify(
            x => x.RecordRegistrationAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// The handler calls the notice WITHOUT its own guard, so it is only safe because the service's
    /// public seam never throws — it swallows and logs its own failures. That contract is what this
    /// test pins: a throwing notification repository must not escape
    /// <see cref="OwnerRegistrationNotificationService.NotifyAsync"/>, which is why the handler can
    /// trust it and still reach the telemetry write.
    /// </summary>
    [Fact]
    public async Task OwnerRegistrationNotificationService_WhenItsRepositoryThrows_NeverThrows()
    {
        var notificationRepository = new Mock<INotificationRepository>();
        notificationRepository
            .Setup(x => x.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("notification store down"));
        var service = new OwnerRegistrationNotificationService(
            notificationRepository.Object,
            Mock.Of<ILogger<OwnerRegistrationNotificationService>>());
        var target = new OwnerRegistrationNotification.OwnerRegistrationTarget(
            "New User", "+1234567890", "New Store");

        Func<Task> act = () => service.NotifyAsync(target, CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    // ── Ordering: the event is the LAST write of the request ─────────────

    /// <summary>
    /// Ordering, pinned from the interaction order rather than from a forced exception: the commit
    /// comes first, then the courtesy notice (it commits on the SAME scoped unit of work), and the
    /// telemetry event is the last write. Recording any earlier would let a later commit retry a
    /// failed telemetry insert outside the recorder's catch and turn a good registration into a 500
    /// (the T1 review finding fixed in d5246433).
    /// </summary>
    [Fact]
    public async Task Handle_WritesTheTelemetryEventLast_AfterTheCommitAndTheNotice()
    {
        var order = new List<string>();
        MockUnitOfWork
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("commit"))
            .ReturnsAsync(1);
        MockOwnerRegistrationNotificationService
            .Setup(x => x.NotifyAsync(
                It.IsAny<OwnerRegistrationNotification.OwnerRegistrationTarget>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("notice"))
            .Returns(Task.CompletedTask);
        MockSiteEventRecorder
            .Setup(x => x.RecordRegistrationAsync(It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("telemetry"))
            .Returns(Task.CompletedTask);
        var handler = CreateHandler();

        var result = await handler.Handle(CreateValidCommand(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        order.Should().Equal(new[] { "commit", "notice", "telemetry" },
            "the telemetry event is the last write of the request, after every commit that shares the scope");
        order.IndexOf("telemetry").Should().BeGreaterThan(order.IndexOf("commit"));
    }
}
