namespace Application.Abstractions.HttpContext
{
    public interface IHttpContextService
    {
        public string AccessToken { get; }
        public string UserExternalId { get; }
        public string IPAddress { get; }

        /// <summary>
        /// User-Agent del request. Tiene implementación POR DEFECTO a propósito: además de los dos
        /// hosts (SMCA.WebApi y WebApiTest), la interfaz la implementa la factory de diseño de EF y
        /// un stub de las pruebas E2E, que deben seguir compilando sin cambios. Las implementaciones
        /// reales la sobrescriben para leer el header.
        /// </summary>
        public string UserAgent => string.Empty;
        public string GfDevice { get; }
        public string GfDeviceId { get; }
        public string GfSessionId { get; }
        public bool IsSuperAdmin { get; }
        public bool IsOwnerAdmin { get; }
        public bool IsReSeller { get; }
        public bool IsGestorVentas { get; }
        public bool IsSuperAdminOrOwnerAdmin { get; }
        public string TenantId { get; }
        public string StoreId { get; }
        public Task SignOutAsync();
    }
}
