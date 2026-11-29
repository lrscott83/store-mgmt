using Application.Dtos.SiteTelemetry;
using Application.Features.SiteTelemetry.Queries.GetSiteFunnel;
using Application.ResponseModels;
using Asp.Versioning;
using Domain.Common.Enums;
using Microsoft.AspNetCore.Mvc;
using SMCA.WebApi.Filters;

namespace SMCA.WebApi.Controllers.v1
{
    /// <summary>
    /// Embudo del sitio público para el dashboard del SuperAdmin (S1, S6). Es una lectura AGREGADA
    /// site-wide, no un listado de eventos, y no cuelga de una tienda.
    ///
    /// RUTA ABSOLUTA A PROPÓSITO (`~/api/v1/site-telemetry/funnel`): `BaseApiController` fija
    /// `[Route("api/v1/[controller]")]` y el token `[controller]` no puede producir el segmento con
    /// guion de `site-telemetry`. Un `[Route]` de clase se COMBINARÍA con el heredado y cada action
    /// quedaría además en `api/v1/SiteTelemetry/funnel`; el prefijo `~/` de la action REEMPLAZA la
    /// plantilla del controlador.
    /// </summary>
    [ApiVersion("1.0")]
    [HasPermission(StoreRoleFeatures.SuperAdmin)]
    public class SiteTelemetryController : BaseApiController
    {
        /// <summary>
        /// Cinco series densas de la ventana de 7 o 30 días, en el calendario del VIEWER.
        /// `today` es su día local ("yyyy-MM-dd") y `timeZone` su zona IANA; sin zona se usa UTC.
        /// </summary>
        [HttpGet("~/api/v1/site-telemetry/funnel")]
        [ProducesResponseType(typeof(ResponseResult<SiteFunnelDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        public async Task<IActionResult> GetSiteFunnelAsync([FromQuery] string? today,
            [FromQuery] int days = 7, [FromQuery] string? timeZone = null)
        {
            return Ok(await Sender.Send(new GetSiteFunnelQuery(days, today, timeZone)));
        }
    }
}
