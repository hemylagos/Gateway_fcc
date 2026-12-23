#!/bin/sh
# Arranque de RabbitMQ (perfil "cola", CAMBIOS-GATEWAY-12). Escribe las definiciones (usuarios, permisos y colas) con las
# claves del .env, dentro del contenedor, y arranca. Así ninguna clave queda en el repositorio.
# Con definiciones, RabbitMQ no crea el usuario "guest". Se aplican en cada arranque: cambiar una clave o un límite
# en el .env y recrear el contenedor alcanza.
set -eu
umask 077

for v in COLA_PUB_PASSWORD COLA_ENTREGA_PASSWORD COLA_ADMIN_PASSWORD; do
  eval "val=\${$v:-}"
  case "$val" in
    '') echo "iniciar.sh: falta $v en el .env (ejecuta .\\crear-env.ps1)" >&2; exit 1 ;;
    *[!A-Za-z0-9_-]*) echo "iniciar.sh: $v solo puede llevar letras, números, _ y -" >&2; exit 1 ;;
  esac
done
COLAS="${COLA_COLAS:-8}"
MAX_BYTES="${COLA_MAX_BYTES:-1073741824}"
for n in "$COLAS" "$MAX_BYTES"; do
  case "$n" in ''|0*|*[!0-9]*) echo "iniciar.sh: COLA_COLAS y COLA_MAX_BYTES van como enteros mayores que 0" >&2; exit 1 ;; esac
done

F=/tmp/fcc-definiciones.json
# Fallidos va sin límite de entregas: con el de fábrica (20) y sin otro destino, RabbitMQ borraría mensajes.
{
  cat <<JSON
{
  "users": [
    {"name": "fcc_gateway_pub",     "password": "$COLA_PUB_PASSWORD",     "tags": []},
    {"name": "fcc_gateway_entrega", "password": "$COLA_ENTREGA_PASSWORD", "tags": []},
    {"name": "fcc_cola_admin",      "password": "$COLA_ADMIN_PASSWORD",   "tags": ["policymaker"]}
  ],
  "vhosts": [{"name": "/"}],
  "permissions": [
    {"user": "fcc_gateway_pub",     "vhost": "/", "configure": "^$", "write": "^fcc\\\\.entrada$", "read": "^$"},
    {"user": "fcc_gateway_entrega", "vhost": "/", "configure": "^$", "write": "^fcc\\\\.entrada\\\\.fallidos$", "read": "^fcc\\\\.entrada\\\\.[0-9]+$"},
    {"user": "fcc_cola_admin",      "vhost": "/", "configure": "^fcc\\\\.entrada", "write": "^fcc\\\\.entrada", "read": "^fcc\\\\.entrada"}
  ],
  "policies": [
    {"vhost": "/", "name": "fcc-entrada", "pattern": "^fcc\\\\.entrada\\\\.[0-9]+$", "apply-to": "queues", "priority": 10,
     "definition": {"max-length-bytes": $MAX_BYTES, "overflow": "reject-publish",
                    "dead-letter-exchange": "fcc.entrada.fallidos", "dead-letter-strategy": "at-least-once"}},
    {"vhost": "/", "name": "fcc-fallidos", "pattern": "^fcc\\\\.entrada\\\\.fallidos$", "apply-to": "queues", "priority": 10,
     "definition": {"delivery-limit": -1}}
  ],
  "exchanges": [
    {"name": "fcc.entrada",          "vhost": "/", "type": "direct", "durable": true, "auto_delete": false, "internal": false, "arguments": {}},
    {"name": "fcc.entrada.fallidos", "vhost": "/", "type": "fanout", "durable": true, "auto_delete": false, "internal": false, "arguments": {}}
  ],
  "queues": [
JSON
  i=0
  while [ "$i" -lt "$COLAS" ]; do
    echo "    {\"name\": \"fcc.entrada.$i\", \"vhost\": \"/\", \"durable\": true, \"auto_delete\": false, \"arguments\": {\"x-queue-type\": \"quorum\", \"x-single-active-consumer\": true}},"
    i=$((i + 1))
  done
  cat <<JSON
    {"name": "fcc.entrada.fallidos", "vhost": "/", "durable": true, "auto_delete": false, "arguments": {"x-queue-type": "quorum"}}
  ],
  "bindings": [
JSON
  i=0
  while [ "$i" -lt "$COLAS" ]; do
    echo "    {\"source\": \"fcc.entrada\", \"vhost\": \"/\", \"destination\": \"fcc.entrada.$i\", \"destination_type\": \"queue\", \"routing_key\": \"$i\", \"arguments\": {}},"
    i=$((i + 1))
  done
  cat <<JSON
    {"source": "fcc.entrada.fallidos", "vhost": "/", "destination": "fcc.entrada.fallidos", "destination_type": "queue", "routing_key": "", "arguments": {}}
  ]
}
JSON
} > "$F"
chown rabbitmq:rabbitmq "$F"
unset COLA_PUB_PASSWORD COLA_ENTREGA_PASSWORD COLA_ADMIN_PASSWORD

exec docker-entrypoint.sh rabbitmq-server
