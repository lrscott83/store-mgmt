using System.Net;
using System.Net.Http.Json;
using Application.Features.SiteTelemetry;
using Domain.Common.Enums;
using Domain.Entities.SiteTelemetry;
using FluentAssertions;
using Infrastructure.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SMCA.WebApi.E2ETests.Infrastructure;
using Xunit;

namespace SMCA.WebApi.E2ETests.SiteTelemetry;

/// <summary>
/// RDD warning R3-CONSUMER-CONTRACT-UNPROVED (site-funnel-metrics): the endpoint's series VALUES were
/// only pinned at handler level, so nothing over real HTTP proved that the two action series count
/// distinct visitors and that an action never feeds a page series.
///
/// Deliberately a NEW file: the existing funnel/site-telemetry E2E files are untouchable.
/// </summary>
[Collection("e2e")]
public class SiteFunnelContractE2ETests
{
    /// <summary>A fixed calendar day no other test seeds on, so the assertions do not move with the clock.</summary>
    private const string Today = "2026-01-16";

    private const string FunnelRoute = "/api/v1/site-telemetry/funnel";

    private readonly WebAppFixture _fixture;

    public SiteFunnelContractE2ETests(WebAppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task GetSiteFunnel_CountsDistinctVisitorsAndKeepsActionsOutOfThePageSeries()
    {
        string login = $"funnel-contract-sa-{Guid.NewGuid():N}@test.com";
        Guid superAdminId = await DbTestHelpers.SeedSuperAdminAsync(_fixture.Factory, login, "Password123");

        try
        {
            string marker = await SeedContractEventsAsync();
            try
            {
                using HttpClient client = DbTestHelpers.AuthedClient(_fixture.Factory, superAdminId, login);

                HttpResponseMessage response = await client.GetAsync(
                    $"{FunnelRoute}?today={Today}&days=7&timeZone={TimeZoneInfo.Utc.Id}");

                response.StatusCode.Should().Be(HttpStatusCode.OK);
                ApiResponse<SiteFunnelData>? payload =
                    await response.Content.ReadFromJsonAsync<ApiResponse<SiteFunnelData>>(ApiResponse.Json);
                payload.Should().NotBeNull();
                payload!.Succeeded.Should().BeTrue();

                SiteFunnelData data = payload.Data!;
                const int lastDay = 6;

                data.LandingVisitors[lastDay].Should().Be(1,
                    "only the `/` page view counts: an action must never feed the landing");
                data.RegisterPageVisitors[lastDay].Should().Be(1,
                    "only the `/register` page view counts: a completed registration must not feed it");
                data.LoginPageVisitors[lastDay].Should().Be(1,
                    "only the `/login` page view counts: two authentications must not feed it");
                data.CompletedRegistrations[lastDay].Should().Be(1,
                    "one registrant is one visitor, whatever the event count");
                data.SuccessfulAuthentications[lastDay].Should().Be(1,
                    "two authentications by the same visitor are one visitor, not two events");
            }
            finally
            {
                await DeleteSeededEventsAsync(marker);
            }
        }
        finally
        {
            await DbTestHelpers.CleanupUserAsync(_fixture.Factory, superAdminId);
        }
    }

    /// <summary>
    /// Two distinct visitors complete the login step (one of them twice) and a third completes a
    /// registration without ever viewing <c>/register</c>; one page view per page completes the set.
    /// </summary>
    private async Task<string> SeedContractEventsAsync()
    {
        using IServiceScope scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string marker = $"funnel-contract-{Guid.NewGuid():N}";

        string loginPageViewer = $"{marker}-login-page";
        string authenticator = $"{marker}-authenticated";
        string registerPageViewer = $"{marker}-register-page";
        string registrant = $"{marker}-registrant";
        string lander = $"{marker}-landing";

        var occurredAt = new DateTime(2026, 1, 16, 12, 0, 0, DateTimeKind.Utc);
        db.Set<SiteEvent>().AddRange(
            SiteEvent.CreatePageView(occurredAt, SiteEventCatalog.LoginSuccessPath, loginPageViewer,
                loginPageViewer, CatalogSource.Direct, null, null, null, null, CatalogDeviceType.Desktop),
            SiteEvent.CreateLoginSuccess(occurredAt, SiteEventCatalog.LoginSuccessPath, authenticator,
                authenticator, CatalogSource.Direct, null, CatalogDeviceType.Desktop),
            SiteEvent.CreateLoginSuccess(occurredAt.AddMinutes(1), SiteEventCatalog.LoginSuccessPath,
                authenticator, authenticator, CatalogSource.Direct, null, CatalogDeviceType.Desktop),
            SiteEvent.CreatePageView(occurredAt, SiteEventCatalog.RegistrationPath, registerPageViewer,
                registerPageViewer, CatalogSource.Direct, null, null, null, null, CatalogDeviceType.Desktop),
            SiteEvent.CreateRegistration(occurredAt, SiteEventCatalog.RegistrationPath, registrant,
                registrant, CatalogSource.Direct, null, CatalogDeviceType.Desktop),
            SiteEvent.CreatePageView(occurredAt, "/", lander, lander, CatalogSource.Direct, null, null,
                null, null, CatalogDeviceType.Desktop));

        await db.SaveChangesAsync();
        return marker;
    }

    private async Task DeleteSeededEventsAsync(string marker)
    {
        using IServiceScope scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await db.Set<SiteEvent>()
            .Where(siteEvent => siteEvent.VisitorHash.StartsWith(marker))
            .ExecuteDeleteAsync();
    }

    /// <summary>Mirrors <c>Application.Dtos.SiteTelemetry.SiteFunnelDto</c> (five dense series).</summary>
    private sealed class SiteFunnelData
    {
        public List<int> LandingVisitors { get; set; } = new();
        public List<int> RegisterPageVisitors { get; set; } = new();
        public List<int> LoginPageVisitors { get; set; } = new();
        public List<int> CompletedRegistrations { get; set; } = new();
        public List<int> SuccessfulAuthentications { get; set; } = new();
    }
}
