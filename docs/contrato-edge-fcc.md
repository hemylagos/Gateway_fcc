# Lo que FCC tiene que llenar en `edge.*` (FCC-04)

El gateway no tiene base de datos propia de clientes. Lee el esquema `edge` de PostgreSQL y se actualiza solo cuando algo cambia (ADR-021 D5): cada cambio sube `edge.config_version` y avisa a las réplicas con `pg_notify`. Este documento dice qué tablas hay, quién escribe cada una, qué columnas son obligatorias y qué pasa si un dato está mal.

**El código que llena las tablas es de FCC.** Aquí solo está el contrato. Fuente: `poc/db/init.sql` y `poc/db/migraciones/003-salida.sql`, revisados contra el código del gateway el 2026-12-21 (`CAMBIOS-GATEWAY-8.md`, 3.6).

## Resumen

| Tabla | Qué es | Quién la escribe | Si un dato está mal |
|---|---|---|---|
| `tenant_edge` | Un negocio: plan y si está activo o suspendido | FCC, al dar de alta, cambiar de plan o suspender | PostgreSQL lo rechaza (`check`) |
| `channel_binding` | Qué número o cuenta de WhatsApp, Messenger o Instagram es de cada negocio | FCC, al conectar un canal | PostgreSQL lo rechaza; un mensaje de un número sin negocio recibe `200` y **no llega a FCC**: queda en `traffic_log` como `orphan_channel` |
| `api_key` | Claves de la API pública (`/v1`) de cada negocio, como hash | FCC, al crear o revocar una clave | Una clave que no está da `401 invalid_credentials` |
| `inbound_connection` | Webhooks de los sistemas del negocio hacia FCC (`/hooks/{id}`) | FCC, al configurar una integración | Se excluye esa conexión y aparece en `excluded` (ver abajo) |
| `outbound_connection` | Conexiones de salida hacia el ERP, la tienda o el CRM del negocio | FCC, al configurar una integración | Se excluye esa conexión y aparece en `excluded` de `/edge/status` |
| `dev_secret` | Secretos (solo en local; en AWS, Secrets Manager) | FCC en local; en AWS, Secrets Manager | Un secreto que falta excluye la conexión de salida, o la de entrada con `hmac`, que lo usa |
| `plan_limit` | Límites por plan y familia de tráfico | Operador (FCC-05: lista única de planes) | Un plan sin fila **no tiene límite**. Una fila con `window_seconds` en 0 o menos, o `permits` negativo, se excluye: tampoco hay límite |
| `route` y `cluster` | Rutas de YARP y a dónde van | Operador. Un negocio nuevo **no** agrega rutas (ADR-021 D9) | Se excluye ese elemento y aparece en `excluded`, con un aviso en el registro (CA-18) |
| `service_credential` | Clave con la que FCC llama a la salida (`X-Fcc-Service-Key`), como hash | Operador | Una clave que no está da `401 invalid_service_key` |
| `config_version` | Versión de la configuración | Nadie: la sube un trigger | — |
| `traffic_log` | Registro de cada llamada | Solo el gateway (`fcc_gateway_log`) | — |

## Tablas que llena FCC

### `edge.tenant_edge`

| Columna | Obligatoria | Qué va |
|---|---|---|
| `tenant_id` | Sí | El `uuid` del negocio en FCC. Es el mismo que va en `X-Fcc-Tenant-Id` y en el JWT |
| `name` | Sí | Nombre, para leer el registro |
| `plan_code` | Sí | Código del plan. Tiene que existir en `plan_limit`, o el negocio queda sin límite |
| `status` | No (`active`) | `active` o `suspended`. Suspendido: la API da `403 tenant_suspended` y los mensajes de WhatsApp se reenvían marcados con `X-Fcc-Tenant-Status: suspended`, para no perderlos (FCC-03) |

### `edge.channel_binding`

| Columna | Obligatoria | Qué va |
|---|---|---|
| `channel` | Sí | `whatsapp`, `messenger` o `instagram` |
| `id_type` | No (`account`) | `phone_number` para el `phone_number_id` de WhatsApp; `account` para el WABA, la página o la cuenta de Instagram |
| `external_id` | Sí | El id que manda Meta |
| `tenant_id` | Sí | El negocio |
| `active` | No (`true`) | `false` para desconectar sin borrar |

- WhatsApp se resuelve por **número** (FCC-01): hay que cargar el `phone_number` de cada número. El `account` (WABA) solo se usa en eventos que no traen número.
- La clave primaria es (`channel`, `id_type`, `external_id`): un número no puede ser de dos negocios.

### `edge.api_key`

| Columna | Obligatoria | Qué va |
|---|---|---|
| `key_hash` | Sí | SHA-256 de la clave, en hex minúscula. **Nunca la clave** |
| `tenant_id` | Sí | El negocio |
| `credential_id` | Sí | Un nombre para el registro (`consola-2026`); nunca la clave |
| `active` | No (`true`) | `false` para revocarla |

FCC genera la clave, se la muestra al negocio una sola vez y guarda solo el hash: `encode(sha256(convert_to(:clave, 'UTF8')), 'hex')`.

### `edge.inbound_connection`

| Columna | Obligatoria | Qué va |
|---|---|---|
| `connection_id` | Sí | El id de la URL `/hooks/{connection_id}`. Que no se pueda adivinar (`conn_` + 16 caracteres al azar) |
| `tenant_id` | Sí | El negocio |
| `strategy` | Sí | `api_key` o `hmac` |
| `settings` | No (`{}`) | JSON: `header` (por defecto `X-Signature`), `algorithm` (`sha256` o `sha1`), `encoding` (`hex` o `base64`), `prefix` (p. ej. `sha256=`), `timestampHeader` (si existe, se firma `{ts}.{cuerpo}`) y `toleranceSeconds` (300) |
| `secret_refs` | Para `hmac` | Nombres de los secretos (en `dev_secret` o Secrets Manager). Se prueba cada uno |
| `key_hashes` | Para `api_key` | Hashes SHA-256 de las claves aceptadas. Se prueba cada uno |
| `active` | No (`true`) | `false`: `404 unknown_connection` |

**Se excluye solo esa conexión** (aparece en `excluded` y en el registro, y da `404 unknown_connection`) si: un valor de `settings` no es del tipo esperado (p. ej. `"toleranceSeconds": "300"`, que va sin comillas); `header` no es un nombre de encabezado válido; o, con `hmac`, `algorithm` o `encoding` no son de los permitidos, `prefix` es `null`, `timestampHeader` no es válido, `toleranceSeconds` no es mayor que 0 o no existe ninguno de los `secret_refs`. Si existe al menos un secreto, la conexión funciona con ese y el que falta se ignora sin avisar (AV-20).

### `edge.outbound_connection`

| Columna | Obligatoria | Qué va |
|---|---|---|
| `tenant_id` y `conexion` | Sí | El negocio y el nombre que FCC usa en `/salida/{conexion}/...` (`^[a-z0-9-]{1,40}$`, p. ej. `erp`) |
| `base_url` | Sí | `https://...`, sin usuario, sin `?` y sin `#` |
| `auth_strategy` | Sí | `api_key`, `bearer`, `basic`, `oauth2_cc`, `hmac` o `none` (las dos nuevas, con la migración `004`) |
| `auth_settings` | No (`{}`) | **Nunca el secreto.** `api_key`: `{"header": "X-Api-Key"}`. `oauth2_cc`: `{"token_url", "client_id", "scope", "client_auth"}` (`client_auth`: `basic`, por defecto, o `post`). `hmac`: `{"header", "timestamp_header", "prefix"}` (por defecto `X-Signature`, `X-Timestamp` y sin prefijo) |
| `secret_ref` | Salvo `none` | Nombre del secreto. Para `basic`, el secreto es `usuario:clave`; para `oauth2_cc`, el `client_secret`; para `hmac`, la llave de la firma |
| `allowed_hosts` | Sí | Los hosts a los que se puede llamar. Al menos el de `base_url` |
| `timeout_ms` | No (5000) | De 100 a 30 000 |
| `timeouts_contrato` | No (`{}`) | Tiempo por contrato, p. ej. `{"productos": 8000}` |
| `es_sistema_prueba` | No (`false`) | `true` solo para simuladores: permite `http://` e IP privadas |
| `active` | No (`true`) | `false`: `404 unknown_connection` |

**Qué valida el gateway:**
- **Se excluye la conexión** (aparece en `excluded` y en el registro) si: `base_url` no es una URL `http(s)` o lleva usuario, `?` o `#`; `allowed_hosts` está vacío; falta el secreto; el secreto de `basic` no es `usuario:clave`; el encabezado de `api_key` o de `hmac` no es un nombre válido; `token_url` no es `http(s)` o lleva usuario, `?` o `#`; falta `client_id`; un tiempo está fuera de 100 a 30 000.
- **Se rechaza cada llamada** con `403 destination_blocked`, para que FCC vea la causa, si: es `http://` en una conexión que no es de prueba; el host no está en `allowed_hosts`; el destino es una IP interna o de metadatos. **`token_url` pasa por la misma revisión**: su host también tiene que estar en `allowed_hosts`.
- **`502 token_unavailable`** si el servidor de tokens de `oauth2_cc` no responde o no da un token.
- **`500 internal_error`** si falla el propio gateway. Como todo error del gateway, trae `X-Fcc-Error`, y el `traceId` sirve para buscarlo en el registro.

### `edge.dev_secret` (solo en local)

| Columna | Obligatoria | Qué va |
|---|---|---|
| `secret_ref` | Sí | El nombre que usan `secret_refs` y `secret_ref` (p. ej. `erp/farmacia-a`) |
| `value` | Sí | El secreto |

En AWS esta tabla no existe: el secreto va en Secrets Manager con el mismo nombre y el gateway lo lee de ahí. FCC no debería tener que leer los secretos de los ERP después de guardarlos.

## Tablas del operador

No son de un negocio: cambian poco y las cambia alguien de operación.

- **`route` y `cluster`:** las rutas son fijas por familia (`/webhooks/meta`, `/hooks/{id}`, `/v1/...`, `/api`, `/hubs`). Un negocio nuevo no agrega rutas.
- **`plan_limit`:** (`plan_code`, `route_family`, `permits`, `window_seconds`, `capture_body`). Espera la lista única de planes (FCC-05).
- **`service_credential`:** las claves de servicio de FCC para la salida, como hash.

## Cómo rotar una clave sin cortar el servicio

La regla es la misma en todos los casos: **dos activas, se cambia el cliente, se retira la vieja.**

| Qué | Paso 1: agregar la nueva | Paso 2 | Paso 3: retirar la vieja |
|---|---|---|---|
| API key de un negocio (`api_key`) | Fila nueva con el hash nuevo y otro `credential_id` | El negocio cambia a la clave nueva | `active = false` en la vieja (o borrarla) |
| Webhook con API key (`inbound_connection.key_hashes`) | Agregar el hash nuevo al arreglo: quedan dos | El sistema del negocio cambia de clave | Quitar el hash viejo del arreglo |
| Webhook con HMAC (`inbound_connection.secret_refs`) | Secreto nuevo y su nombre en el arreglo: quedan dos | El sistema del negocio firma con el nuevo | Quitar el nombre viejo y borrar el secreto |
| Clave de servicio de FCC (`service_credential`) | Fila nueva con el hash nuevo | FCC cambia `X-Fcc-Service-Key` en todas sus instancias | `active = false` en la vieja |
| Credencial del ERP (`outbound_connection.secret_ref`, incluido el `client_secret` de `oauth2_cc`) | Secreto nuevo con otro nombre. **El ERP tiene que aceptar las dos** mientras dura el cambio | Cambiar `secret_ref` al nombre nuevo: el gateway lo toma en menos de un segundo | Retirar la vieja en el ERP y borrar el secreto |

Cada paso es un cambio en la base: el gateway lo aplica solo, sin reiniciar, en todas las réplicas.

## Propuesta: rol de escritura `fcc_edge_admin`

Hoy el gateway lee con `fcc_gateway_ro` (solo lectura) y escribe el registro con `fcc_gateway_log` (solo `insert` en `traffic_log`). FCC necesita un tercer rol para escribir la configuración de los negocios. **Es una propuesta: no está aplicada en `poc/db/`.**

```sql
create role fcc_edge_admin login password :'fcc_edge_admin_password';
grant usage on schema edge to fcc_edge_admin;

-- Lo que es de cada negocio.
grant select, insert, update, delete on
  edge.tenant_edge, edge.channel_binding, edge.api_key,
  edge.inbound_connection, edge.outbound_connection
  to fcc_edge_admin;

-- Solo en local: en AWS los secretos van a Secrets Manager.
grant select, insert, update, delete on edge.dev_secret to fcc_edge_admin;

-- Nunca: traffic_log, route, cluster, plan_limit, service_credential ni config_version.

-- El trigger que sube la versión corre con los permisos de quien hace el cambio, y fcc_edge_admin no puede
-- escribir config_version. Se cambia para que corra con los permisos de su dueño.
alter function edge.bump_version() security definer set search_path = edge, pg_temp;
```

- **Por qué no `route`, `cluster` ni `plan_limit`:** un error ahí afecta a todos los negocios, no a uno. Los cambia operación.
- **Por qué no `traffic_log`:** es el registro de lo que pasó; nadie fuera del gateway debería poder cambiarlo.
- **Por qué `security definer`:** sin eso, un `insert` de FCC fallaría al subir la versión. La alternativa, dar `update` sobre `config_version`, dejaría a FCC cambiar la versión sin cambiar nada.
- Lo decide Rubén con FCC.
