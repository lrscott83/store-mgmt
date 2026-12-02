using Application.Abstractions.HttpContext;
using Application.Abstractions.Messaging;
using Application.Dtos.SiteTelemetry;
using Application.Exceptions;
using Application.Features.Management.Usages.Queries.GetStoreLastWeekUsages;
using Application.ResponseModels;
using Domain.Common.Enums;
using Domain.Interfaces.Repositories;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Resources;
using System.Diagnostics;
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
        private readonly ILogger<GetSiteFunnelQueryHandler> _logger;

        public GetSiteFunnelQueryHandler(IHttpContextService httpContextService,
            ISiteEventRepository siteEventRepository, IStringLocalizer<I18n> localizer,
            ILogger<GetSiteFunnelQueryHandler> logger)
        {
            _httpContextService = httpContextService;
            _siteEventRepository = siteEventRepository;
            _localizer = localizer;
            _logger = logger;
        }

        public async Task<ResponseResult<SiteFunnelDto>> Handle(GetSiteFunnelQuery query,
            CancellationToken cancellationToken)
        {
            // S6: el atributo del controlador ya filtra, pero el handler repite el chequeo para que
            // la lectura no dependa de que alguien envíe la query por MediatR sin pasar por la action
            // (mismo patrón que GetStoreLastUsagesQueryHandler).
            if (!_httpContextService.IsSuperAdmin)
                throw new ApiException(_localizer["UserNotFound"], HttpStatusCode.BadRequest);

            // Misma decisión defensiva para la ventana: el validador ya rechaza cualquier `days` que
            // no sea 7 o 30, pero una query que esquiva el pipeline no debe poder reservar arreglos de
            // tamaño arbitrario ni leer una ventana sin límite. `FunnelWindow` es la única fuente del
            // conjunto cerrado, así que el validador y esta guarda no pueden divergir.
            if (!FunnelWindow.IsSupported(query.Days))
                throw new ApiException(_localizer["ApiRequestInvalid"], HttpStatusCode.BadRequest);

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
                dayStartsUtc[index] = LocalDayBoundary.StartUtc(localDay, timeZone);
                dayEndsUtc[index] = LocalDayBoundary.StartUtc(localDay.AddDays(1), timeZone);
            }

            // UNA lectura de la ventana (D6) y agregación en memoria: `OccurredAt.Date` no se traduce
            // en Npgsql sobre `timestamp with time zone`, así que agrupar en la base no es una opción.
            // La lectura trae solo cuatro columnas (SiteEventFunnelRow), no la entidad completa.
            long startTimestamp = Stopwatch.GetTimestamp();
            IReadOnlyList<SiteEventFunnelRow> events = await _siteEventRepository.GetEventsInRangeAsync(
                dayStartsUtc[0], dayEndsUtc[days - 1], cancellationToken);

            var landingVisitors = new HashSet<string>[days];
            var registerPageVisitors = new HashSet<string>[days];
            var loginPageVisitors = new HashSet<string>[days];
            var completedRegistrations = new HashSet<string>[days];
            var successfulAuthentications = new HashSet<string>[days];
            for (int index = 0; index < days; index++)
            {
                landingVisitors[index] = new HashSet<string>(StringComparer.Ordinal);
                registerPageVisitors[index] = new HashSet<string>(StringComparer.Ordinal);
                loginPageVisitors[index] = new HashSet<string>(StringComparer.Ordinal);
                completedRegistrations[index] = new HashSet<string>(StringComparer.Ordinal);
                successfulAuthentications[index] = new HashSet<string>(StringComparer.Ordinal);
            }

            // Una acción con VisitorHash vacío no identifica a nadie: no se puede demostrar que dos
            // filas sean la misma persona, así que cada una cuenta por separado en vez de colapsar
            // todas en un único "visitante".
            int unidentifiedActions = 0;
            foreach (SiteEventFunnelRow siteEvent in events)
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
                        completedRegistrations[bucket].Add(
                            ActionIdentity(siteEvent.VisitorHash, ref unidentifiedActions));
                        break;
                    case SiteEventKind.LoginSuccess:
                        successfulAuthentications[bucket].Add(
                            ActionIdentity(siteEvent.VisitorHash, ref unidentifiedActions));
                        break;
                    default:
                        // ManualView y cualquier kind futuro no pertenecen al embudo.
                        break;
                }
            }

            var landing = new int[days];
            var registerPage = new int[days];
            var loginPage = new int[days];
            var registrations = new int[days];
            var authentications = new int[days];
            for (int index = 0; index < days; index++)
            {
                landing[index] = landingVisitors[index].Count;
                registerPage[index] = registerPageVisitors[index].Count;
                loginPage[index] = loginPageVisitors[index].Count;
                registrations[index] = completedRegistrations[index].Count;
                authentications[index] = successfulAuthentications[index].Count;
            }

            // Observabilidad del camino de lectura: qué ventana se resolvió realmente, cuántas filas
            // trajo la base y cuánto costó. Sin esto, una ventana mal calculada o un Npgsql que
            // materializa de más son invisibles en producción.
            _logger.LogInformation(
                "Site funnel read: Days={Days} TimeZone={TimeZone} WindowStartUtc={WindowStartUtc:o} " +
                "WindowEndUtc={WindowEndUtc:o} Rows={RowCount} ElapsedMs={ElapsedMilliseconds}.",
                days, timeZone.Id, DateTime.SpecifyKind(dayStartsUtc[0], DateTimeKind.Utc),
                DateTime.SpecifyKind(dayEndsUtc[days - 1], DateTimeKind.Utc), events.Count,
                (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);

            return ResponseResult.Success(new SiteFunnelDto
            {
                LandingVisitors = landing,
                RegisterPageVisitors = registerPage,
                LoginPageVisitors = loginPage,
                CompletedRegistrations = registrations,
                SuccessfulAuthentications = authentications,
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
        /// Identidad de un evento de ACCIÓN. Un hash vacío no identifica a nadie, así que se le da
        /// una clave propia por fila: colapsarlas en un único "visitante" escondería a varias
        /// personas distintas detrás de un solo conteo.
        /// </summary>
        private static string ActionIdentity(string? visitorHash, ref int unidentifiedActions)
            => string.IsNullOrWhiteSpace(visitorHash)
                ? $"unidentified:{unidentifiedActions++}"
                : visitorHash;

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
