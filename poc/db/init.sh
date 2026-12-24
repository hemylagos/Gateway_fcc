#!/bin/sh
# Lo ejecuta PostgreSQL la primera vez que crea la base (carpeta /docker-entrypoint-initdb.d).
# Pasa los secretos del archivo .env a cada archivo SQL como variables de psql, para que
# ningún secreto quede escrito en el repositorio.
set -e

for v in GATEWAY_DB_PASSWORD TRAFFIC_DB_PASSWORD FCC_EDGE_ADMIN_PASSWORD DEMO_KEY_A DEMO_KEY_B HOOK_KEY_1 HOOK_KEY_2 SHOPIFY_SECRET_A GENERIC_SECRET_B FCC_SERVICE_KEY ERP_SIM_KEY; do
  eval "val=\${$v:-}"
  if [ -z "$val" ]; then
    echo "init.sh: falta la variable $v (revisa el archivo .env)" >&2
    exit 1
  fi
done

psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -v gateway_db_password="$GATEWAY_DB_PASSWORD" \
  -f /fcc/init.sql

# Negocios inventados de la demo. UAT no los carga (db/uat/crear-base.sh).
psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -v demo_key_a="$DEMO_KEY_A" \
  -v demo_key_b="$DEMO_KEY_B" \
  -v hook_key_1="$HOOK_KEY_1" \
  -v hook_key_2="$HOOK_KEY_2" \
  -v shopify_secret_a="$SHOPIFY_SECRET_A" \
  -v generic_secret_b="$GENERIC_SECRET_B" \
  -f /fcc/datos-demo.sql

psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -v traffic_db_password="$TRAFFIC_DB_PASSWORD" \
  -f /fcc/002-traffic-log.sql

# Salida hacia el ERP (CAMBIOS-GATEWAY-6): tablas y datos de la demo.
psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -f /fcc/003-salida.sql

# Salida con OAuth2 (client credentials) y HMAC (CAMBIOS-GATEWAY-8, 3.8).
psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -f /fcc/004-salida-oauth2-hmac.sql

# Rol con el que FCC guarda los negocios y las credenciales de sus conexiones (CAMBIOS-GATEWAY-10).
psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -v fcc_edge_admin_password="$FCC_EDGE_ADMIN_PASSWORD" \
  -f /fcc/005-fcc-edge-admin.sql

# Si el sistema del negocio reconoce Idempotency-Key (CAMBIOS-GATEWAY-13).
psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -f /fcc/006-reconoce-idempotencia.sql

psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "${POSTGRES_DB:-fcc}" \
  -v fcc_service_key="$FCC_SERVICE_KEY" \
  -v erp_sim_key="$ERP_SIM_KEY" \
  -f /fcc/salida-demo.sql
