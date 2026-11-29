using Domain.Common.Repositories;
using Domain.Entities.SiteTelemetry;

namespace Domain.Interfaces.Repositories
{
    /// <summary>
    /// Eventos anónimos del sitio público (páginas públicas, manual de usuario, registros y
    /// autenticaciones). Es una tabla append-only y site-wide: no cuelga de una tienda, así que no
    /// lleva filtro por tenant.
    ///
    /// Además del alta tiene UNA lectura agregada, la de la ventana del embudo del panel SuperAdmin.
    /// La lectura NO agrupa en la base: `OccurredAt` es `timestamp with time zone` y
    /// `<c>OccurredAt.Date</c>` no se traduce en Npgsql, así que el handler recibe las filas de la
    /// ventana y las agrupa en memoria (D6).
    /// </summary>
    public interface ISiteEventRepository : IGenericRepository<SiteEvent, Guid>
    {
        /// <summary>
        /// Filas de la ventana UTC semicerrada <c>[fromUtc, toUtc)</c>, sin tracking. El llamador
        /// fija los extremos a partir de los días de calendario del VIEWER, así que la ventana no
        /// coincide necesariamente con días UTC completos.
        /// </summary>
        Task<IReadOnlyList<SiteEvent>> GetEventsInRangeAsync(DateTime fromUtc, DateTime toUtc,
            CancellationToken cancellationToken);
    }
}
