#!/bin/sh
# Crea o actualiza la base de UAT: tablas, roles y rutas hacia FCC, sin los negocios inventados de la demo.
# Se puede correr más de una vez, y va ANTES de levantar cada versión nueva del gateway.
# La base (PGDATABASE) ya tiene que existir y estar vacía o haber sido creada por este script.
#
# Conexión, con las variables normales de psql: PGHOST, PGPORT, PGDATABASE, PGUSER, PGPASSWORD y PGSSLMODE.
# PGUSER es el administrador de la base; no hace falta que sea superusuario, pero tiene que poder crear roles.
# Obligatorias (contraseñas propias de UAT, nunca las del .env de nadie):
#   GATEWAY_DB_PASSWORD, TRAFFIC_DB_PASSWORD, FCC_EDGE_ADMIN_PASSWORD, FCC_SERVICE_KEY
#   FCC_URL: dirección interna del backend de FCC, sin ruta. Ejemplo: http://fcc-api:8080
# Opcional:
#   RUTAS_CONSOLA=true si la consola de FCC entra por el gateway (/api y /hubs). Por defecto, false.
#   RUTAS_API=true si los sistemas de las empresas usan la API pública de FCC (/v1). Por defecto, false.
#   RUTAS_PROVEEDOR=true si FCC recibe avisos de proveedores de WhatsApp (/webhooks/proveedor). Por defecto, false.
set -eu

for v in PGHOST PGDATABASE PGUSER GATEWAY_DB_PASSWORD TRAFFIC_DB_PASSWORD FCC_EDGE_ADMIN_PASSWORD FCC_SERVICE_KEY FCC_URL; do
  eval "val=\${$v:-}"
  if [ -z "$val" ]; then echo "crear-base.sh: falta la variable $v" >&2; exit 1; fi
done
RUTAS_CONSOLA=${RUTAS_CONSOLA:-false}
RUTAS_API=${RUTAS_API:-false}
RUTAS_PROVEEDOR=${RUTAS_PROVEEDOR:-false}
case "$RUTAS_CONSOLA" in true|false) ;; *) echo "crear-base.sh: RUTAS_CONSOLA tiene que ser true o false" >&2; exit 1 ;; esac
case "$RUTAS_API" in true|false) ;; *) echo "crear-base.sh: RUTAS_API tiene que ser true o false" >&2; exit 1 ;; esac
case "$RUTAS_PROVEEDOR" in true|false) ;; *) echo "crear-base.sh: RUTAS_PROVEEDOR tiene que ser true o false" >&2; exit 1 ;; esac
if ! printf '%s' "$FCC_URL" | grep -Eq '^https?://[A-Za-z0-9.-]+(:[0-9]+)?/?$'; then
  echo "crear-base.sh: FCC_URL tiene que ser http(s)://servidor[:puerto], sin ruta" >&2; exit 1
fi

DB=$(cd "$(dirname "$0")/.." && pwd)
# Los avisos "already exists, skipping" son normales; los WARNING sí hay que leerlos.
export PGOPTIONS="${PGOPTIONS:-} -c client_min_messages=warning"
correr() { psql -X -q -v ON_ERROR_STOP=1 "$@" > /dev/null; }

if [ "$(psql -X -At -v ON_ERROR_STOP=1 -c "select to_regnamespace('edge') is null")" = t ]; then
  echo 'Base nueva: se crea el esquema edge'
  # En una sola transacción: si algo falla, no queda a medias y se puede repetir.
  correr --single-transaction -v gateway_db_password="$GATEWAY_DB_PASSWORD" -f "$DB/init.sql"
else
  # Nunca sobre una base con los datos de la demo: sus claves y negocios son inventados.
  if [ "$(psql -X -At -v ON_ERROR_STOP=1 -c "select exists (select from edge.dev_secret where secret_ref in ('dev/shopify-a', 'dev/generic-b', 'dev/erp-sim'))")" = t ]; then
    echo 'crear-base.sh: esta base tiene los datos de la demo. UAT necesita una base propia.' >&2; exit 1
  fi
  echo 'El esquema edge ya existe: se actualiza sin borrar datos'
  printf '%s\n' "alter role fcc_gateway_ro password :'clave';" | correr -v clave="$GATEWAY_DB_PASSWORD" -f -
fi

correr -v traffic_db_password="$TRAFFIC_DB_PASSWORD" -f "$DB/migraciones/002-traffic-log.sql"
correr -f "$DB/migraciones/003-salida.sql"
correr -f "$DB/migraciones/004-salida-oauth2-hmac.sql"
correr -v fcc_edge_admin_password="$FCC_EDGE_ADMIN_PASSWORD" -f "$DB/migraciones/005-fcc-edge-admin.sql"
correr -f "$DB/migraciones/006-reconoce-idempotencia.sql"
correr -v fcc_url="${FCC_URL%/}" -v consola="$RUTAS_CONSOLA" -v api="$RUTAS_API" -v proveedor="$RUTAS_PROVEEDOR" -v fcc_service_key="$FCC_SERVICE_KEY" -f "$DB/uat/rutas-fcc.sql"

echo 'Rutas:'
psql -X -At -F ' ' -c "select ' ', route_id, match_path, '->', cluster_id, case when enabled then '' else '(apagada)' end from edge.route order by route_id"
echo 'Base lista'
