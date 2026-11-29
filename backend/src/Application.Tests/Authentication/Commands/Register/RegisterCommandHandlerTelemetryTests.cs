using Application.Features.Authentication.Commands.Register;
using FluentAssertions;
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
}
