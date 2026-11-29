namespace Application.Dtos.SiteTelemetry
{
    /// <summary>
    /// Embudo del sitio público para el panel del SuperAdmin: cinco series DENSAS, una entrada por
    /// día de la ventana pedida (7 o 30), de la más antigua a <c>today</c>, alineadas por índice.
    ///
    /// Cada serie tiene exactamente <c>days</c> elementos y un día sin eventos vale un 0 explícito,
    /// para que el frontend mapee índice → etiqueta de día sin desplazamiento (mismo contrato que
    /// <c>StoreUsagesDto.StoreUsagesCountDays</c>).
    ///
    /// Las tres series de páginas son VISITANTES ÚNICOS del día
    /// (<c>COUNT(DISTINCT VisitorHash)</c>, S2): la misma persona entrando dos veces cuenta una vez.
    /// Las dos series de acciones cuentan EVENTOS (D7): dos registros o dos logins de la misma
    /// persona el mismo día son dos acciones, no una.
    /// </summary>
    public sealed class SiteFunnelDto
    {
        /// <summary>Visitantes únicos del día en el landing (<c>/</c>).</summary>
        public IReadOnlyList<int> LandingVisitors { get; init; } = [];

        /// <summary>Visitantes únicos del día en la página de registro (<c>/register</c>).</summary>
        public IReadOnlyList<int> RegisterPageVisitors { get; init; } = [];

        /// <summary>Visitantes únicos del día en la página de login (<c>/login</c>).</summary>
        public IReadOnlyList<int> LoginPageVisitors { get; init; } = [];

        /// <summary>Registros COMPLETADOS en el día (eventos, no visitantes únicos).</summary>
        public IReadOnlyList<int> CompletedRegistrations { get; init; } = [];

        /// <summary>Autenticaciones EXITOSAS en el día (eventos, no visitantes únicos).</summary>
        public IReadOnlyList<int> SuccessfulAuthentications { get; init; } = [];
    }
}
