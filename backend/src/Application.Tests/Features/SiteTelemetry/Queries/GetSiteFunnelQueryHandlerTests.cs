using Application.Abstractions.HttpContext;
using Application.Dtos.SiteTelemetry;
using Application.Exceptions;
using Application.Features.SiteTelemetry;
using Application.Features.SiteTelemetry.Queries.GetSiteFunnel;
using Domain.Common.Enums;
using Domain.Entities.SiteTelemetry;
using Domain.Interfaces.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Moq;
using Resources;
using System.Globalization;
using System.Net;
using Xunit;

namespace Application.Tests.Features.SiteTelemetry.Queries;

/// <summary>
/// Unit tests for <see cref="GetSiteFunnelQueryHandler"/> (dashboard del SuperAdmin).
///
/// Contract pinned here:
///   1. EXACTLY `Days` dense buckets, oldest first, ending on the client's `today`, with an
///      explicit 0 for every day without events (S5) — the frontend maps index to day 1:1.
///   2. ALL FIVE series are DISTINCT DAILY VISITORS (`COUNT(DISTINCT VisitorHash)`): a person
///      twice a day counts once, and each series measures only its own fact.
///   4. The day axis follows the viewer's IANA zone (S4). A missing zone falls back to UTC.
///   5. Only a SuperAdmin may read it (S6).
/// </summary>
public class GetSiteFunnelQueryHandlerTests
{
    private readonly Mock<IHttpContextService> _httpContext = new();
    private readonly Mock<ISiteEventRepository> _siteEventRepository = new();
    private readonly Mock<IStringLocalizer<I18n>> _localizer = new();
    private readonly Mock<ILogger<GetSiteFunnelQueryHandler>> _logger = new();

    public GetSiteFunnelQueryHandlerTests()
    {
        _httpContext.SetupGet(x => x.IsSuperAdmin).Returns(true);
        // Any key the handler localizes resolves to the key itself, so a guard that throws does not
        // depend on which resource key it uses.
        _localizer
            .Setup(x => x[It.IsAny<string>()])
            .Returns<string>(name => new LocalizedString(name, name));
        _localizer.Setup(x => x["UserNotFound"]).Returns(new LocalizedString("UserNotFound", "UserNotFound"));
        _localizer
            .Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()])
            .Returns<string, object[]>((name, args) =>
                new LocalizedString(name, args is { Length: > 0 } ? $"{name}:{string.Join(',', args)}" : name));
        ArrangeEvents();
    }

    private GetSiteFunnelQueryHandler Handler() => new(
        _httpContext.Object,
        _siteEventRepository.Object,
        _localizer.Object,
        _logger.Object);

    /// <summary>
    /// The repository returns PROJECTED rows, never entities: the handler must not depend on any
    /// column outside (OccurredAt, Kind, Path, VisitorHash).
    /// </summary>
    private static SiteEventFunnelRow Row(SiteEvent siteEvent)
        => new(siteEvent.OccurredAt, siteEvent.Kind, siteEvent.Path, siteEvent.VisitorHash);

    private void ArrangeEvents(params SiteEvent[] events)
        => ArrangeRows(events.Select(Row).ToList());

    private void ArrangeRows(IReadOnlyList<SiteEventFunnelRow> rows)
        => _siteEventRepository
            .Setup(x => x.GetEventsInRangeAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows);

    /// <summary>Roundtrip parsing keeps the trailing "Z" as <see cref="DateTimeKind.Utc"/> (no local shift).</summary>
    private static DateTime Utc(string iso)
        => DateTime.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static SiteEvent PageView(DateTime occurredAt, string path, string visitorHash)
        => SiteEvent.CreatePageView(occurredAt, path, visitorHash, "session-" + visitorHash,
            CatalogSource.Direct, null, null, null, null, CatalogDeviceType.Desktop);

    private static SiteEvent Registration(DateTime occurredAt, string visitorHash)
        => SiteEvent.CreateRegistration(occurredAt, SiteEventCatalog.RegistrationPath, visitorHash,
            "session-" + visitorHash, CatalogSource.Direct, null, CatalogDeviceType.Desktop);

    private static SiteEvent LoginSuccess(DateTime occurredAt, string visitorHash)
        => SiteEvent.CreateLoginSuccess(occurredAt, SiteEventCatalog.LoginSuccessPath, visitorHash,
            "session-" + visitorHash, CatalogSource.Direct, null, CatalogDeviceType.Desktop);

    private void ArrangeWindow(Action<DateTime, DateTime> capture)
        => _siteEventRepository
            .Setup(x => x.GetEventsInRangeAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .Callback<DateTime, DateTime, CancellationToken>((from, to, _) => capture(from, to))
            .ReturnsAsync(Array.Empty<SiteEventFunnelRow>());

    // ── Contract: five dense series ──────────────────────────────────────

    [Theory]
    [InlineData(7)]
    [InlineData(30)]
    public async Task Handle_ReturnsFiveSeriesOfExactlyDaysBuckets(int days)
    {
        DateTime today = Utc("2026-09-14T01:00:00Z");
        ArrangeEvents(
            PageView(today, "/", "landing"),
            PageView(today, "/register", "register-page"),
            PageView(today, "/login", "login-page"),
            Registration(today, "registered"),
            LoginSuccess(today, "authenticated"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(days, "2026-09-14", null), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        SiteFunnelDto dto = result.Data!;
        dto.LandingVisitors.Should().HaveCount(days);
        dto.RegisterPageVisitors.Should().HaveCount(days);
        dto.LoginPageVisitors.Should().HaveCount(days);
        dto.CompletedRegistrations.Should().HaveCount(days);
        dto.SuccessfulAuthentications.Should().HaveCount(days);

        dto.LandingVisitors[days - 1].Should().Be(1);
        dto.RegisterPageVisitors[days - 1].Should().Be(1);
        dto.LoginPageVisitors[days - 1].Should().Be(1);
        dto.CompletedRegistrations[days - 1].Should().Be(1);
        dto.SuccessfulAuthentications[days - 1].Should().Be(1);

        dto.LandingVisitors.Take(days - 1).Should().OnlyContain(count => count == 0,
            "a day without events gets an explicit 0");
        dto.CompletedRegistrations.Take(days - 1).Should().OnlyContain(count => count == 0);
    }

    [Fact]
    public async Task Handle_ReadsExactlyTheClientWindowInUtc()
    {
        DateTime? from = null;
        DateTime? to = null;
        ArrangeWindow((windowFrom, windowTo) =>
        {
            from = windowFrom;
            to = windowTo;
        });

        await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        // UTC fallback: the 7-day window is [today-6 00:00Z, today+1 00:00Z).
        from.Should().Be(Utc("2026-09-08T00:00:00Z"));
        to.Should().Be(Utc("2026-09-15T00:00:00Z"));
    }

    [Fact]
    public async Task Handle_ExcludesTheEventAtTheExclusiveEndOfTheWindow()
    {
        ArrangeEvents(
            PageView(Utc("2026-09-08T00:00:00Z"), "/", "first-instant"),
            PageView(Utc("2026-09-15T00:00:00Z"), "/", "after-the-window"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.LandingVisitors.Should().HaveCount(7);
        result.Data.LandingVisitors[0].Should().Be(1, "the window starts at 00:00Z of the first day");
        result.Data.LandingVisitors.Sum().Should().Be(1, "the last day ends at 00:00Z of the next day (exclusive)");
    }

    // ── Contract: distinct daily visitors (S2) ───────────────────────────

    [Fact]
    public async Task Handle_CountsDistinctVisitorHashPerDay_ForThePageSeries()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            // Same visitor, twice: one bucket entry.
            PageView(day, "/", "same-visitor"),
            PageView(day.AddHours(3), "/", "same-visitor"),
            // A second visitor: two distinct.
            PageView(day.AddHours(4), "/", "other-visitor"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.LandingVisitors[6].Should().Be(2, "COUNT(DISTINCT VisitorHash) per day, not raw page views");
    }

    [Fact]
    public async Task Handle_CountsDistinctVisitorHashPerDay_ForTheRegistrationAndAuthenticationSeries()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            Registration(day, "same-person"),
            Registration(day.AddHours(1), "same-person"),
            LoginSuccess(day.AddHours(2), "same-person"),
            LoginSuccess(day.AddHours(3), "same-person"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.CompletedRegistrations[6].Should().Be(1,
            "every stage counts DISTINCT daily visitors: two registrations by the same person are one visitor");
        result.Data.SuccessfulAuthentications[6].Should().Be(1);
    }

    [Fact]
    public async Task Handle_CountsAnActionWithoutAVisitorHashOnItsOwn_InsteadOfCollapsingIt()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            Registration(day, string.Empty),
            Registration(day.AddHours(1), string.Empty));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.CompletedRegistrations[6].Should().Be(2,
            "an empty VisitorHash identifies nobody, so two rows are not provably the same visitor");
    }

    [Fact]
    public async Task Handle_RegistrationAndLoginSuccess_DoNotFeedThePageSeries()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            Registration(day, "registered-visitor"),
            LoginSuccess(day, "authenticated-visitor"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.LandingVisitors[6].Should().Be(0);
        result.Data.RegisterPageVisitors[6].Should().Be(0,
            "a completed registration is not a visit to /register");
        result.Data.LoginPageVisitors[6].Should().Be(0,
            "a successful authentication is not a visit to /login");
        result.Data.CompletedRegistrations[6].Should().Be(1);
        result.Data.SuccessfulAuthentications[6].Should().Be(1);
    }

    [Fact]
    public async Task Handle_CountsEachSeriesFromItsOwnRows()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            // Three landing visitors, only some of whom go deeper.
            PageView(day, "/", "landing-only"),
            PageView(day.AddMinutes(1), "/", "registering"),
            PageView(day.AddMinutes(2), "/", "authenticating"),
            PageView(day.AddMinutes(3), "/register", "registering"),
            Registration(day.AddMinutes(4), "registering"),
            PageView(day.AddMinutes(5), "/login", "authenticating"),
            // Two successful logins by ONE visitor: both series count that visitor once.
            LoginSuccess(day.AddMinutes(6), "authenticating"),
            LoginSuccess(day.AddMinutes(7), "authenticating"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.LandingVisitors[6].Should().Be(3);
        result.Data.RegisterPageVisitors[6].Should().Be(1);
        result.Data.CompletedRegistrations[6].Should().Be(1);
        result.Data.LoginPageVisitors[6].Should().Be(1);
        result.Data.SuccessfulAuthentications[6].Should().Be(1);
    }

    // ── Contract: kinds do not bleed ─────────────────────────────────────

    [Fact]
    public async Task Handle_PageViews_DoNotFeedTheRegistrationOrAuthenticationSeries()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            PageView(day, "/register", "register-visitor"),
            PageView(day, "/login", "login-visitor"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.RegisterPageVisitors[6].Should().Be(1);
        result.Data.LoginPageVisitors[6].Should().Be(1);
        result.Data.CompletedRegistrations[6].Should().Be(0);
        result.Data.SuccessfulAuthentications[6].Should().Be(0);
    }

    [Fact]
    public async Task Handle_IgnoresPathsOutsideTheFunnel_AndManualViews()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            PageView(day, "/terms-conditions", "terms-visitor"),
            SiteEvent.CreateManualView(day, SiteEventCatalog.ManualPdfPath, 200, "manual-visitor",
                "session-manual", CatalogSource.Direct, null, CatalogDeviceType.Desktop));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.LandingVisitors.Sum().Should().Be(0);
        result.Data.RegisterPageVisitors.Sum().Should().Be(0);
        result.Data.LoginPageVisitors.Sum().Should().Be(0);
        result.Data.CompletedRegistrations.Sum().Should().Be(0);
        result.Data.SuccessfulAuthentications.Sum().Should().Be(0);
    }

    // ── Contract: the day axis follows the viewer's zone (S4) ────────────

    /// <summary>
    /// Supplies <see cref="TimeZoneInfo.Utc"/> explicitly (an id every host resolves) and pins the UTC
    /// split, so an explicitly supplied UTC zone keeps behaving exactly like the missing-zone fallback
    /// (`Handle_WithMissingTimeZone_BucketsOnUtc`). This test alone proves NOTHING about the zone being
    /// honored — its output is byte-identical to the fallback path — so the discriminating proof is
    /// `Handle_WithANonUtcFixedOffsetTimeZone_ShiftsTheBoundaryOffUtcMidnight` below.
    /// </summary>
    [Fact]
    public async Task Handle_WithSuppliedUtcTimeZone_BucketsOnUtcDaysWithoutHostTzData()
    {
        ArrangeEvents(
            PageView(Utc("2026-03-07T23:30:00Z"), "/", "utc-late-evening"),
            PageView(Utc("2026-03-08T02:00:00Z"), "/", "utc-night"));

        var result = await Handler().Handle(
            new GetSiteFunnelQuery(7, "2026-03-08", TimeZoneInfo.Utc.Id), CancellationToken.None);

        result.Data.LandingVisitors.Should().HaveCount(7);
        result.Data.LandingVisitors[5].Should().Be(1, "23:30Z on Mar 7 belongs to the 2026-03-07 bucket");
        result.Data.LandingVisitors[6].Should().Be(1, "02:00Z on Mar 8 belongs to the 2026-03-08 bucket");
    }

    /// <summary>
    /// A NON-UTC zone, which is the only way to tell "the caller's zone is honored" from "the zone
    /// was ignored": on UTC both events below fall in the same bucket, so a handler that silently
    /// discarded the zone could not produce this split.
    ///
    /// HOST DEPENDENCY, kept on purpose: `Etc/GMT+5` is a fixed-offset id in tzdata, so resolving it
    /// still needs the host's tzdata/ICU (on Windows, ICU-backed IANA ids). Only the boundary MATH is
    /// host-independent, and that is pinned in `LocalDayBoundaryTests`. Here the tzdata dependency is
    /// deliberate, because this is the ONLY handler-level proof that a supplied zone is honored:
    /// dropping the id would drop the proof along with it.
    /// </summary>
    [Fact]
    public async Task Handle_WithANonUtcFixedOffsetTimeZone_ShiftsTheBoundaryOffUtcMidnight()
    {
        ArrangeEvents(
            // 04:00Z on Mar 8 is still 23:00 on Mar 7 in a UTC-5 zone: shortly after UTC midnight,
            // and therefore in the PREVIOUS local day.
            PageView(Utc("2026-03-08T04:00:00Z"), "/", "before-local-midnight"),
            // 05:00Z on Mar 8 is exactly 00:00 local on Mar 8.
            PageView(Utc("2026-03-08T05:00:00Z"), "/", "local-midnight"));

        var result = await Handler().Handle(
            new GetSiteFunnelQuery(7, "2026-03-08", "Etc/GMT+5"), CancellationToken.None);

        result.Data.LandingVisitors.Should().HaveCount(7);
        result.Data.LandingVisitors[5].Should().Be(1,
            "04:00Z belongs to 2026-03-07 in a UTC-5 zone — the UTC path would put it on 2026-03-08");
        result.Data.LandingVisitors[6].Should().Be(1,
            "05:00Z is local midnight of 2026-03-08");
    }

    /// <summary>
    /// The same two events bucket differently on UTC, which proves the zone is actually applied
    /// rather than silently ignored (a missing zone is the UTC fallback, not the same code path
    /// as a supplied one).
    /// </summary>
    [Fact]
    public async Task Handle_WithMissingTimeZone_BucketsOnUtc()
    {
        ArrangeEvents(
            PageView(Utc("2026-03-07T23:30:00Z"), "/", "utc-late-evening"),
            PageView(Utc("2026-03-08T02:00:00Z"), "/", "utc-night"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-03-08", null), CancellationToken.None);

        result.Data.LandingVisitors[5].Should().Be(1);
        result.Data.LandingVisitors[6].Should().Be(1);
    }

    // ── Contract: SuperAdmin only (S6) ───────────────────────────────────

    [Fact]
    public async Task Handle_NonSuperAdmin_Throws400()
    {
        _httpContext.SetupGet(x => x.IsSuperAdmin).Returns(false);

        Func<Task> act = () => Handler()
            .Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        await act.Should().ThrowAsync<ApiException>()
            .Where(exception => exception.StatusCode == HttpStatusCode.BadRequest);
    }

    // ── Contract: the handler re-validates the closed day set ────────────

    /// <summary>
    /// The validator is not the only way in: a caller that reaches <c>Handle</c> through MediatR
    /// without the pipeline would otherwise allocate arrays of an arbitrary size and read an
    /// unbounded window. The guard must reject before anything is read.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-7)]
    [InlineData(8)]
    [InlineData(14)]
    [InlineData(365)]
    public async Task Handle_WithDaysOutsideTheClosedSet_Throws400_WithoutReading(int days)
    {
        Func<Task> act = () => Handler()
            .Handle(new GetSiteFunnelQuery(days, "2026-09-14", null), CancellationToken.None);

        await act.Should().ThrowAsync<ApiException>()
            .Where(exception => exception.StatusCode == HttpStatusCode.BadRequest);

        _siteEventRepository.Verify(
            x => x.GetEventsInRangeAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()),
            Times.Never,
            "an unsupported window must be rejected before the read");
    }

    [Theory]
    [InlineData(7)]
    [InlineData(30)]
    public async Task Handle_WithTheTwoSupportedWindows_DoesNotThrow(int days)
    {
        Func<Task> act = () => Handler()
            .Handle(new GetSiteFunnelQuery(days, "2026-09-14", null), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    // ── Contract: the handler rejects an unresolvable zone by itself ─────

    /// <summary>
    /// The validator already rejects an unknown zone, so reaching <c>Handle</c> with one means the
    /// query bypassed the pipeline. The handler must answer the SAME 400 envelope — never fall back
    /// silently to another zone, which would shift every day of the panel without a trace.
    /// </summary>
    [Theory]
    [InlineData("America/NotACity")]
    [InlineData("Not/AZone")]
    public async Task Handle_WithAPresentButUnresolvableTimeZone_Throws400_WithoutReading(string timeZone)
    {
        Func<Task> act = () => Handler()
            .Handle(new GetSiteFunnelQuery(7, "2026-09-14", timeZone), CancellationToken.None);

        await act.Should().ThrowAsync<ApiException>()
            .Where(exception => exception.StatusCode == HttpStatusCode.BadRequest);

        _siteEventRepository.Verify(
            x => x.GetEventsInRangeAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()),
            Times.Never,
            "an unresolvable zone must be rejected before the read");
    }

    [Fact]
    public async Task Handle_WithABlankTimeZone_FallsBackToUtcInsteadOfRejecting()
    {
        DateTime? from = null;
        DateTime? to = null;
        ArrangeWindow((windowFrom, windowTo) =>
        {
            from = windowFrom;
            to = windowTo;
        });

        await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", "   "), CancellationToken.None);

        from.Should().Be(Utc("2026-09-08T00:00:00Z"));
        to.Should().Be(Utc("2026-09-15T00:00:00Z"));
    }

    // ── Contract: the read path is observable (log, no metrics package) ───

    /// <summary>
    /// The resolved window, the row count and the elapsed time are the only three facts that make a
    /// wrong window or an over-reading query visible in production. They are logged ONCE, at
    /// Information, through the handler's own logger.
    /// </summary>
    [Fact]
    public async Task Handle_LogsTheWindowTheRowCountAndTheElapsedTime_AtInformation()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            PageView(day, "/", "first-visitor"),
            PageView(day, "/register", "second-visitor"));

        await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        _logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("Days=7")
                    && state.ToString()!.Contains("WindowStartUtc=2026-09-08T00:00:00.0000000Z")
                    && state.ToString()!.Contains("WindowEndUtc=2026-09-15T00:00:00.0000000Z")
                    && state.ToString()!.Contains("Rows=2")
                    && state.ToString()!.Contains("ElapsedMs=")),
                It.IsAny<Exception>(),
                It.Is<Func<It.IsAnyType, Exception?, string>>((_, _) => true)),
            Times.Once);
    }

    [Fact]
    public async Task Handle_DoesNotLogWhenTheQueryIsRejected()
    {
        Func<Task> act = () => Handler()
            .Handle(new GetSiteFunnelQuery(14, "2026-09-14", null), CancellationToken.None);

        await act.Should().ThrowAsync<ApiException>();
        _logger.Verify(
            x => x.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }
}
