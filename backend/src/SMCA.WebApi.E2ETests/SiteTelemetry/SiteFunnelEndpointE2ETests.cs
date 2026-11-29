using System.Net;
using System.Net.Http.Json;
using Application.Features.SiteTelemetry;
using Domain.Common.Enums;
using Domain.Entities.Owners;
using Domain.Entities.SiteTelemetry;
using Domain.Entities.StoreModules;
using Domain.Entities.Stores;
using Domain.Entities.StoreUsers;
using Domain.Entities.UserRoles;
using Domain.Entities.Users;
using FluentAssertions;
using Infrastructure.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SMCA.WebApi.E2ETests.Infrastructure;
using Xunit;

namespace SMCA.WebApi.E2ETests.SiteTelemetry;

/// <summary>
/// site-funnel-metrics T4a item 9: the two seams no unit test can reach — the real HTTP route with
/// its SuperAdmin permission wiring, and the EF projection over the real PostgreSQL table.
///
/// Deliberately a NEW file: the existing SiteTelemetry E2E file is untouchable (S7), so this
/// coverage cannot be bolted onto it.
/// </summary>
[Collection("e2e")]
public class SiteFunnelEndpointE2ETests
{
    /// <summary>
    /// The window is anchored on a FIXED calendar day supplied by the caller, never on the clock, so
    /// these assertions do not move with time. It is far enough in the past that no other test seeds
    /// rows there; counts are asserted as "at least" anyway, so even a stray row from a future run
    /// can never flip them.
    /// </summary>
    private const string Today = "2026-01-15";

    private const string FunnelRoute = "/api/v1/site-telemetry/funnel";

    private readonly WebAppFixture _fixture;

    public SiteFunnelEndpointE2ETests(WebAppFixture fixture) => _fixture = fixture;

    // ── The route resolves and a SuperAdmin gets five dense series ───────

    [Theory]
    [InlineData(7)]
    [InlineData(30)]
    public async Task GetSiteFunnel_WithASuperAdmin_ReturnsFiveDenseSeries(int days)
    {
        string login = $"funnel-sa-{Guid.NewGuid():N}@test.com";
        Guid superAdminId = await DbTestHelpers.SeedSuperAdminAsync(_fixture.Factory, login, "Password123");

        try
        {
            List<string> seededHashes = await SeedFunnelEventsAsync();

            try
            {
                using HttpClient client = DbTestHelpers.AuthedClient(_fixture.Factory, superAdminId, login);

                HttpResponseMessage response = await client.GetAsync(
                    $"{FunnelRoute}?today={Today}&days={days}&timeZone={TimeZoneInfo.Utc.Id}");

                response.StatusCode.Should().Be(HttpStatusCode.OK);
                ApiResponse<SiteFunnelData>? payload =
                    await response.Content.ReadFromJsonAsync<ApiResponse<SiteFunnelData>>(ApiResponse.Json);
                payload.Should().NotBeNull();
                payload!.Succeeded.Should().BeTrue();

                SiteFunnelData data = payload.Data!;
                data.LandingVisitors.Should().HaveCount(days);
                data.RegisterPageVisitors.Should().HaveCount(days);
                data.LoginPageVisitors.Should().HaveCount(days);
                data.CompletedRegistrations.Should().HaveCount(days);
                data.SuccessfulAuthentications.Should().HaveCount(days);

                // The seeded rows live on the LAST day of the window, one per series.
                data.LandingVisitors[days - 1].Should().BeGreaterThanOrEqualTo(1);
                data.RegisterPageVisitors[days - 1].Should().BeGreaterThanOrEqualTo(1);
                data.LoginPageVisitors[days - 1].Should().BeGreaterThanOrEqualTo(1);
                data.CompletedRegistrations[days - 1].Should().BeGreaterThanOrEqualTo(1);
                data.SuccessfulAuthentications[days - 1].Should().BeGreaterThanOrEqualTo(1);
            }
            finally
            {
                await DeleteSeededEventsAsync(seededHashes);
            }
        }
        finally
        {
            await DbTestHelpers.CleanupUserAsync(_fixture.Factory, superAdminId);
        }
    }

    // ── A non-SuperAdmin is rejected by the permission wiring ────────────

    /// <summary>
    /// An OwnerAdmin WITH a real store, so the permission filter resolves modules and billing
    /// instead of short-circuiting, must still be FORBIDDEN: <c>StoreRoleFeatures.SuperAdmin</c>
    /// carries no store feature, so no store-level role can satisfy it.
    /// </summary>
    [Fact]
    public async Task GetSiteFunnel_WithANonSuperAdmin_IsForbidden()
    {
        UserSeed.UserWithRolesFixture ownerAdmin = await UserSeed.SeedOwnerAdminWithStoreAsync(_fixture.Factory);

        try
        {
            using HttpClient client =
                DbTestHelpers.AuthedClient(_fixture.Factory, ownerAdmin.UserId, ownerAdmin.Login);

            HttpResponseMessage response = await client.GetAsync(
                $"{FunnelRoute}?today={Today}&days=7&timeZone={TimeZoneInfo.Utc.Id}");

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            await CleanupOwnerAdminAsync(ownerAdmin);
        }
    }

    // ── The route rejects a window outside the closed set ────────────────

    /// <summary>
    /// The FluentValidation pipeline is the first wall for an unsupported window over HTTP; the
    /// handler keeps a second one for callers that bypass the pipeline (unit-tested separately).
    /// </summary>
    [Fact]
    public async Task GetSiteFunnel_WithAnUnsupportedWindow_Returns400()
    {
        string login = $"funnel-bad-{Guid.NewGuid():N}@test.com";
        Guid superAdminId = await DbTestHelpers.SeedSuperAdminAsync(_fixture.Factory, login, "Password123");

        try
        {
            using HttpClient client = DbTestHelpers.AuthedClient(_fixture.Factory, superAdminId, login);

            HttpResponseMessage response = await client.GetAsync(
                $"{FunnelRoute}?today={Today}&days=14&timeZone={TimeZoneInfo.Utc.Id}");

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally
        {
            await DbTestHelpers.CleanupUserAsync(_fixture.Factory, superAdminId);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    /// <summary>
    /// One row per funnel series on <see cref="Today"/> (UTC), built with the PRODUCTION factories
    /// and the production path constants. The visitor hashes are unique per run so the exact rows can
    /// be deleted afterwards: <c>SiteEvent</c> is NOT part of the fixture's data reset, and leaving
    /// rows behind would leak into whichever test reads the table next.
    /// </summary>
    private async Task<List<string>> SeedFunnelEventsAsync()
    {
        using IServiceScope scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string marker = $"funnel-{Guid.NewGuid():N}";

        List<string> visitorHashes =
        [
            $"{marker}-landing",
            $"{marker}-register",
            $"{marker}-login",
            $"{marker}-registered",
            $"{marker}-authenticated",
        ];

        var occurredAt = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        db.Set<SiteEvent>().AddRange(
            SiteEvent.CreatePageView(occurredAt, "/", visitorHashes[0], visitorHashes[0],
                CatalogSource.Direct, null, null, null, null, CatalogDeviceType.Desktop),
            SiteEvent.CreatePageView(occurredAt, SiteEventCatalog.RegistrationPath, visitorHashes[1],
                visitorHashes[1], CatalogSource.Direct, null, null, null, null, CatalogDeviceType.Desktop),
            SiteEvent.CreatePageView(occurredAt, SiteEventCatalog.LoginSuccessPath, visitorHashes[2],
                visitorHashes[2], CatalogSource.Direct, null, null, null, null, CatalogDeviceType.Desktop),
            SiteEvent.CreateRegistration(occurredAt, SiteEventCatalog.RegistrationPath, visitorHashes[3],
                visitorHashes[3], CatalogSource.Direct, null, CatalogDeviceType.Desktop),
            SiteEvent.CreateLoginSuccess(occurredAt, SiteEventCatalog.LoginSuccessPath, visitorHashes[4],
                visitorHashes[4], CatalogSource.Direct, null, CatalogDeviceType.Desktop));

        await db.SaveChangesAsync();
        return visitorHashes;
    }

    private async Task DeleteSeededEventsAsync(IReadOnlyCollection<string> visitorHashes)
    {
        using IServiceScope scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await db.Set<SiteEvent>()
            .Where(siteEvent => visitorHashes.Contains(siteEvent.VisitorHash))
            .ExecuteDeleteAsync();
    }

    /// <summary>
    /// FK-safe teardown for the OwnerAdmin fixture (StoreUser → StoreModule → Store → UserRole →
    /// Owner → User). <c>ExecuteDeleteAsync</c> is the project's convention here: the context is
    /// NoTracking by default, so a load-mutate-save would silently write nothing.
    /// </summary>
    private async Task CleanupOwnerAdminAsync(UserSeed.UserWithRolesFixture fixture)
    {
        using IServiceScope scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await db.Set<StoreUser>().IgnoreQueryFilters()
            .Where(storeUser => storeUser.UserId == fixture.UserId).ExecuteDeleteAsync();
        await db.Set<StoreModule>().IgnoreQueryFilters()
            .Where(storeModule => storeModule.StoreId == fixture.StoreId).ExecuteDeleteAsync();
        await db.Set<Store>().IgnoreQueryFilters()
            .Where(store => store.Id == fixture.StoreId).ExecuteDeleteAsync();
        await db.Set<UserRole>().IgnoreQueryFilters()
            .Where(userRole => userRole.UserId == fixture.UserId).ExecuteDeleteAsync();
        await db.Set<Owner>().IgnoreQueryFilters()
            .Where(owner => owner.Id == fixture.OwnerId).ExecuteDeleteAsync();
        await db.Set<User>().IgnoreQueryFilters()
            .Where(user => user.Id == fixture.UserId).ExecuteDeleteAsync();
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
