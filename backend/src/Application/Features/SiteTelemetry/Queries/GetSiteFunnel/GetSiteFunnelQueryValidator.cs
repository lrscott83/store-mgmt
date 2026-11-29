using Application.Features.Management.Usages.Queries.GetStoreLastWeekUsages;
using FluentValidation;
using Microsoft.Extensions.Localization;
using Resources;

namespace Application.Features.SiteTelemetry.Queries.GetSiteFunnel
{
    /// <summary>
    /// The CLOSED set of funnel windows the dashboard offers. One place decides it so the validator
    /// (the request pipeline) and the handler (the defensive guard) cannot drift apart: the handler
    /// must reject exactly what the validator rejects.
    /// </summary>
    public static class FunnelWindow
    {
        public const int WeekDays = 7;
        public const int MonthDays = 30;

        public static bool IsSupported(int days) => days is WeekDays or MonthDays;
    }

    /// <summary>
    /// Reglas del embudo (S4, D5):
    ///
    ///   1. `days` es un conjunto CERRADO (7 o 30): el filtro de fecha del dashboard solo ofrece esas
    ///      dos ventanas, y cualquier otro valor desalinearía los buckets contra las etiquetas.
    ///   2. `today` es OBLIGATORIO y debe ser un día ISO. Reutiliza <see cref="ClientDay"/>, el mismo
    ///      helper del dashboard de usos, así ambos endpoints aceptan y rechazan exactamente lo mismo.
    ///   3. `timeZone` es OPCIONAL. Ausente cae a UTC (fallback documentado); PRESENTE pero
    ///      irresoluble es un bug del cliente y debe fallar como 400 por este pipeline, nunca caer en
    ///      silencio a otra zona (el panel mostraría días desplazados sin que nadie lo note).
    ///
    /// Las tres reglas producen el mismo sobre `ApiResponse` con `Errors[].Code` igual al nombre de la
    /// propiedad, como cualquier otro fallo de validación de la API.
    /// </summary>
    public class GetSiteFunnelQueryValidator : AbstractValidator<GetSiteFunnelQuery>
    {
        public GetSiteFunnelQueryValidator(IStringLocalizer<I18n> localizer)
        {
            RuleFor(x => x.Days)
                .Must(FunnelWindow.IsSupported)
                .WithMessage(localizer["ApiRequestInvalid"]);

            RuleFor(x => x.Today)
                .NotEmpty().WithMessage(localizer["IsRequired", "{PropertyName}"])
                .Must(value => ClientDay.TryParse(value, out _))
                .WithMessage(localizer["IsRequired", "{PropertyName}"]);

            RuleFor(x => x.TimeZone)
                .Must(BeAbsentOrResolvable)
                .WithMessage(localizer["ApiRequestInvalid"]);
        }

        /// <summary>Una zona ausente significa UTC; una zona presente tiene que resolverse.</summary>
        private static bool BeAbsentOrResolvable(string? timeZoneId)
            => string.IsNullOrWhiteSpace(timeZoneId)
               || TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out _);
    }
}
