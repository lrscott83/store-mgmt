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
///   2. The three page series are DISTINCT DAILY VISITORS (`COUNT(DISTINCT VisitorHash)`, S2);
///      registrations and authentications count EVENTS (D7), so the same person twice a day
///      counts twice for those two and once for the page series.
///   3. Kinds never bleed: a `Registration` row never adds to a page series and vice versa.
///   4. The day axis follows the viewer's IANA zone (S4). A missing zone falls back to UTC.
///   5. Only a SuperAdmin may read it (S6).
/// </summary>
public class GetSiteFunnelQueryHandlerTests
{
    private readonly Mock<IHttpContextService> _httpContext = new();
    private readonly Mock<ISiteEventRepository> _siteEventRepository = new();
    private readonly Mock<IStringLocalizer<I18n>> _localizer = new();

    public GetSiteFunnelQueryHandlerTests()
    {
        _httpContext.SetupGet(x => x.IsSuperAdmin).Returns(true);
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
        _localizer.Object);

    private void ArrangeEvents(params SiteEvent[] events)
        => _siteEventRepository
            .Setup(x => x.GetEventsInRangeAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(events);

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
            .ReturnsAsync([]);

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
    public async Task Handle_CountsRegistrationsAndAuthenticationsAsEvents_NotDistinctVisitors()
    {
        DateTime day = Utc("2026-09-14T10:00:00Z");
        ArrangeEvents(
            Registration(day, "same-person"),
            Registration(day.AddHours(1), "same-person"),
            LoginSuccess(day.AddHours(2), "same-person"),
            LoginSuccess(day.AddHours(3), "same-person"));

        var result = await Handler().Handle(new GetSiteFunnelQuery(7, "2026-09-14", null), CancellationToken.None);

        result.Data.CompletedRegistrations[6].Should().Be(2, "D7: two registrations by the same person are two actions");
        result.Data.SuccessfulAuthentications[6].Should().Be(2);
    }

    // ── Contract: kinds do not bleed ─────────────────────────────────────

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
    /// Havana is UTC-5 in standard time, so an event late in the UTC evening belongs to the
    /// viewer's PREVIOUS local day. Both seeded events are 2026-03-07 in Havana and
    /// 2026-03-07/2026-03-08 in UTC, which is what makes the zone observable.
    /// </summary>
    [Fact]
    public async Task Handle_WithHavanaTimeZone_BucketsOnTheViewersLocalDay()
    {
        ArrangeEvents(
            PageView(Utc("2026-03-07T23:30:00Z"), "/", "havana-late-evening"),
            PageView(Utc("2026-03-08T02:00:00Z"), "/", "havana-night"));

        var result = await Handler()
            .Handle(new GetSiteFunnelQuery(7, "2026-03-08", "America/Havana"), CancellationToken.None);

        // 7 buckets: 2026-03-02 .. 2026-03-08 (index 6 = today).
        // 23:30Z on Mar 7 is 18:30 local Mar 7; 02:00Z on Mar 8 is 21:00 local Mar 7.
        result.Data.LandingVisitors[5].Should().Be(2);
        result.Data.LandingVisitors[6].Should().Be(0);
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

    /// <summary>
    /// `America/Havana` starts DST AT midnight, so 00:00 local on 2026-03-08 does not exist and
    /// `TimeZoneInfo.ConvertTimeToUtc` throws unless it is asked not to. The window that ends on
    /// that day must therefore resolve without throwing, and every event of that local day must
    /// still land in one bucket (nothing lost, nothing double-counted). The assertions are on the
    /// OBSERVED bucketing, not on an assumed 23-hour day.
    /// </summary>
    [Fact]
    public async Task Handle_WithHavanaTimeZone_HandlesTheDstStartDay()
    {
        ArrangeEvents(
            PageView(Utc("2026-03-08T12:00:00Z"), "/register", "dst-midday"),
            PageView(Utc("2026-03-09T03:30:00Z"), "/register", "dst-late-night"));

        var result = await Handler()
            .Handle(new GetSiteFunnelQuery(7, "2026-03-08", "America/Havana"), CancellationToken.None);

        result.Data.RegisterPageVisitors.Should().HaveCount(7);
        result.Data.RegisterPageVisitors.Sum().Should().Be(2,
            "the DST-start day is still one bucket: no event is lost");
        result.Data.RegisterPageVisitors[6].Should().Be(2,
            "both events fall on the viewer's 2026-03-08");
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
}
