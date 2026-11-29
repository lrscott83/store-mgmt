using Application.Abstractions.HttpContext;
using Domain.Common.Constants;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using System.Net.Http.Headers;
using System.Security.Claims;

namespace SMCA.WebApi.Services
{
    public class HttpContextService : IHttpContextService
    {
        private readonly IHttpContextAccessor _httpContextAccessor;
        private const string GfDeviceHeaderKey = "Gf-Device";
        private const string GfDeviceIdHeaderKey = "Gf-DeviceId";
        private const string GfSessionIdHeaderKey = "Gf-SessionId";

        public HttpContextService(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public string AccessToken
        {
            get
            {
                var authHeader = _httpContextAccessor.HttpContext?.Request?.Headers["Authorization"].FirstOrDefault();
                if (string.IsNullOrEmpty(authHeader))
                    return string.Empty;
                if (AuthenticationHeaderValue.TryParse(authHeader, out var parsed) &&
                    "Bearer".Equals(parsed.Scheme, StringComparison.OrdinalIgnoreCase))
                    return parsed.Parameter ?? string.Empty;
                return string.Empty;
            }
        }

        public string UserExternalId => _httpContextAccessor
            .HttpContext?.User?
            .FindFirstValue(ClaimTypes.NameIdentifier);

        public string GfDevice => GetHeaderValue(GfDeviceHeaderKey);
        public string GfDeviceId => GetHeaderValue(GfDeviceIdHeaderKey);
        public string GfSessionId => GetHeaderValue(GfSessionIdHeaderKey);
        public string IPAddress => GenerateIPAddress();

        /// <summary>User-Agent del request tal cual viene; vacío si no hay request o no lo trae.</summary>
        public string UserAgent =>
            _httpContextAccessor.HttpContext?.Request?.Headers["User-Agent"].ToString() ?? string.Empty;

        public bool IsSuperAdmin => GetClaimValue(StringValueUtils.SuperAdminClaim) == "true";
        public bool IsOwnerAdmin => GetClaimValue(StringValueUtils.AdminClaim) == "true";
        public string TenantId => GetClaimValue(StringValueUtils.TenantIdClaim);

        /// <summary>
        /// Store scope of the request. A SuperAdmin normally has no selected store, so the admin
        /// store-scoped endpoints publish the route store through
        /// <see cref="Filters.AdminStoreScopeAttribute"/>; that override wins over the claim, but
        /// only for a SuperAdmin and only when that filter ran. Every other request keeps the
        /// claim value untouched.
        /// </summary>
        public string StoreId => GetAdminStoreScope() ?? GetClaimValue(StringValueUtils.StoreIdClaim);

        public bool IsSuperAdminOrOwnerAdmin => IsSuperAdmin || IsOwnerAdmin;

        public bool IsReSeller => GetClaimValue(StringValueUtils.ReSellerClaim) == "true";
        public bool IsGestorVentas => GetClaimValue(StringValueUtils.GestorVentasClaim) == "true";

        /// <summary>
        /// The store published by <see cref="Filters.AdminStoreScopeAttribute"/>, or null. Reading it
        /// requires BOTH the SuperAdmin claim and the opt-in filter: a non-SuperAdmin can never
        /// borrow another store's context by hitting a store-scoped route.
        /// </summary>
        private string? GetAdminStoreScope()
        {
            if (!IsSuperAdmin) return null;

            return _httpContextAccessor.HttpContext?.Items[Filters.AdminStoreScopeFilter.StoreIdItemKey] as string;
        }

        private string GetHeaderValue(string headerKey)
        {
            var request = _httpContextAccessor.HttpContext.Request;
            if (request.Headers.ContainsKey(headerKey))
                return request.Headers[headerKey];
            else return null;
        }

        private string GenerateIPAddress()
        {
            var request = _httpContextAccessor.HttpContext.Request;
            if (request.Headers.ContainsKey("X-Forwarded-For"))
                return request.Headers["X-Forwarded-For"];
            var remoteIp = _httpContextAccessor.HttpContext.Connection.RemoteIpAddress;
            return remoteIp != null ? remoteIp.MapToIPv4().ToString() : "0.0.0.0";
        }

        private string GetClaimValue(string claimType)
        {
            var claim = _httpContextAccessor.HttpContext?.User?.Claims?.FirstOrDefault(c => c.Type == claimType);
            if (claim != null)
                return claim.Value;
            else return null;
        }

        public Task SignOutAsync()
        {
            //await _httpContextAccessor.HttpContext?.SignOutAsync(BearerTokenDefaults.AuthenticationScheme);
            //_httpContextAccessor.HttpContext?.Session.Clear();
            _httpContextAccessor.HttpContext?.Response?.Headers?.Remove("Authorization");
            return Task.CompletedTask;
        }
    }
}
