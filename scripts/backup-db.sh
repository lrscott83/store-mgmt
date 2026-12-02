#!/usr/bin/env bash
# Backup de la base del VPS por ambiente. SOLO LEE: no escribe nada en la base.
#
# Se ejecuta EN EL VPS. Deja el .sql.gz en la carpeta de backups y no lo mueve:
# la descarga la haces despues con scp.
#
# Uso:
#   ./backup-db.sh prod
#   ./backup-db.sh test
#   ./backup-db.sh prod /ruta/de/salida
#
# Salida: <salida>/<base>_backup_<ts>.sql.gz  (por defecto ./backups)
# Imprime tamano y SHA256 para verificar la descarga.

set -euo pipefail

usage() {
  cat <<'EOF'
Uso: backup-db.sh <prod|test> [directorio-salida]

  prod  -> contenedor smca_postgres_db,       base smca
  test  -> contenedor smca_test_postgres_db,  base smca_test

El directorio de salida por defecto es ./backups (relativo al directorio actual).
El dump es texto plano, con --clean --if-exists --no-owner --no-privileges:
sirve para reemplazar el contenido de una base destino y no depende de los roles
del VPS, que no existen en la maquina local.
EOF
}

env_name="${1:-}"
out_dir="${2:-./backups}"

case "$env_name" in
  prod) container="smca_postgres_db";      database="smca" ;;
  test) container="smca_test_postgres_db"; database="smca_test" ;;
  *) usage; exit 2 ;;
esac

command -v podman >/dev/null 2>&1 || { echo "ERROR: podman no esta en PATH." >&2; exit 1; }
podman container exists "$container" >/dev/null 2>&1 || {
  echo "ERROR: el contenedor '$container' no existe en este servidor." >&2
  exit 1
}
running=$(podman inspect -f '{{.State.Running}}' "$container")
[ "$running" = "true" ] || {
  echo "ERROR: el contenedor '$container' no esta corriendo." >&2
  exit 1
}

mkdir -p "$out_dir"
umask 077

ts=$(date +%Y%m%d_%H%M%S)
file="$out_dir/${database}_backup_${ts}.sql.gz"

echo "Ambiente: $env_name"
echo "Contenedor: $container"
echo "Base: $database"
echo "Destino: $file"

podman exec "$container" pg_dump -U postgres \
  --clean --if-exists --no-owner --no-privileges \
  "$database" | gzip > "$file"

gzip -t "$file" || { echo "ERROR: el .gz generado esta corrupto." >&2; exit 1; }

size=$(stat -c%s "$file" 2>/dev/null || stat -f%z "$file")
sha=$(sha256sum "$file" | awk '{print $1}')

echo
echo "OK: $file"
echo "TAMANO: $size bytes"
echo "SHA256: $sha"
echo
echo "Descarga (desde tu maquina, no aqui):"
echo "  scp <usuario>@<VPS>:$PWD/$file ."
