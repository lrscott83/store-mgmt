# Monta un backup .sql.gz del VPS en una base que YA EXISTE en esta maquina.
#
# No crea bases y no inventa el nombre: -Database es obligatorio y debe existir.
# Antes de tocar nada toma un respaldo de seguridad de la base destino (formato -Fc),
# asi que la operacion es reversible aunque el restore falle a mitad.
#
# Uso:
#   .\restore-db.ps1 -BackupFile C:\backups\smca_backup_20261202_101500.sql.gz -Database smca_vps_copy -Force
#   .\restore-db.ps1 -BackupFile ... -Database smca_test -Force -ExpectedSha256 <sha>
#
# Sin -Force no escribe nada: solo valida y muestra lo que haria.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BackupFile,

    [Parameter(Mandatory = $true)]
    [string]$Database,

    [string]$Server = '127.0.0.1',
    [int]$Port = 5432,
    [string]$Username = 'postgres',
    [string]$Password = 'postgres',

    # Ruta explicita a psql. Si se omite, se busca la instalacion mas nueva en
    # C:\Program Files\PostgreSQL\*\bin y, si no aparece, el psql del PATH.
    [string]$PsqlPath,

    # SHA256 impreso por backup-db.sh, para comprobar que la descarga llego intacta.
    [string]$ExpectedSha256,

    # Permite restaurar un dump de una version mayor que la del servidor local.
    [switch]$AllowVersionMismatch,

    # Requerido para escribir: sin el, el script solo valida.
    [switch]$Force,

    # Carpeta del respaldo de seguridad de la base destino.
    [string]$SafetyDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Fail([string]$Message, [int]$Code = 1) {
    Write-Host "ERROR: $Message" -ForegroundColor Red
    exit $Code
}

function Info([string]$Message) { Write-Host $Message }

function Resolve-PgTools {
    param([string]$Explicit)

    if ($Explicit) {
        if (-not (Test-Path -LiteralPath $Explicit)) { Fail "No existe -PsqlPath: $Explicit" 2 }
        $dir = Split-Path -Parent $Explicit
        return @{ Psql = $Explicit; PgDump = (Join-Path $dir 'pg_dump.exe') }
    }

    $roots = Get-ChildItem -Path 'C:\Program Files\PostgreSQL' -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^\d+$' } |
        Sort-Object { [int]$_.Name } -Descending
    foreach ($root in $roots) {
        $psql = Join-Path $root.FullName 'bin\psql.exe'
        if (Test-Path -LiteralPath $psql) {
            $bin = Join-Path $root.FullName 'bin'
            return @{ Psql = $psql; PgDump = (Join-Path $bin 'pg_dump.exe') }
        }
    }

    $onPath = Get-Command psql -ErrorAction SilentlyContinue
    if ($onPath) {
        return @{ Psql = $onPath.Source; PgDump = 'pg_dump' }
    }

    Fail 'No se encontro psql. Instala el cliente de PostgreSQL o pasa -PsqlPath.' 2
}

# La SQL va SIEMPRE por archivo: PowerShell 5.1 elimina las comillas dobles de los
# argumentos que pasa a un ejecutable nativo, y eso convierte "__EFMigrationsHistory"
# en __efmigrationshistory (minusculas) al llegar a PostgreSQL.
function Invoke-Sql {
    param(
        [string]$Sql,
        [string]$DatabaseName = 'postgres',
        [switch]$Tuples
    )

    $path = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "gf_sql_$([guid]::NewGuid().ToString('N')).sql")
    Set-Content -LiteralPath $path -Value $Sql -Encoding UTF8
    $env:PGPASSWORD = $Password
    try {
        if ($Tuples) {
            $output = & $tools.Psql -h $Server -p $Port -U $Username -d $DatabaseName -v ON_ERROR_STOP=1 -q -t -A -f $path
        }
        else {
            $output = & $tools.Psql -h $Server -p $Port -U $Username -d $DatabaseName -v ON_ERROR_STOP=1 -q -f $path
        }
        $code = $LASTEXITCODE
    }
    finally {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    }

    return [pscustomobject]@{ Code = $code; Output = $output }
}

# ── 1. Validaciones de entrada ──────────────────────────────────────────────

if (-not (Test-Path -LiteralPath $BackupFile)) { Fail "No existe el backup: $BackupFile" 2 }
if ($Database -notmatch '^[A-Za-z0-9_]+$') { Fail '-Database solo admite letras, numeros y guion bajo.' 2 }
if ($Database -in @('postgres', 'template0', 'template1')) { Fail "No se puede restaurar sobre la base de sistema '$Database'." 2 }

$backupFull = (Resolve-Path -LiteralPath $BackupFile).Path
$tools = Resolve-PgTools -Explicit $PsqlPath

Info "Backup:    $backupFull"
Info "Destino:   $Database en ${Server}:$Port (ya debe existir)"
Info "psql:      $($tools.Psql)"

# ── 2. Integridad del archivo ───────────────────────────────────────────────

if ($ExpectedSha256) {
    $actual = (Get-FileHash -LiteralPath $backupFull -Algorithm SHA256).Hash
    if ($actual -ne $ExpectedSha256.ToUpperInvariant()) {
        Fail "SHA256 no coincide. Esperado $($ExpectedSha256.ToUpperInvariant()), obtenido $actual. Vuelve a descargar." 1
    }
    Info 'SHA256:    OK'
}

$tempSql = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "gf_restore_$([guid]::NewGuid().ToString('N')).sql")
try {
    try {
        $in = [System.IO.File]::OpenRead($backupFull)
        try {
            $gz = New-Object System.IO.Compression.GZipStream($in, [System.IO.Compression.CompressionMode]::Decompress)
            try {
                $out = [System.IO.File]::Create($tempSql)
                try { $gz.CopyTo($out) } finally { $out.Dispose() }
            }
            finally { $gz.Dispose() }
        }
        finally { $in.Dispose() }
    }
    catch {
        Fail "El archivo no es un .gz valido o esta corrupto: $($_.Exception.Message)" 1
    }

    # ── 3. Compatibilidad de version ────────────────────────────────────────

    $dumpVersion = $null
    foreach ($line in (Get-Content -LiteralPath $tempSql -TotalCount 40)) {
        if ($line -match 'Dumped from database version (\d+)') { $dumpVersion = [int]$Matches[1]; break }
    }

    $version = Invoke-Sql -Sql 'show server_version_num' -Tuples
    if ($version.Code -ne 0) { Fail "No se pudo conectar a ${Server}:$Port como $Username." 1 }
    $localMajor = [int][math]::Floor([int]("$($version.Output)".Trim()) / 10000)
    Info "Version:   dump PostgreSQL $dumpVersion -> servidor local PostgreSQL $localMajor"

    if ($dumpVersion -and $dumpVersion -gt $localMajor) {
        if (-not $AllowVersionMismatch) {
            Fail ("El backup viene de PostgreSQL $dumpVersion y el servidor local es $localMajor. " +
                'Un dump de una version mayor puede usar sintaxis que la local no entiende. ' +
                'Restaura sobre un servidor de la misma version, o repite con -AllowVersionMismatch si aceptas el riesgo.') 1
        }
        Write-Host 'AVISO: version del dump mayor que la local, continuando por -AllowVersionMismatch.' -ForegroundColor Yellow
    }

    # ── 4. La base destino debe existir (no la creamos) ─────────────────────

    $exists = Invoke-Sql -Sql "select 1 from pg_database where datname = '$Database'" -Tuples
    if ($exists.Code -ne 0) { Fail "No se pudo consultar pg_database en ${Server}:$Port." 1 }
    if ("$($exists.Output)".Trim() -ne '1') {
        Fail "La base '$Database' no existe en ${Server}:$Port. Este script no crea bases: creala antes o indica una que ya exista." 1
    }

    # ── 5. Sin -Force no se escribe nada ────────────────────────────────────

    if (-not $Force) {
        Info ''
        Info 'Validacion completa. No se escribio nada.'
        Info 'El restore REEMPLAZA el contenido de la base destino (el dump lleva DROP ... IF EXISTS).'
        Info 'Repite con -Force para ejecutarlo, por ejemplo:'
        Info "  .\restore-db.ps1 -BackupFile `"$backupFull`" -Database $Database -Force"
        exit 2
    }

    # ── 6. Respaldo de seguridad de la base destino ─────────────────────────

    if (-not $SafetyDir) { $SafetyDir = Split-Path -Parent $backupFull }
    New-Item -ItemType Directory -Path $SafetyDir -Force | Out-Null
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $safetyFile = Join-Path $SafetyDir "${Database}_pre-restore_${stamp}.dump"

    Info "Respaldo de seguridad: $safetyFile"
    $env:PGPASSWORD = $Password
    try {
        & $tools.PgDump -h $Server -p $Port -U $Username -Fc -f $safetyFile $Database
        $safetyExit = $LASTEXITCODE
    }
    finally {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    }
    if ($safetyExit -ne 0 -or -not (Test-Path -LiteralPath $safetyFile)) {
        Fail 'No se pudo respaldar la base destino. No se toco nada.' 1
    }

    # ── 7. Restore ──────────────────────────────────────────────────────────

    Info 'Restaurando...'
    $env:PGPASSWORD = $Password
    try {
        & $tools.Psql -h $Server -p $Port -U $Username -d $Database -v ON_ERROR_STOP=1 -q -f $tempSql
        $restoreExit = $LASTEXITCODE
    }
    finally {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    }

    if ($restoreExit -ne 0) {
        Fail ("El restore fallo a mitad (codigo $restoreExit). La base '$Database' puede haber quedado a medias. " +
            "Restaura el respaldo de seguridad con: pg_restore -h $Server -p $Port -U $Username -d $Database --clean --if-exists `"$safetyFile`"") 1
    }

    # ── 8. Verificacion ─────────────────────────────────────────────────────

    $tables = Invoke-Sql -Sql "select count(*) from information_schema.tables where table_schema = 'public'" -DatabaseName $Database -Tuples
    $migrations = Invoke-Sql -Sql 'select count(*) from "__EFMigrationsHistory"' -DatabaseName $Database -Tuples

    Info ''
    Info 'OK: restore completado.'
    if ($tables.Code -eq 0) { Info "Tablas en public: $("$($tables.Output)".Trim())" }
    if ($migrations.Code -eq 0) { Info "Migraciones EF:   $("$($migrations.Output)".Trim())" }
    else { Info 'AVISO: la base no tiene "__EFMigrationsHistory"; puede no ser una base de este proyecto.' }
    Info "Respaldo previo:  $safetyFile"
    exit 0
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $tempSql) { Remove-Item -LiteralPath $tempSql -Force -ErrorAction SilentlyContinue }
}
