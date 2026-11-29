using Domain.Entities.SiteTelemetry;
using Domain.Interfaces.Repositories;
using Infrastructure.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence.Repositories
{
    public class SiteEventRepository : GenericRepository<SiteEvent, Guid>, ISiteEventRepository
    {
        private readonly DbSet<SiteEvent> _events;

        public SiteEventRepository(ApplicationDbContext dbContext) : base(dbContext)
        {
            _events = dbContext.Set<SiteEvent>();
        }

        /// <summary>
        /// Ventana UTC semicerrada. Se filtra y se materializa en UNA lectura: agrupar por día en la
        /// base no es una opción porque `<c>OccurredAt.Date</c>` no se traduce en Npgsql sobre
        /// `timestamp with time zone` (D6, mismo motivo documentado en
        /// <c>CatalogEventRepository.GetStatsAsync</c>). `AsNoTracking` es explícito aunque el
        /// `ApplicationDbContext` ya sea NoTracking por defecto: esta tabla es append-only y la
        /// lectura nunca debe dejar entidades en el change tracker.
        /// </summary>
        public async Task<IReadOnlyList<SiteEvent>> GetEventsInRangeAsync(DateTime fromUtc, DateTime toUtc,
            CancellationToken cancellationToken)
        {
            return await _events
                .AsNoTracking()
                .Where(siteEvent => siteEvent.OccurredAt >= fromUtc && siteEvent.OccurredAt < toUtc)
                .ToListAsync(cancellationToken);
        }
    }
}
