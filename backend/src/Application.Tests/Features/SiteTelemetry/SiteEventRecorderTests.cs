using Application.Abstractions.HttpContext;
using Application.Features.SiteTelemetry;
using Application.Services.SiteTelemetry;
using Application.UnitOfWorks;
using Domain.Common.Enums;
using Domain.Entities.SiteTelemetry;
using Domain.Interfaces.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Application.Tests.Features.SiteTelemetry;

/// <summary>
/// The two server-only SiteEvent kinds. Registration and login are NOT bot-filtered (D1), the hashes
/// and the device come from the existing helpers (D3), and the recorder NEVER throws (D2).
/// </summary>
public class SiteEventRecorderTests
{
    private const string DesktopUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36";

    private const string MobileUserAgent =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148 Safari/604.1";

    private const string GoogleBotUserAgent =
        "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)";

    private readonly Mock<ISiteEventRepository> _siteEventRepository = new();
    private readonly Mock<IApplicationUnitOfWork> _unitOfWork = new();
    private readonly Mock<IHttpContextService> _httpContextService = new();

    public SiteEventRecorderTests()
    {
        _httpContextService.SetupGet(x => x.IPAddress).Returns("1.2.3.4");
        _httpContextService.SetupGet(x => x.UserAgent).Returns(DesktopUserAgent);
        _unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
    }

    private SiteEventRecorder Recorder() => new(
        _siteEventRepository.Object,
        _unitOfWork.Object,
        _httpContextService.Object,
        Mock.Of<ILogger<SiteEventRecorder>>());

    private List<SiteEvent> CapturePersisted()
    {
        var persisted = new List<SiteEvent>();
        _siteEventRepository
            .Setup(x => x.AddRangeAsync(It.IsAny<IEnumerable<SiteEvent>>()))
            .Callback<IEnumerable<SiteEvent>>(items => persisted.AddRange(items))
            .Returns(Task.CompletedTask);
        return persisted;
    }

    [Fact]
    public async Task RecordRegistrationAsync_PersistsOneRegistrationEvent_ForTheRegisterPage()
    {
        List<SiteEvent> persisted = CapturePersisted();

        await Recorder().RecordRegistrationAsync(CancellationToken.None);

        persisted.Should().ContainSingle();
        SiteEvent saved = persisted[0];
        saved.Kind.Should().Be(SiteEventKind.Registration);
        saved.Path.Should().Be(SiteEventCatalog.RegistrationPath);
        saved.Path.Should().Be("/register");
        saved.StatusCode.Should().BeNull();
        saved.VisitorHash.Should().HaveLength(SiteEvent.HashMaxLength);
        saved.SessionHash.Should().HaveLength(SiteEvent.HashMaxLength);
        saved.DeviceType.Should().Be(CatalogDeviceType.Desktop);
        saved.Source.Should().Be(CatalogSource.Direct);
        saved.ReferrerHost.Should().BeNull();
        saved.UtmSource.Should().BeNull();
        saved.UtmMedium.Should().BeNull();
        saved.UtmCampaign.Should().BeNull();
    }

    [Fact]
    public async Task RecordLoginSuccessAsync_PersistsOneLoginSuccessEvent_ForTheLoginPage()
    {
        List<SiteEvent> persisted = CapturePersisted();

        await Recorder().RecordLoginSuccessAsync(CancellationToken.None);

        persisted.Should().ContainSingle();
        SiteEvent saved = persisted[0];
        saved.Kind.Should().Be(SiteEventKind.LoginSuccess);
        saved.Path.Should().Be(SiteEventCatalog.LoginSuccessPath);
        saved.Path.Should().Be("/login");
        saved.StatusCode.Should().BeNull();
        saved.VisitorHash.Should().HaveLength(SiteEvent.HashMaxLength);
        saved.SessionHash.Should().HaveLength(SiteEvent.HashMaxLength);
        saved.DeviceType.Should().Be(CatalogDeviceType.Desktop);
        saved.Source.Should().Be(CatalogSource.Direct);
        saved.UtmSource.Should().BeNull();
        saved.UtmMedium.Should().BeNull();
        saved.UtmCampaign.Should().BeNull();
    }

    [Fact]
    public async Task RecordLoginSuccessAsync_ResolvesTheDevice_FromTheRequestUserAgent()
    {
        _httpContextService.SetupGet(x => x.UserAgent).Returns(MobileUserAgent);
        List<SiteEvent> persisted = CapturePersisted();

        await Recorder().RecordLoginSuccessAsync(CancellationToken.None);

        persisted.Should().ContainSingle();
        persisted[0].DeviceType.Should().Be(CatalogDeviceType.Mobile);
    }

    /// <summary>
    /// D1: an authenticated action that really happened is never discarded as bot traffic.
    /// </summary>
    [Fact]
    public async Task RecordEvent_WithABotUserAgent_IsStillPersisted()
    {
        _httpContextService.SetupGet(x => x.UserAgent).Returns(GoogleBotUserAgent);
        List<SiteEvent> persisted = CapturePersisted();

        await Recorder().RecordRegistrationAsync(CancellationToken.None);

        persisted.Should().ContainSingle();
        persisted[0].Kind.Should().Be(SiteEventKind.Registration);
    }

    /// <summary>
    /// D2: telemetry is best effort. It saves once, on the request's scoped unit of work.
    /// </summary>
    [Fact]
    public async Task RecordRegistrationAsync_CommitsItsOwnUnitOfWork()
    {
        CapturePersisted();

        await Recorder().RecordRegistrationAsync(CancellationToken.None);

        _unitOfWork.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// A request with no User-Agent header (and no client IP) must still produce the event: the
    /// recorder is the only writer of these kinds, so a silently skipped event is unrecoverable.
    /// </summary>
    [Fact]
    public async Task RecordLoginSuccessAsync_WithNoUserAgentAndNoIp_StillPersists()
    {
        _httpContextService.SetupGet(x => x.UserAgent).Returns(string.Empty);
        _httpContextService.SetupGet(x => x.IPAddress).Returns(string.Empty);
        List<SiteEvent> persisted = CapturePersisted();

        await Recorder().RecordLoginSuccessAsync(CancellationToken.None);

        persisted.Should().ContainSingle();
        persisted[0].Kind.Should().Be(SiteEventKind.LoginSuccess);
        persisted[0].VisitorHash.Should().HaveLength(SiteEvent.HashMaxLength);
        persisted[0].SessionHash.Should().HaveLength(SiteEvent.HashMaxLength);
    }

    /// <summary>
    /// A client that disconnects after the action was committed is a benign cancellation, not an
    /// outage: it must not surface as an error and must never propagate.
    /// </summary>
    [Fact]
    public async Task RecordLoginSuccessAsync_WhenTheRequestIsCancelled_DoesNotPropagate()
    {
        CapturePersisted();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _unitOfWork
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        Func<Task> act = () => Recorder().RecordLoginSuccessAsync(cts.Token);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task RecordRegistrationAsync_WhenTheRepositoryThrows_DoesNotPropagate()
    {
        _siteEventRepository
            .Setup(x => x.AddRangeAsync(It.IsAny<IEnumerable<SiteEvent>>()))
            .ThrowsAsync(new InvalidOperationException("telemetry store down"));

        Func<Task> act = () => Recorder().RecordRegistrationAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
        _unitOfWork.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RecordLoginSuccessAsync_WhenTheCommitThrows_DoesNotPropagate()
    {
        CapturePersisted();
        _unitOfWork
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("commit failed"));

        Func<Task> act = () => Recorder().RecordLoginSuccessAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
    }
}
