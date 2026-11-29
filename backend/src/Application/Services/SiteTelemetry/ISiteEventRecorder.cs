namespace Application.Services.SiteTelemetry;

/// <summary>
/// Escribe en `SiteEvent` los dos eventos que solo el SERVIDOR puede saber: un registro completado
/// y una autenticación exitosa (no son page views del beacon del cliente).
/// </summary>
/// <remarks>
/// <para><b>Se llama solo DESPUÉS del commit de la acción, y como ÚLTIMA escritura del request.</b>
/// Los dos métodos usan el MISMO `IApplicationUnitOfWork` con alcance de request que el handler (no
/// abren uno propio: el contenedor registra ambos como scoped). De ahí salen dos obligaciones:
/// invocarlos antes del `SaveChangesAsync` del handler dejaría su alta sin nada que guardar y la
/// haría fallar; e invocarlos antes de otro servicio que también commitee (mensaje de bienvenida,
/// notificación) haría que ese commit REINTENTE el alta de telemetría si la primera falló, esta vez
/// fuera del try/catch de este recorder. Por eso va al final, cuando ya no queda ninguna escritura
/// posterior en el request.</para>
/// <para><b>Nunca lanza.</b> La telemetría es de mejor esfuerzo: cualquier fallo se registra en el
/// log y se descarta, porque un evento anónimo jamás debe romper un login ni un registro.</para>
/// <para><b>Los eventos de autenticación y registro NO se filtran por bot</b>: una sesión creada o
/// una tienda dada de alta son acciones auténticas que ocurrieron de verdad. El filtro de bots
/// protege solo el tráfico de page views, en el beacon.</para>
/// </remarks>
public interface ISiteEventRecorder
{
    /// <summary>Registra un registro COMPLETADO (`SiteEventKind.Registration`).</summary>
    Task RecordRegistrationAsync(CancellationToken cancellationToken);

    /// <summary>Registra una autenticación EXITOSA (`SiteEventKind.LoginSuccess`).</summary>
    Task RecordLoginSuccessAsync(CancellationToken cancellationToken);
}
