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
    /// Las CINCO series son VISITANTES ÚNICOS del día (<c>COUNT(DISTINCT VisitorHash)</c>): la misma
    /// persona entrando dos veces, registrándose dos veces o autenticándose dos veces el mismo día
    /// cuenta una vez en cada serie.
    /// </summary>
    public sealed class SiteFunnelDto
    {
        /// <summary>
        /// Visitantes únicos del día en el landing (<c>/</c>).
        /// </summary>
        public IReadOnlyList<int> LandingVisitors { get; init; } = [];

        /// <summary>
        /// Visitantes únicos del día en la página de registro (<c>/register</c>).
        /// </summary>
        public IReadOnlyList<int> RegisterPageVisitors { get; init; } = [];

        /// <summary>
        /// Visitantes únicos del día en la página de login (<c>/login</c>).
        /// </summary>
        public IReadOnlyList<int> LoginPageVisitors { get; init; } = [];

        /// <summary>Visitantes únicos del día que completaron un registro.</summary>
        public IReadOnlyList<int> CompletedRegistrations { get; init; } = [];

        /// <summary>Visitantes únicos del día que se autenticaron con éxito.</summary>
        public IReadOnlyList<int> SuccessfulAuthentications { get; init; } = [];
    }
}
