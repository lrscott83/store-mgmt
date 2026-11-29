using Domain.Common.Enums;
using Domain.Common.Repositories;
using Domain.Entities.SiteTelemetry;

namespace Domain.Interfaces.Repositories
{
    /// <summary>
    /// Proyección mínima de una fila de <see cref="SiteEvent"/> para la ventana del embudo: SOLO las
    /// cuatro columnas que la agregación necesita. La lectura es de hasta 30 días de tráfico, así que
    /// materializar la entidad completa (hashes de sesión, UTM, referrer, device, status) sería
    /// ancho de banda y memoria pagados para descartarlos en el handler.
    ///
    /// Vive en Domain porque la interfaz del repositorio vive aquí y el llamador (Application) no
    /// puede definir el tipo de retorno desde el otro lado de la frontera.
    /// </summary>
    /// <param name="OccurredAt">Momento UTC del evento, decidido por el servidor.</param>
    /// <param name="Kind">Tipo de evento; discrimina a qué serie del embudo pertenece la fila.</param>
    /// <param name="Path">Ruta canónica ya normalizada.</param>
    /// <param name="VisitorHash">Hash diario del visitante; alimenta el <c>DISTINCT</c> por día.</param>
    public sealed record SiteEventFunnelRow(DateTime OccurredAt, SiteEventKind Kind, string Path,
        string VisitorHash);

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
        /// Filas de la ventana UTC semicerrada <c>[fromUtc, toUtc)</c>, sin tracking y PROYECTADAS a
        /// <see cref="SiteEventFunnelRow"/> (no son entidades: el change tracker no ve nada). El
        /// llamador fija los extremos a partir de los días de calendario del VIEWER, así que la
        /// ventana no coincide necesariamente con días UTC completos.
        /// </summary>
        Task<IReadOnlyList<SiteEventFunnelRow>> GetEventsInRangeAsync(DateTime fromUtc, DateTime toUtc,
            CancellationToken cancellationToken);
    }
}
