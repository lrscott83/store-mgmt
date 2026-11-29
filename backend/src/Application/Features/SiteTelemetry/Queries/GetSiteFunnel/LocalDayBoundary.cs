using System;

namespace Application.Features.SiteTelemetry.Queries.GetSiteFunnel
{
    /// <summary>
    /// La matemática de fronteras de día del embudo, aislada para poder probarla con una zona
    /// CONSTRUIDA EN CÓDIGO (`TimeZoneInfo.CreateCustomTimeZone`): así la regla DST se demuestra sin
    /// depender del tzdata/ICU del host ni de un id IANA concreto.
    ///
    /// No conoce el logger, la query ni el repositorio: recibe una zona y un día, devuelve un instante.
    /// </summary>
    public static class LocalDayBoundary
    {
        /// <summary>
        /// Medianoche LOCAL del día convertida a UTC, sin excepción aunque ese instante no exista.
        ///
        /// `America/Havana` (y cualquier zona cuya regla DST arranque A MEDIANOCHE) hace que `00:00`
        /// local del día de cambio no exista, y la conversión estricta
        /// (`TimeZoneInfo.ConvertTimeToUtc(DateTime, TimeZoneInfo)`) lanzaría `ArgumentException`.
        /// La sobrecarga que recibe `TimeZoneInfoOptions.NoThrowOnInvalidTime` NO es pública en .NET
        /// (el enum es interno), así que se usa su equivalente documentado:
        /// <see cref="TimeZoneInfo.GetUtcOffset(DateTime)"/> NUNCA lanza y, para una hora inválida,
        /// devuelve el offset ESTÁNDAR — es decir, interpreta el instante con el offset previo al
        /// salto, que es exactamente la semántica de `NoThrowOnInvalidTime`. Para una hora ambigua
        /// también devuelve el estándar. Restar el offset es la misma cuenta que hace la conversión.
        ///
        /// El día de cambio queda entonces con la duración que de verdad existió (23 horas en ese
        /// caso): el FIN de cada bucket es el inicio del día SIGUIENTE, no un "+24h".
        /// </summary>
        public static DateTime StartUtc(DateOnly localDay, TimeZoneInfo timeZone)
        {
            DateTime localMidnight = DateTime.SpecifyKind(
                localDay.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);

            TimeSpan offset = timeZone.GetUtcOffset(localMidnight);
            return DateTime.SpecifyKind(localMidnight - offset, DateTimeKind.Utc);
        }
    }
}
