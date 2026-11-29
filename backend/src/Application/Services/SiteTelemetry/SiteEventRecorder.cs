using Application.Abstractions.HttpContext;
using Application.Features.SiteTelemetry;
using Application.Features.WebCatalog.Public;
using Application.UnitOfWorks;
using Domain.Common.Enums;
using Domain.Entities.SiteTelemetry;
using Domain.Interfaces.Repositories;
using Microsoft.Extensions.Logging;

namespace Application.Services.SiteTelemetry;

/// <inheritdoc cref="ISiteEventRecorder"/>
/// <remarks>
/// <para>Reuses the invariants the page-view beacon already owns instead of re-implementing them:
/// <see cref="SiteTelemetryHash.Visitor"/> and <see cref="SiteTelemetryHash.Session"/> for the
/// hashes, <see cref="CatalogDeviceClassifier.Resolve"/> for the device and
/// <see cref="CatalogSourceClassifier.Resolve"/> for the source. A server-authored event carries no
/// referrer and no UTM, so the source resolves to <see cref="CatalogSource.Direct"/>.</para>
/// <para>No bot filter (D1): an authenticated action is not page-view traffic.</para>
/// </remarks>
public class SiteEventRecorder : ISiteEventRecorder
{
    private readonly ISiteEventRepository _siteEventRepository;
    private readonly IApplicationUnitOfWork _applicationUnitOfWork;
    private readonly IHttpContextService _httpContextService;
    private readonly ILogger<SiteEventRecorder> _logger;

    public SiteEventRecorder(
        ISiteEventRepository siteEventRepository,
        IApplicationUnitOfWork applicationUnitOfWork,
        IHttpContextService httpContextService,
        ILogger<SiteEventRecorder> logger)
    {
        _siteEventRepository = siteEventRepository;
        _applicationUnitOfWork = applicationUnitOfWork;
        _httpContextService = httpContextService;
        _logger = logger;
    }

    public Task RecordRegistrationAsync(CancellationToken cancellationToken)
        => RecordAsync(SiteEventKind.Registration, SiteEventCatalog.RegistrationPath, cancellationToken);

    public Task RecordLoginSuccessAsync(CancellationToken cancellationToken)
        => RecordAsync(SiteEventKind.LoginSuccess, SiteEventCatalog.LoginSuccessPath, cancellationToken);

    /// <summary>
    /// The whole body is guarded on purpose: this runs after the action was already committed and
    /// its response is already being built. Throwing here would turn a successful login or signup
    /// into a 500 for a mere anonymous counter.
    /// </summary>
    private async Task RecordAsync(SiteEventKind kind, string canonicalPath,
        CancellationToken cancellationToken)
    {
        try
        {
            DateTime now = DateTime.UtcNow;
            string userAgent = _httpContextService.UserAgent;
            string visitorHash = SiteTelemetryHash.Visitor(_httpContextService.IPAddress, userAgent, now);
            string sessionHash = SiteTelemetryHash.Session(visitorHash, now);
            CatalogDeviceType deviceType = CatalogDeviceClassifier.Resolve(userAgent);
            (CatalogSource source, string? referrerHost) = CatalogSourceClassifier.Resolve(null, null, null);

            SiteEvent siteEvent = kind == SiteEventKind.Registration
                ? SiteEvent.CreateRegistration(now, canonicalPath, visitorHash, sessionHash, source,
                    referrerHost, deviceType)
                : SiteEvent.CreateLoginSuccess(now, canonicalPath, visitorHash, sessionHash, source,
                    referrerHost, deviceType);

            await _siteEventRepository.AddRangeAsync([siteEvent]);
            await _applicationUnitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Site telemetry event recorded: Kind={Kind} Path={Path} DeviceType={DeviceType}.",
                siteEvent.Kind, siteEvent.Path, siteEvent.DeviceType);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The CALLER's token is the only cancellation that is benign here: the client went away
            // after the action was committed. Keep that out of the error channel so a disconnect
            // never looks like a telemetry-store failure.
            //
            // The `when` filter is load-bearing: an OperationCanceledException with an uncancelled
            // token is a SERVER-side timeout (the save gave up on its own), which is an outage and
            // must fall through to the error path below. Without the filter every timeout would be
            // demoted to Information and disappear.
            _logger.LogInformation(
                "Site telemetry event {Kind} skipped: the request was cancelled after the action was committed.",
                kind);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Site telemetry event {Kind} could not be recorded. The action that produced it is unaffected.",
                kind);
        }
    }
}
