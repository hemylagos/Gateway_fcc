# Lo que FCC tiene que llenar en `edge.*` (FCC-04)

El gateway no tiene base de datos propia de clientes. Lee el esquema `edge` de PostgreSQL y se actualiza solo cuando algo cambia (ADR-021 D5): cada cambio sube `edge.config_version` y avisa a las réplicas con `pg_notify`. Este documento dice qué tablas hay, quién escribe cada una, qué columnas son obligatorias y qué pasa si un dato está mal.

**El código que llena las tablas es de FCC.** Aquí solo está el contrato. Fuente: `poc/db/init.sql` y `poc/db/migraciones/` (`003` a `006`), revisados contra el código del gateway el 2026-12-21 (`CAMBIOS-GATEWAY-8.md`, 3.6).

## Resumen

| Tabla | Qué es | Quién la escribe | Si un dato está mal |
|---|---|---|---|
| `tenant_edge` | Un negocio: plan y si está activo o suspendido | FCC, al dar de alta, cambiar de plan o suspender | PostgreSQL lo rechaza (`check`) |
| `channel_binding` | Qué número o cuenta de WhatsApp, Messenger o Instagram es de cada negocio | FCC, al conectar un canal | PostgreSQL lo rechaza; un mensaje de un número sin negocio recibe `200` y **no llega a FCC**: queda en `traffic_log` como `orphan_channel` |
| `api_key` | Claves de cada negocio para rutas con credencial del gateway, como hash. Hoy solo las usa la demo: la API pública de FCC (`/v1`) valida sus propias credenciales y **no usa esta tabla** | Nadie en UAT | Una clave que no está da `401 invalid_credentials` |
| `inbound_connection` | Webhooks de los sistemas del negocio hacia FCC (`/hooks/{id}`) | FCC, al configurar una integración | Se excluye esa conexión y aparece en `excluded` (ver abajo) |
| `outbound_connection` | Conexiones de salida hacia el ERP, la tienda o el CRM del negocio | FCC, al configurar una integración | Se excluye esa conexión, aparece en `excluded` de `/edge/status` y da `409 invalid_connection` |
| `dev_secret` | Secretos (solo en local; en AWS, Secrets Manager) | FCC, solo con `edge.guardar_credencial_salida`; los demás, el operador | Un secreto que falta excluye la conexión de salida, o la de entrada con `hmac`, que lo usa |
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
| `status` | No (`active`) | `active` o `suspended`. Suspendido: las rutas con credencial del gateway dan `403 tenant_suspended` (en `/v1` lo rechaza FCC) y los mensajes de WhatsApp se reenvían marcados con `X-Fcc-Tenant-Status: suspended`, para no perderlos (FCC-03) |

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
| `secret_ref` | Salvo `none` | Nombre del secreto. **FCC no la escribe:** la pone `edge.guardar_credencial_salida` (`fcc/{negocio}/{conexion}`). Para `basic`, el secreto es `usuario:clave`; para `oauth2_cc`, el `client_secret`; para `hmac`, la llave de la firma |
| `allowed_hosts` | Sí | Los hosts a los que se puede llamar. Al menos el de `base_url` |
| `timeout_ms` | No (5000) | De 100 a 30 000 |
| `timeouts_contrato` | No (`{}`) | Tiempo por contrato, p. ej. `{"productos": 8000}` |
| `es_sistema_prueba` | No (`false`) | **Solo la pone el operador.** `true` solo para simuladores: permite `http://` e IP privadas |
| `reconoce_idempotencia` | No (`false`) | `true` solo si el sistema del negocio descarta un repetido por su `Idempotency-Key`. Ver «Cuándo repite el gateway una llamada» (migración `006`) |
| `active` | No (`true`) | `false`: `404 unknown_connection` |

**Qué valida el gateway:**
- **`409 invalid_connection`: la conexión existe, pero está mal configurada** (aparece en `excluded` y en el registro, con el motivo) si: `base_url` no es una URL `http(s)` o lleva usuario, `?` o `#`; `allowed_hosts` está vacío; falta el secreto; el secreto de `basic` no es `usuario:clave`; la credencial tiene saltos de línea u otros caracteres que no se pueden enviar; el encabezado de `api_key` o de `hmac` no es un nombre válido; `token_url` no es `http(s)` o lleva usuario, `?` o `#`; falta `client_id`; un tiempo está fuera de 100 a 30 000. La respuesta no dice el motivo.
- **`404 unknown_connection`** si el negocio no tiene esa conexión o está con `active = false`. La conexión mal configurada de otro negocio también da `404`: no se revela que existe.
- **Un `409` del ERP no es este:** ese trae `X-Fcc-Upstream-Status` y no `X-Fcc-Error`.
- **Se rechaza cada llamada** con `403 destination_blocked`, para que FCC vea la causa, si: es `http://` en una conexión que no es de prueba; el host no está en `allowed_hosts`; el destino es una IP interna o de metadatos. **`token_url` pasa por la misma revisión**: su host también tiene que estar en `allowed_hosts`.
- **`502 token_unavailable`** si el servidor de tokens de `oauth2_cc` no responde o no da un token.
- **`500 internal_error`** si falla el propio gateway. Como todo error del gateway, trae `X-Fcc-Error`, y el `traceId` sirve para buscarlo en el registro.

**Cuándo repite el gateway una llamada** (hasta 2 veces más, con espera creciente):

| Llamada | `reconoce_idempotencia = false` | `= true` y con `Idempotency-Key` |
|---|---|---|
| GET o HEAD | Ante tiempo agotado, conexión cortada, `502`, `503`, `504` o si no se pudo conectar | Igual |
| POST, PUT, PATCH o DELETE: no se pudo abrir la conexión (DNS, TCP o TLS) | Se repite: no llegó nada | Se repite |
| POST, PUT, PATCH o DELETE: tiempo agotado, conexión cortada, `502`, `503` o `504` | **No se repite** | Se repite |

- **Con `true` pero sin `Idempotency-Key`**, se trata como `false`.
- **`Idempotency-Key` siempre llega al sistema**, en los dos casos.
- **Un tiempo agotado al conectar cuenta como tiempo agotado:** no se distingue de un sistema que recibió la llamada y tardó.
- **Con `oauth2_cc`, un `401` se repite una vez** con un token nuevo, en cualquier método: el sistema no hizo nada.
- **Ante `upstream_timeout` o `upstream_unreachable`, o un `502`, `503` o `504` del sistema, en una llamada que crea o cambia algo, FCC no debe repetir sin revisar antes:** el sistema pudo haberla hecho. `upstream_unreachable` cubre tanto «no se pudo conectar» como «se cortó a la mitad».

### `edge.dev_secret` (solo en local)

| Columna | Obligatoria | Qué va |
|---|---|---|
| `secret_ref` | Sí | El nombre que usan `secret_refs` y `secret_ref` (p. ej. `erp/farmacia-a`) |
| `value` | Sí | El secreto |

En AWS esta tabla no existe: el secreto va en Secrets Manager con el mismo nombre y el gateway lo lee de ahí. FCC no puede leer los secretos de los ERP después de guardarlos.

## Tablas del operador

No son de un negocio: cambian poco y las cambia alguien de operación.

- **`route` y `cluster`:** las rutas son fijas por familia (`/webhooks/meta`, `/hooks/{id}`, `/v1/...`, `/api`, `/hubs`). Un negocio nuevo no agrega rutas.
- **`plan_limit`:** (`plan_code`, `route_family`, `permits`, `window_seconds`, `capture_body`). Espera la lista única de planes (FCC-05).
- **`service_credential`:** las claves de servicio de FCC para la salida, como hash.

### `/v1`, la API pública de FCC

El gateway la deja pasar sin revisar la credencial (`auth_mode = 'none'`, `CAMBIOS-GATEWAY-15.md`). FCC valida la credencial, los permisos, la empresa suspendida, el módulo encendido y los límites por integración y por empresa.

- **Llega sin cambios:** la ruta, la consulta, `Authorization` y el cuerpo.
- **No llega:** ningún `X-Fcc-*` puesto desde afuera. Tampoco llega `X-Fcc-Tenant-Id`, porque el gateway no sabe de qué negocio es la llamada.
- **Límites del gateway, contra el abuso:** 600 llamadas por minuto por IP en cada réplica (`429` sin cuerpo) y 128 KiB por cuerpo (`413 body_too_large`). Con muchos cuerpos de más de 64 KiB a la vez, `503 large_bodies_busy`.
- **El registro del gateway guarda la ruta, sin la consulta y sin el negocio.** Por eso la ruta no debe llevar datos personales, como un teléfono o un documento.

### `/webhooks/proveedor/{clave}`, los proveedores de WhatsApp

Para empresas con su número en un proveedor y no en Meta directo (`CAMBIOS-GATEWAY-16.md`). El gateway no valida la firma ni busca la empresa: lo hace FCC. Estos canales **no van en `channel_binding`**.

- **Ruta:** `GET` y `POST`, con `{clave}` igual a `prov-` y 32 caracteres hexadecimales. Cualquier otra forma da `404` sin llegar a FCC.
- **Llega sin cambios:** la consulta, el cuerpo y los encabezados del proveedor, byte por byte. **No llegan** los `X-Fcc-*` puestos desde afuera, los que HTTP reserva para la conexión (`Connection`, `Proxy-Authorization`) y los `X-Forwarded-*`, que pone el gateway.
- **La respuesta de FCC vuelve igual.** Si FCC no responde en 5 segundos (60 en local), el proveedor recibe `503`.
- **Límites del gateway:** 1 MiB por cuerpo (`413 body_too_large`), el cupo por IP de `/webhooks` y, con muchos cuerpos de más de 64 KiB a la vez, `503 large_bodies_busy`. No hay límite por plan ni revisión de suspensión, porque el gateway no sabe de qué negocio es.
- **La cola de entrada no los guarda:** van directo a FCC.
- **El registro guarda `/webhooks/proveedor`,** sin la clave, los encabezados ni la consulta.

## Cómo rotar una clave sin cortar el servicio

La regla es la misma en todos los casos: **dos activas, se cambia el cliente, se retira la vieja.**

| Qué | Paso 1: agregar la nueva | Paso 2 | Paso 3: retirar la vieja |
|---|---|---|---|
| API key de un negocio (`api_key`) | Fila nueva con el hash nuevo y otro `credential_id` | El negocio cambia a la clave nueva | `active = false` en la vieja (o borrarla) |
| Webhook con API key (`inbound_connection.key_hashes`) | Agregar el hash nuevo al arreglo: quedan dos | El sistema del negocio cambia de clave | Quitar el hash viejo del arreglo |
| Webhook con HMAC (`inbound_connection.secret_refs`) | Secreto nuevo y su nombre en el arreglo: quedan dos | El sistema del negocio firma con el nuevo | Quitar el nombre viejo y borrar el secreto |
| Clave de servicio de FCC (`service_credential`) | Fila nueva con el hash nuevo | FCC cambia `X-Fcc-Service-Key` en todas sus instancias | `active = false` en la vieja |
| Credencial del ERP (incluido el `client_secret` de `oauth2_cc`) | Crear la nueva en el ERP. **El ERP tiene que aceptar las dos** mientras dura el cambio | `edge.guardar_credencial_salida` con la nueva: el gateway la toma en menos de un segundo | Retirar la vieja en el ERP |

Cada paso es un cambio en la base: el gateway lo aplica solo, sin reiniciar, en todas las réplicas.

## Qué recibe FCC con la cola de entrada

Solo cuando la cola esté encendida (AV-24 y AV-25). FCC recibe el mismo `POST`, con la misma ruta, cuerpo, firma y encabezados `X-Fcc-*`. Cambia lo siguiente:

- **Puede llegar repetido.** Si algo se corta antes de confirmar, se entrega otra vez. FCC tiene que descartarlo por el id del mensaje.
- **Responder `2xx` apenas el mensaje esté guardado**, sin esperar adjuntos ni al bot. FCC recibe como máximo 8 a la vez: si tarda 500 ms, son unos 15 por segundo; si tarda 2 s, unos 4.
- **`GET /health` decide.** Ante un `500`, `502`, `504` o más de 30 segundos sin respuesta: si `/health` da `2xx`, el problema es el mensaje y tras 5 intentos va a fallidos; si no, el worker espera a FCC sin límite. Si `/health` no existe, un mensaje malo frena su cola.
- **Un `4xx` manda el mensaje a fallidos** sin repetirlo. Para pedir espera, FCC responde `429` o `503`.
- **`X-Fcc-Tenant-Status` y `X-Fcc-Limit-State` son los del momento en que llegó.** Si el mensaje esperó en la cola, el negocio pudo cambiar de estado después.

## Rol de escritura `fcc_edge_admin`

Con este rol FCC guarda los negocios, sus números y sus conexiones de salida (AV-22). Está en `poc/db/migraciones/005-fcc-edge-admin.sql`; la contraseña es `FCC_EDGE_ADMIN_PASSWORD` del `.env`.

| Tabla | Qué puede hacer FCC |
|---|---|
| `tenant_edge`, `channel_binding` | Leer, crear y cambiar. No borrar: se suspende (`status`) o se desactiva (`active`) |
| `outbound_connection` | Leer, crear y cambiar, menos `secret_ref` y `es_sistema_prueba`. Se borra con `edge.borrar_conexion_salida` |
| `dev_secret` | Nada. La credencial se guarda con `edge.guardar_credencial_salida` y no se puede leer |
| `api_key`, `inbound_connection` | Nada todavía: FCC aún no las usa |
| `route`, `cluster`, `plan_limit`, `service_credential`, `traffic_log`, `config_version` | Nada: son del operador o del gateway |

**Crear una conexión**, todo en una transacción corta, para que el gateway nunca la vea a medias:

```sql
begin;
insert into edge.outbound_connection (tenant_id, conexion, base_url, auth_strategy, auth_settings, allowed_hosts)
values (:negocio, 'tickets', 'https://api.ejemplo.com', 'bearer', '{}', '{api.ejemplo.com}');
select edge.guardar_credencial_salida(:negocio, 'tickets', :clave);
commit;
```

**Cambiar la credencial:** otra vez `edge.guardar_credencial_salida`. **Borrar la conexión y su credencial:** `select edge.borrar_conexion_salida(:negocio, 'tickets');` (`true` si existía).

Lo que FCC tiene que tener en cuenta:

- **La clave va siempre como parámetro** de la consulta, nunca escrita dentro del SQL. Si una llamada falla, PostgreSQL escribe el SQL en su registro; para este rol está apagado (`log_min_error_statement`), pero el parámetro es la protección principal. No enciendas `log_statement`, `log_min_duration_statement` ni `log_parameter_max_length_on_error` en esta base.
- **Quita los espacios y saltos de línea de los extremos** antes de guardar la clave. Una clave `bearer` o `api_key` solo admite caracteres ASCII visibles y espacios; `basic` y `oauth2_cc` no admiten saltos de línea. Si no, la conexión queda en `409 invalid_connection`.
- **Si cambia `base_url`, `allowed_hosts`, `auth_strategy` o `auth_settings`, la credencial se desconecta** y hay que escribirla de nuevo. Así nadie puede apuntar la conexión a su propio servidor y recibir la clave. La pantalla debe avisarlo.
- **Ese cambio también quita `es_sistema_prueba`.** Una conexión a un simulador local (`http://` o IP interna) queda en `403 destination_blocked` hasta que el operador la marque otra vez.
- **Si cambia `base_url`, `reconoce_idempotencia` vuelve a `false`**, aunque el mismo `update` la ponga en `true`: el sistema nuevo quizá no reconoce la clave. Se enciende después, en otro `update`. Cambiar solo `reconoce_idempotencia` no desconecta la credencial.
- **La clave desconectada sigue guardada** hasta que se escriba otra o se borre la conexión.
- **En AWS**, las dos funciones son el único punto que cambia: guardarán en Secrets Manager.

**Por qué no puede leer `dev_secret`:** si alguien entra a FCC, no se lleva las claves de todos los negocios. **Por qué `bump_version` es `security definer`:** el trigger sube `config_version`, una tabla que FCC no puede escribir.
