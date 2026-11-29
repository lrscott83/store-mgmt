using Application.Abstractions.HttpContext;
using Application.Abstractions.Messaging;
using Application.Dtos.SiteTelemetry;
using Application.Exceptions;
using Application.Features.Management.Usages.Queries.GetStoreLastWeekUsages;
using Application.ResponseModels;
using Domain.Common.Enums;
using Domain.Entities.SiteTelemetry;
using Domain.Interfaces.Repositories;
using Microsoft.Extensions.Localization;
using Resources;
using System.Net;

namespace Application.Features.SiteTelemetry.Queries.GetSiteFunnel
{
    /// <summary>
    /// Embudo del sitio público del panel SuperAdmin. Una SOLA llamada alimenta las dos ventanas del
    /// filtro de fecha: <paramref name="Days"/> es 7 o 30.
    ///
    /// <paramref name="Today"/> es el día de calendario del VIEWER ("yyyy-MM-dd", obligatorio), no la
    /// fecha UTC del servidor, y <paramref name="TimeZone"/> es su zona IANA
    /// (<c>Intl.DateTimeFormat().resolvedOptions().timeZone</c>). Ambos llegan como string para que un
    /// valor ausente o mal formado produzca un 400 por el mismo pipeline de FluentValidation (y por
    /// tanto el mismo sobre <c>ApiResponse</c>) que cualquier otro fallo de validación, en lugar de la
    /// forma que ASP.NET da a un bind fallido.
    /// </summary>
    public sealed record GetSiteFunnelQuery(int Days, string? Today, string? TimeZone) : IQuery<SiteFunnelDto> { }

    public class GetSiteFunnelQueryHandler : IQueryHandler<GetSiteFunnelQuery, SiteFunnelDto>
    {
        /// <summary>Path canónico del landing. No vive en `SiteEventCatalog` porque no lo escribe el servidor.</summary>
        private const string LandingPath = "/";

        private readonly IHttpContextService _httpContextService;
        private readonly ISiteEventRepository _siteEventRepository;
        private readonly IStringLocalizer<I18n> _localizer;

        public GetSiteFunnelQueryHandler(IHttpContextService httpContextService,
            ISiteEventRepository siteEventRepository, IStringLocalizer<I18n> localizer)
        {
            _httpContextService = httpContextService;
            _siteEventRepository = siteEventRepository;
            _localizer = localizer;
        }

        public async Task<ResponseResult<SiteFunnelDto>> Handle(GetSiteFunnelQuery query,
            CancellationToken cancellationToken)
        {
            // S6: el atributo del controlador ya filtra, pero el handler repite el chequeo para que
            // la lectura no dependa de que alguien envíe la query por MediatR sin pasar por la action
            // (mismo patrón que GetStoreLastUsagesQueryHandler).
            if (!_httpContextService.IsSuperAdmin)
                throw new ApiException(_localizer["UserNotFound"], HttpStatusCode.BadRequest);

            // Contrato de buckets DENSOS (S5): EXACTAMENTE Days buckets, uno por día de calendario
            // desde (Today - (Days-1)) hasta Today inclusive. Un día sin eventos vale un 0 explícito,
            // así el frontend mapea índice → etiqueta con desplazamiento cero.
            //
            // El eje es el calendario del VIEWER (S4): Today lo envía el navegador y TimeZone es su
            // zona IANA. Nada se ancla en UtcNow, y cada frontera de día se convierte a UTC con la
            // zona del viewer (DST incluido).
            DateOnly today = ClientDay.Parse(query.Today);
            TimeZoneInfo timeZone = ResolveTimeZone(query.TimeZone);
            int days = query.Days;
            DateOnly firstDay = today.AddDays(-(days - 1));

            // Fronteras UTC por día: inicio del día local i y inicio del día local i+1. Guardar el
            // FIN como el inicio del día siguiente es lo que hace que un día de 23/25 horas por DST
            // se cubra completo, sin sumar 24 horas fijas.
            var dayStartsUtc = new DateTime[days];
            var dayEndsUtc = new DateTime[days];
            for (int index = 0; index < days; index++)
            {
                DateOnly localDay = firstDay.AddDays(index);
                dayStartsUtc[index] = LocalDayStartUtc(localDay, timeZone);
                dayEndsUtc[index] = LocalDayStartUtc(localDay.AddDays(1), timeZone);
            }

            // UNA lectura de la ventana (D6) y agregación en memoria: `OccurredAt.Date` no se traduce
            // en Npgsql sobre `timestamp with time zone`, así que agrupar en la base no es una opción.
            IReadOnlyList<SiteEvent> events = await _siteEventRepository.GetEventsInRangeAsync(
                dayStartsUtc[0], dayEndsUtc[days - 1], cancellationToken);

            // S2: visitantes únicos por día para las tres páginas (mismo VisitorHash dos veces en el
            // día cuenta una vez). D7: registros y autenticaciones cuentan EVENTOS, por eso esos dos
            // buckets son enteros y no conjuntos de hashes.
            var landingVisitors = new HashSet<string>[days];
            var registerPageVisitors = new HashSet<string>[days];
            var loginPageVisitors = new HashSet<string>[days];
            var completedRegistrations = new int[days];
            var successfulAuthentications = new int[days];
            for (int index = 0; index < days; index++)
            {
                landingVisitors[index] = new HashSet<string>(StringComparer.Ordinal);
                registerPageVisitors[index] = new HashSet<string>(StringComparer.Ordinal);
                loginPageVisitors[index] = new HashSet<string>(StringComparer.Ordinal);
            }

            foreach (SiteEvent siteEvent in events)
            {
                int bucket = FindBucket(siteEvent.OccurredAt, dayStartsUtc, dayEndsUtc);
                if (bucket < 0)
                    continue;

                switch (siteEvent.Kind)
                {
                    case SiteEventKind.PageView when siteEvent.Path == LandingPath:
                        landingVisitors[bucket].Add(siteEvent.VisitorHash);
                        break;
                    case SiteEventKind.PageView when siteEvent.Path == SiteEventCatalog.RegistrationPath:
                        registerPageVisitors[bucket].Add(siteEvent.VisitorHash);
                        break;
                    case SiteEventKind.PageView when siteEvent.Path == SiteEventCatalog.LoginSuccessPath:
                        loginPageVisitors[bucket].Add(siteEvent.VisitorHash);
                        break;
                    case SiteEventKind.Registration:
                        completedRegistrations[bucket]++;
                        break;
                    case SiteEventKind.LoginSuccess:
                        successfulAuthentications[bucket]++;
                        break;
                    default:
                        // ManualView y cualquier kind futuro no pertenecen al embudo.
                        break;
                }
            }

            var landing = new int[days];
            var registerPage = new int[days];
            var loginPage = new int[days];
            for (int index = 0; index < days; index++)
            {
                landing[index] = landingVisitors[index].Count;
                registerPage[index] = registerPageVisitors[index].Count;
                loginPage[index] = loginPageVisitors[index].Count;
            }

            return ResponseResult.Success(new SiteFunnelDto
            {
                LandingVisitors = landing,
                RegisterPageVisitors = registerPage,
                LoginPageVisitors = loginPage,
                CompletedRegistrations = completedRegistrations,
                SuccessfulAuthentications = successfulAuthentications,
            });
        }

        /// <summary>
        /// Zona del viewer. Ausente o vacía significa UTC (fallback documentado en S4); presente pero
        /// irresoluble es un 400 — el validador ya lo rechaza, así que llegar aquí con una zona
        /// desconocida significa que la query esquivó el pipeline: alto y explícito, nunca una caída
        /// silenciosa a otra zona que desplazaría todos los días sin avisar.
        /// </summary>
        private TimeZoneInfo ResolveTimeZone(string? timeZoneId)
        {
            if (string.IsNullOrWhiteSpace(timeZoneId))
                return TimeZoneInfo.Utc;

            if (TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out TimeZoneInfo? resolved))
                return resolved;

            throw new ApiException(_localizer["ApiRequestInvalid"], HttpStatusCode.BadRequest);
        }

        /// <summary>
        /// Medianoche LOCAL del día convertida a UTC, sin excepción aunque ese instante no exista.
        ///
        /// `America/Havana` arranca el DST A MEDIANOCHE, así que `00:00` local del día de cambio no
        /// existe y la conversión estricta (`TimeZoneInfo.ConvertTimeToUtc(DateTime, TimeZoneInfo)`)
        /// lanzaría `ArgumentException`. La sobrecarga que recibe `TimeZoneInfoOptions.NoThrowOnInvalidTime`
        /// NO es pública en .NET (el enum es interno), así que se usa su equivalente documentado:
        /// <see cref="TimeZoneInfo.GetUtcOffset(DateTime)"/> NUNCA lanza y, para una hora inválida,
        /// devuelve el offset ESTÁNDAR — es decir, interpreta el instante con el offset previo al
        /// salto, que es exactamente la semántica de `NoThrowOnInvalidTime`. Para una hora ambigua
        /// también devuelve el estándar. Restar el offset es la misma cuenta que hace la conversión.
        ///
        /// El día de cambio queda entonces con la duración que de verdad existió (23 horas en este
        /// caso): el FIN de cada bucket es el inicio del día SIGUIENTE, no un "+24h".
        /// </summary>
        private static DateTime LocalDayStartUtc(DateOnly localDay, TimeZoneInfo timeZone)
        {
            DateTime localMidnight = DateTime.SpecifyKind(
                localDay.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);

            TimeSpan offset = timeZone.GetUtcOffset(localMidnight);
            return DateTime.SpecifyKind(localMidnight - offset, DateTimeKind.Utc);
        }

        /// <summary>
        /// Índice del bucket que contiene el instante, o -1 si cae fuera de la ventana. Los días son
        /// como máximo 30, así que un recorrido lineal es más claro y más barato que una búsqueda
        /// binaria sobre fronteras que pueden coincidir en un día con cambio de hora.
        /// </summary>
        private static int FindBucket(DateTime occurredAtUtc, DateTime[] dayStartsUtc, DateTime[] dayEndsUtc)
        {
            for (int index = 0; index < dayStartsUtc.Length; index++)
            {
                if (occurredAtUtc >= dayStartsUtc[index] && occurredAtUtc < dayEndsUtc[index])
                    return index;
            }

            return -1;
        }
    }
}
