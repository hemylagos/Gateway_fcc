# Prueba de concepto · Gateway de entrada FCC

Valida los riesgos principales de la [ADR-021](../docs/adr/ADR-021-gateway-propio-yarp.md) y la [SPEC-008](../docs/specs/SPEC-008-gateway-entrada.md) antes de construir el gateway definitivo.

## Qué demuestra

| Pregunta | Cómo se prueba | Criterio |
|---|---|---|
| ¿Se puede dar de alta un cliente **sin reiniciar** el gateway? | `INSERT` en `edge` con 2 réplicas bajo tráfico; ambas lo atienden en ≤ 5 s | CA-17 |
| ¿Una ruta nueva se reconoce sin reinicio, aunque venga junto a una inválida? | Ruta válida + ruta rota en la misma transacción | CA-18 |
| ¿El gateway resuelve el tenant de Meta sin credencial? | Firma `X-Hub-Signature-256` + `entry[].id` → `channel_binding` | CA-01 a CA-04 |
| ¿Es compatible con distintos sistemas de clientes sin código? | HMAC estilo Shopify (base64), HMAC genérico (hex, prefijo, marca de tiempo), API key con rotación | CA-20, CA-21 |
| ¿Los límites funcionan con varias réplicas? | Contador compartido en Redis; webhooks de Meta nunca se rechazan | CA-07, CA-08 |
| ¿Sobrevive a caídas? | Se apagan Redis, PostgreSQL y una réplica durante la demo | CA-09, CA-12, CA-14, CA-19 |
| ¿FCC puede llamar al ERP de cada negocio sin tener su host ni su clave? | Rol `egress` (`gateway-out`): conexión por negocio, credencial, SSRF, reintentos y circuit breaker | ADR-021 D6, CAMBIOS-GATEWAY-6 |

## Resultado (2026-12-14)

`demo.ps1` desde una base limpia: **33 de 33 verificaciones OK**.

**Actualización 2026-12-16:** con las correcciones del documento de cambios, JWT y los acuerdos con FCC, la demo tenía 47 verificaciones (**47 de 47 OK, dos corridas seguidas**). Con la segunda revisión (`/Edge/status` con mayúsculas) tiene **48: 48 de 48 OK**. Detalle en [docs/pruebas/informe-cambios-gateway.md](../docs/pruebas/informe-cambios-gateway.md).

**Actualización 2026-12-18 (avance 3):** el registro de tráfico se guarda en PostgreSQL (`edge.traffic_log`) y la demo comprueba que cada llamada quede guardada con su `trace_id`: **49 verificaciones**. Además hay pruebas automáticas del código (Meta, HMAC de conexiones, JWT, límite sin Redis y registro), que corren sin Docker con `dotnet test Fcc.Gateway.Poc.slnx`.

| Medición | Valor |
|---|---|
| Alta de un cliente nuevo visible en las 2 réplicas, sin reinicio | 744 ms (meta ≤ 5 s) |
| Tráfico de otro tenant durante el alta | 1678 llamadas, 0 errores |
| Ruta nueva activa en las 2 réplicas, con una ruta inválida en el mismo cambio | 714 ms; la inválida excluida y reportada |
| Webhooks con una réplica apagada | 20 de 20 entregados |

**Actualización 2026-12-19 (salida hacia el ERP):** el mismo binario corre con `Edge__Role=egress` como `gateway-out`, en `127.0.0.1:8083`. FCC llama a `/salida/{conexion}{ruta}` con su clave de servicio, y el gateway pone el destino y la credencial del ERP de ese negocio. La demo agrega una sección con el backend echo como ERP, y las pruebas automáticas cubren el contrato completo (`SalidaTests.cs`). Detalle en la entrada AV-08 de la [bitácora](../docs/bitacora-correcciones.md). Con la revisión `CAMBIOS-GATEWAY-7.md` (AV-09), la ruta hacia el ERP se decodifica una sola vez y rechaza `..` escondido (`..%2F`, `..%5C` y, desde AV-10, `..;`), y el registro guarda solo `/salida/{conexion}`. 

**Actualización 2026-12-21 (`CAMBIOS-GATEWAY-8.md`):** la salida también rechaza `..;` (AV-10). `/edge/status` muestra `lastReload` (versión, hora, duración, si salió bien y cuántos elementos quedaron excluidos), y cada elemento excluido nuevo deja **un** aviso en el registro, que no se repite mientras siga igual (CA-18, AV-11). Además: una réplica que arranca sin PostgreSQL responde `503 no_config` hasta que la base vuelve, sin caché en disco (CA-12, AV-13); la función de enmascarado está lista para S3 (CA-13, AV-12); y con `OTEL_EXPORTER_OTLP_ENDPOINT` el gateway exporta sus trazas por OpenTelemetry, con la traza de afuera como *span link* (COR-06, AV-14). Para verlas: `docker compose --profile trazas up -d` y http://localhost:16686. Con `Jwt:Authority`, `/readyz` da `503 jwks_unavailable` mientras no haya llaves de la identidad de FCC, y `/edge/status` muestra `jwksStale` si la identidad se cae después (FCC-07, AV-16). Lo que FCC tiene que llenar en `edge.*` está en [contrato-edge-fcc.md](../docs/contrato-edge-fcc.md) (FCC-04, AV-15). La salida además habla OAuth2 (`oauth2_cc`, con el token en memoria y la URL del token bajo la misma revisión SSRF) y firma con HMAC (`hmac`), con la migración `004` (AV-17). La demo tiene **66 verificaciones**.

**Actualización 2026-12-21 (`CAMBIOS-GATEWAY-9.md`):** el gateway puede leer el token de FCC: `JWT_TENANT_CLAIM=empresa_id` y `JWT_CREDENTIAL_CLAIMS=client_id,sub` en el `.env` (AV-19). Sin nada, queda como siempre (`tenant_id` y `client_id`). Lo que hay que poner para FCC está en `db/locales/fcc-local.sql`; con eso activo, la parte de JWT de la demo falla. `dotnet test` tenía 220 pruebas.

**Actualización 2026-12-22 (revisión de la entrada y la salida, AV-20):** una conexión de `/hooks` o un límite de plan mal cargado se excluye solo, sin frenar la recarga de los demás negocios. Los errores internos quedan en el registro con su código real, y cuando el ERP no responde el registro dice por qué. Todo `/webhooks` usa el límite por IP de Meta. `dotnet test` tenía 264 pruebas.

**Actualización 2026-12-22 (`CAMBIOS-GATEWAY-10.md`):** FCC guarda la credencial de cada negocio con el rol `fcc_edge_admin` y no puede volver a leerla (AV-22). Una conexión que existe pero está mal configurada responde `409 invalid_connection`, y no `404` (AV-23). Los webhooks de Meta admiten hasta 3 MiB (AV-21). La demo tiene 73 comprobaciones y `dotnet test`, **285 pruebas**. Detalle en el [contrato](../docs/contrato-edge-fcc.md).

**Actualización 2026-12-22 (`CAMBIOS-GATEWAY-12.md`, etapa 1):** los webhooks de Meta se pueden guardar en RabbitMQ antes de responder (AV-24). Nace **apagado** y no cambia nada hasta encenderlo. Ver [Cola de entrada](#cola-de-entrada-opcional). `dotnet test` tenía 306 pruebas.

**Actualización 2026-12-23 (`CAMBIOS-GATEWAY-12.md`, etapas 2 a 4):** el worker `gateway-entrega` entrega a FCC lo que está en la cola (AV-25), y los mensajes que FCC no acepta quedan en fallidos y se reenvían con `reenviar-fallidos.ps1` (AV-26). Todo sigue apagado por defecto. La demo pasa 73 de 73 con la cola apagada y encendida. `dotnet test` tenía 339 pruebas.

**Actualización 2026-12-23 (`CAMBIOS-GATEWAY-13.md`):** la salida ya no repite un pedido o un ticket si el sistema del negocio no reconoce `Idempotency-Key` (AV-27). Es un dato por conexión, `reconoce_idempotencia`, apagado por defecto. **Una base ya creada necesita la migración `006` antes de levantar esta versión.** La demo tiene 75 comprobaciones. `dotnet test` tenía 362 pruebas.

**Actualización 2026-12-23 (`CAMBIOS-GATEWAY-14.md`):** el mensaje de punta a punta con FCC real pasó (AV-07), con la versión `d0f90b3`. Con `db/locales/fcc-local.sql` cargado, `/webhooks/meta` va a FCC, y **hay que regresarla a `echo` antes de correr la demo** (AV-29): el comando está en ese archivo. `META_APP_SECRET` del `.env` tiene que ser igual a `WhatsApp:AppSecret` de FCC. Si no, el gateway rechaza todos los mensajes con `401 invalid_signature`. Cópiala a mano y nunca la escribas en el repositorio. `dotnet test` tenía 367 pruebas.

**Actualización 2026-12-26 (`CAMBIOS-GATEWAY-15.md`):** `/v1` lleva a la API pública de FCC, que valida la credencial (AV-32). En UAT está apagada hasta poner `RUTAS_API=true`. Con `db/locales/fcc-local.sql` cargado, `/v1` también va a FCC, y **hay que regresarla antes de correr la demo**: los comandos están en ese archivo. `dotnet test` tenía 376 pruebas.

**Actualización 2026-12-28 (`CAMBIOS-GATEWAY-16.md`):** ruta nueva para los avisos de proveedores de WhatsApp, apagada en UAT (AV-33). **`nginx.conf` cambió:** después de actualizar, corre `docker compose up -d --force-recreate lb`. `dotnet test` tenía 402 pruebas.

**Actualización 2026-12-28 (`CAMBIOS-GATEWAY-18.md`):** GitHub corre `dotnet test`, las imágenes, los archivos de Kubernetes y la demo en cada subida (AV-35). `dotnet test` tiene **414 pruebas**. La carga y las caídas están medidas en [el informe](../docs/pruebas/informe-carga-gateway.md) (AV-37), y muchos avisos grandes a la vez ya no tumban el pod (AV-38). El resultado se ve en la pestaña *Actions*; el archivo es `.github/workflows/pruebas.yml`.

**Hallazgo:** con Redis caído, cada llamada tardaba ~1 s porque se esperaba la reconexión. Se agregó un camino rápido al límite local (ver ADR-021 D4): ahora tarda 1–3 ms.

Son mediciones en una sola máquina con Docker Desktop; no reemplazan la prueba de carga en AWS (SPEC-008 CA-14 y CA-15).

## Cómo correrla

Requisitos: Docker Desktop corriendo.

**Secretos.** Ningún secreto está escrito en el repositorio. Las claves de PostgreSQL, el app secret y el verify token de Meta, las API keys de prueba y los secretos HMAC se leen de un archivo `.env` que **no se sube a git** (está en `.gitignore`). `.env.example` es la plantilla. La primera vez, genera el tuyo con valores aleatorios. Si ya tienes un `.env` de antes, el mismo script le agrega las variables nuevas (`TRAFFIC_DB_PASSWORD`, `FCC_EDGE_ADMIN_PASSWORD`, `FCC_SERVICE_KEY`, `ERP_SIM_KEY`) sin cambiar las que ya tienes; sin ellas `docker compose` no arranca:

```powershell
cd poc
Set-ExecutionPolicy -Scope Process Bypass -Force   # solo si Windows bloquea los scripts; afecta solo a esta ventana
.\crear-env.ps1
```

Luego levanta todo y corre la demo:

```powershell
docker compose up -d --build
.\demo.ps1
```

`lb` (nginx) vuelve a preguntar la IP de cada gateway cada 5 s (`resolve` en `nginx.conf`, AV-18): después de reconstruir o reiniciar un gateway ya no hace falta `docker compose restart lb`. Tarda unos segundos en seguir el cambio.

Pruebas automáticas del código (no necesitan Docker; deben terminar con `Con error: 0`):

```powershell
dotnet test Fcc.Gateway.Poc.slnx
```

Si cambias el `.env` después de crear la base, recréala: `docker compose down -v; docker compose up -d --build`.

Para probar a mano, una cosa a la vez: `. .\probar.ps1` y luego `Ayuda`.

| Servicio | URL |
|---|---|
| Balanceador (hace de ALB) | http://localhost:8080 |
| Réplica a / b | http://localhost:8081 · http://localhost:8082 |
| Estado de una réplica (el balanceador responde 404 en `/edge/`) | http://localhost:8081/edge/status |
| Salida hacia el ERP (`gateway-out`, rol `egress`). Solo para FCC en esta máquina | http://localhost:8083/salida/{conexion}{ruta} · estado en http://localhost:8083/edge/status |
| Backend de prueba (echo), directo y sin pasar por el gateway | http://localhost:8090 |
| PostgreSQL | `localhost:55432` (usuario `postgres`, clave `POSTGRES_PASSWORD` de tu `.env`). Si ese puerto está ocupado, define `EDGE_DB_PORT` en el `.env` |

Todos los puertos escuchan solo en `127.0.0.1`: no se ven desde otras máquinas. Para que otra persona pruebe, se publica **solo el 8080** con un túnel (ver [docs/pruebas/informe-cambios-gateway.md](../docs/pruebas/informe-cambios-gateway.md), parte 2) y se cierra al terminar. **El 8083 (salida) no se publica nunca**: quien llegue ahí con la clave de servicio puede llamar al ERP de cualquier negocio.

**Salida hacia el ERP.** FCC llama así (desde la máquina, a `http://localhost:8083`; el nombre `gateway-out:8080` solo existe dentro de Docker):

```
GET /salida/erp/api/farmacia/clientes?documento=0801199012345
X-Fcc-Service-Key: <FCC_SERVICE_KEY del .env>
X-Fcc-Tenant-Id: 11111111-1111-1111-1111-111111111111
X-Fcc-Contrato: clientes
```

Si el ERP respondió, FCC recibe su código y su cuerpo con `X-Fcc-Upstream-Status`. Si el gateway no llegó o no dejó pasar, recibe `X-Fcc-Error` y `{"error","traceId"}`. La conexión `erp-echo` (en la demo) va al backend echo; la conexión `erp` de `db/locales/fcc-local.sql` va al simulador de ERP de FCC en el puerto 5182, con la clave `ERP_SIM_KEY` del `.env` (copia ahí el `Erp:Clave` de los *user-secrets* del simulador y recrea la base). Prueba a mano: `Probar-Salida`.

**API pública de FCC.** Con FCC real, en UAT o con `fcc-local.sql`, `/v1` pasa sin credencial del gateway: `Authorization` llega igual a FCC, que valida todo (AV-32). El gateway pone un cupo de 600 llamadas por minuto por IP en cada réplica (`Edge__ApiPerIpPerMinute`) y un máximo de 128 KiB por cuerpo (`413 body_too_large`). Lo que sigue es solo de la demo.

**Proveedores de WhatsApp.** Con FCC real, `GET` y `POST` de `/webhooks/proveedor/{clave}` pasan sin credencial del gateway: FCC comprueba la firma (AV-33). El cuerpo y los encabezados llegan byte por byte, hasta 1 MiB. La `{clave}` no queda en ningún registro. Con FCC caído, `503`.

**API con JWT, en la demo.** `/v1` acepta `Authorization: Bearer <jwt>` o `X-Api-Key`. En local, los tokens se firman con `JWT_DEV_SIGNING_KEY` del `.env` (emisor `fcc-dev`, audiencia `fcc-api`, claim `tenant_id`): `Probar-Jwt`. En AWS se usa `Jwt__Authority` con las claves de la identidad de FCC.

**Base creada antes del 2026-12-16.** Aplica la migración en lugar de borrar la base:

```powershell
Get-Content db\migraciones\001-cambios-gateway.sql -Raw | docker compose exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d fcc
```

**Base creada antes del 2026-12-18.** Crea la tabla `edge.traffic_log` y el rol que escribe en ella (toma la clave `TRAFFIC_DB_PASSWORD` del contenedor, sin escribirla en la consola), o borra la base con `docker compose down -v`:

```powershell
Get-Content db\migraciones\002-traffic-log.sql -Raw | docker compose exec -T postgres sh -c 'psql -v ON_ERROR_STOP=1 -U postgres -d fcc -v traffic_db_password="$TRAFFIC_DB_PASSWORD"'
```

**Base creada antes del 2026-12-19.** Crea las tablas de la salida y la columna `contrato` del registro. Los datos de la demo (la clave de servicio y la conexión `erp-echo`) necesitan los secretos, así que en ese caso lo más simple es `docker compose down -v; docker compose up -d --build`. Solo las tablas:

```powershell
Get-Content db\migraciones\003-salida.sql -Raw | docker compose exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d fcc
```

**Base creada antes del 2026-12-21.** Permite las estrategias `oauth2_cc` y `hmac` en la salida (AV-17). Se puede correr más de una vez:

```powershell
Get-Content db\migraciones\004-salida-oauth2-hmac.sql -Raw | docker compose exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d fcc
```

**Base creada antes del 2026-12-22.** Crea el rol `fcc_edge_admin` y las funciones con las que FCC guarda credenciales (AV-22). No borra datos y se puede correr más de una vez. Primero agrega la contraseña al `.env` y recrea los contenedores, para que PostgreSQL la reciba (los datos se conservan):

```powershell
.\crear-env.ps1
docker compose up -d --build
docker compose exec -T postgres sh -c 'psql -v ON_ERROR_STOP=1 -U postgres -d fcc -v fcc_edge_admin_password=$FCC_EDGE_ADMIN_PASSWORD -f /fcc/005-fcc-edge-admin.sql'
```

El archivo se lee dentro del contenedor, y no con `Get-Content`, porque Windows PowerShell 5.1 daña las tildes de los mensajes.

**Base creada antes del 2026-12-24.** Agrega `reconoce_idempotencia` a las conexiones de salida (AV-27). No borra datos y se puede correr más de una vez. Va **antes** de levantar la versión nueva: sin esa columna, `gateway-out` no puede leer su configuración. Los avisos `NOTICE` son normales:

```powershell
Get-Content db\migraciones\006-reconoce-idempotencia.sql -Raw | docker compose exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d fcc
docker compose up -d --build
```

### Base de datos de UAT

Para desplegar en el clúster, sigue la [guía de Kubernetes](k8s/README.md). Para probar esos archivos antes en tu máquina, usa [`k8s-local`](k8s-local/README.md).

`db/uat/crear-base.sh` crea las tablas, los roles y las rutas hacia FCC, **sin los negocios inventados de la demo**. Se puede repetir sin borrar datos, y va antes de levantar cada versión nueva. La base tiene que existir y estar vacía. El administrador no necesita ser superusuario, pero sí poder crear roles. Las variables que recibe están al inicio del archivo; las contraseñas son propias de UAT, nunca las de un `.env` local.

| Ruta | En UAT |
|---|---|
| `/webhooks/meta` y `/webhooks/whatsapp` | Encendidas, hacia `FCC_URL` |
| `/api` y `/hubs` (consola de FCC) | Apagadas. Se encienden con `RUTAS_CONSOLA=true`, solo si la consola entra por el gateway. Van sin credencial del gateway, porque FCC valida su propio token: el acceso se cierra a la red interna |
| `/v1` (API pública de FCC) | Apagada. Se enciende con `RUTAS_API=true` cuando FCC la tenga lista. Va sin credencial del gateway, porque FCC valida todo, y a diferencia de la consola se publica hacia afuera |
| `/webhooks/proveedor/{clave}` (proveedores de WhatsApp) | Apagada. Se enciende con `RUTAS_PROVEEDOR=true`. Va sin credencial del gateway, porque solo FCC conoce el token de cada canal |
| `/hooks` | Apagada: FCC no la atiende |

Los negocios, sus canales y sus conexiones los carga FCC ([contrato](../docs/contrato-edge-fcc.md)). Mientras no exista la lista de planes (FCC-05), no hay límite por plan.

> **`WARNING: sin superusuario...` al correrlo:** es normal en un PostgreSQL administrado, como el de Azure. Si una llamada de FCC falla, su SQL puede quedar en el registro de PostgreSQL; por eso FCC manda la credencial siempre como parámetro.

### Cola de entrada (opcional)

Con la cola encendida, el gateway guarda cada webhook de Meta en RabbitMQ y responde `200` solo cuando RabbitMQ confirma. Si no confirma en 2 segundos, responde `503 queue_unavailable` y Meta reintenta. Un worker aparte, `gateway-entrega`, se los entrega a FCC, uno a la vez por cola y en orden por cliente. `/hooks`, `/v1`, `/api` y `/hubs` no pasan por la cola.

> **No la enciendas todavía con FCC:** faltan los pendientes de FCC de `CAMBIOS-GATEWAY-12.md` y repetir la prueba de punta a punta con la cola encendida (AV-07 pasó sin ella). Sin `ENTREGA_DESTINO`, entrega a `echo`.

**Encenderla.** Agrega las claves al `.env`, descomenta `COLA_ACTIVA=true` (si no está, agrégalo) y levanta con el perfil:

```powershell
.\crear-env.ps1
docker compose --profile cola up -d --build
```

**Ver cómo va.** `http://localhost:8084/edge/status`, el worker: pendientes, edad del más antiguo, fallidos, última entrega, si FCC responde y si la entrega está detenida. `http://localhost:8081/edge/status`, en `cola`: cuántos guardó y rechazó esa réplica. El registro avisa con `Error` si hay fallidos nuevos o si uno lleva más de 60 segundos esperando.

**Qué hace el worker según lo que responde FCC:**

| Respuesta de FCC | Qué hace |
|---|---|
| `2xx` | Entregado |
| Sin conexión, `429`, `503` | Espera y repite sin límite: 1, 2, 5, 10, 30 y luego cada 60 segundos. A los 5 minutos devuelve el mensaje a su cola y consulta `/health` cada 15 segundos |
| Más de 30 segundos, conexión cortada, `500`, `502`, `504` | Si `/health` de FCC está mal, igual que arriba. Si está bien, el problema es ese mensaje: 5 intentos en unos 50 segundos (más lo que tarde FCC) y a fallidos |
| Otro `4xx` | A fallidos, sin repetir |
| 5 mensajes seguidos a fallidos | Se detiene y prueba con uno cada 60 segundos. Se reanuda sola cuando FCC acepta uno |

**Reenviar los fallidos.** Corrige primero la causa. El script muestra cuántos hay por negocio y motivo, sin el contenido, y pide confirmación. Los fallidos nunca se borran solos:

```powershell
.\reenviar-fallidos.ps1
```

**Apagarla.** Comenta `COLA_ACTIVA` en el `.env` y aplica el cambio. Los webhooks vuelven a ir directo a FCC y el worker sigue hasta vaciar las colas:

```powershell
docker compose up -d
```

Cuando `pendientes` y `enMano` estén en 0, detenlo. Los fallidos siguen guardados:

```powershell
docker compose --profile cola stop gateway-entrega rabbitmq
```

**Medir** (cerca de 1 minuto, contra `echo`; opciones al inicio del archivo):

```powershell
dotnet run cola/medir.cs
```

A tener en cuenta:

- **Puede llegar repetido, nunca perderse.** Si algo se corta antes de confirmar, el mensaje se entrega otra vez.
- **Orden:** al encender o apagar la cola con mensajes en camino, y al reenviar fallidos, un mensaje puede llegar después de otro más nuevo.
- **Al volver FCC**, la entrega puede tardar hasta 60 segundos en reanudarse.
- **Número de colas** (`COLA_COLAS`, 8): cambiarlo con mensajes pendientes puede alterar el orden. Al bajarlo, las colas que sobran no se borran y el worker deja de leerlas: vacíalas antes. Si el gateway y RabbitMQ tienen números distintos, algunos mensajes dan `503`; ninguno recibe `200` sin guardarse.
- **Límite por cola** (`COLA_MAX_BYTES`, 1 GiB): al llenarse da `503`, sin borrar lo guardado. Para cambiarlo basta con recrear RabbitMQ. Con menos de 2 GB libres en disco tampoco acepta mensajes. `fcc.entrada.fallidos` no tiene límite: hay que revisarla.
- **Consola web:** `http://localhost:15672`, usuario `fcc_cola_admin`. Muestra las colas, pero no deja leer mensajes de las `fcc.entrada.N`: solo admiten un consumidor. Nunca abras ese puerto con un túnel.
- **Borrar todo, también los mensajes:** `docker compose --profile cola down -v`. Sin `--profile cola`, RabbitMQ y el worker quedan corriendo.
- **Actualizarlo una vez al año:** la 4.4 tiene soporte gratuito hasta el 31 de julio de 2027.

Ver el tráfico: cada llamada queda en `edge.traffic_log` (por partición diaria, se guardan 7 días). Con las pruebas manuales cargadas, `Ver-Trafico` muestra las últimas. El registro de la aplicación (errores, avisos) sigue en la consola:

```powershell
docker compose logs -f gateway-a gateway-b
```

Apagar todo y borrar datos:

```powershell
docker compose down -v
```

## Cómo está armado

```
src/Fcc.Gateway/
  Edge/EdgeProxyConfigProvider.cs   IProxyConfig nueva en cada publicación; cancela el token VIEJO después del cambio
  Edge/EdgeConfigLoader.cs          LISTEN/NOTIFY + consulta periódica, validación por elemento, last-known-good
  Edge/EdgeModels.cs                EdgeData: datos de clientes en FrozenDictionary, reemplazo atómico
  Security/InboundVerifiers.cs      Meta, API key, HMAC configurable
  RateLimiting/TenantRateLimiter.cs Redis (Lua) con caída a límite local
  Pipeline/EdgeMiddleware.cs        limpieza X-Fcc-* → verificación → tenant → límite → encabezados → reenvío → registro
  Salida/SalidaHandler.cs           rol egress: clave de servicio → negocio → conexión → destino → credencial → reintentos → registro
  Salida/SsrfGuard.cs               direcciones bloqueadas, DNS revisado al conectar, HttpClient sin redirecciones ni proxy
  Salida/Resiliencia.cs             circuit breaker por (negocio, host) y límite de llamadas a la vez por negocio
  Cola/                             guarda los webhooks de Meta en RabbitMQ antes de responder (opcional)
  Entrega/                          rol delivery: de la cola a FCC, fallidos, y rol reenvio
  Logging/TrafficLog.cs             canal acotado; descarta el registro, nunca la llamada
  Logging/TrafficLogWriter.cs       guarda el registro en edge.traffic_log por lotes (COPY), sin la parte ?... de la ruta (en la salida, solo /salida/{conexion})
src/Fcc.EchoBackend/                hace de ingesta, de API y de ERP en la demo: devuelve lo que recibió (de la credencial, solo su hash)
db/init.sql                         esquema edge, triggers de versión y NOTIFY, rol de solo lectura (sin datos ni secretos)
db/datos-demo.sql                   negocios, canales, claves y límites inventados de la demo
db/init.sh                          crea la base de la demo con los secretos del .env
db/uat/                             crear-base.sh y rutas-fcc.sql: base de UAT, sin datos de la demo
db/migraciones/                     cambios para bases ya creadas (002: edge.traffic_log y el rol fcc_gateway_log; 003: salida; 004: oauth2_cc y hmac; 005: rol fcc_edge_admin y credenciales; 006: reconoce_idempotencia)
db/salida-demo.sql                  clave de servicio de FCC (hash) y conexión erp-echo de la demo; lo corre init.sh
db/locales/fcc-local.sql            rutas hacia el FCC real en tu máquina (host.docker.internal:5180), también /webhooks/meta, y la conexión erp al simulador de ERP (5182)
tests/Fcc.Gateway.Tests/            pruebas automáticas (dotnet test)
.env.example / crear-env.ps1        plantilla de secretos y generador del .env local (el .env no se sube)
env.ps1                             lee el .env para demo.ps1 y probar.ps1
probar.ps1                          pruebas manuales, una por una
db/Dockerfile                       imagen que crea la base de UAT en el clúster
k8s/                                archivos de Kubernetes para UAT, guía de despliegue y probar-uat.ps1
k8s-local/                          los mismos archivos en un clúster local de kind, para probarlos sin UAT
cola/                               arranque de RabbitMQ (usuarios, permisos y colas) y medir.cs
reenviar-fallidos.ps1               muestra y reenvía los mensajes que FCC no aceptó
```

## Qué NO cubre (queda para la implementación real)

- JWT contra la identidad real de FCC (SPEC-005): la validación ya está (`Jwt__Authority`), pero en local se prueba con una clave HS256 de desarrollo.
- Inbox durable, idempotencia por `wamid` y debounce (SPEC-009): el backend de prueba solo responde.
- Registro a SQS + S3 (la función de enmascarado ya está, `Logging/Enmascarado.cs`): aquí se escribe directo a la tabla particionada `edge.traffic_log` (decisión temporal, sin SQS ni cuerpos).
- Ver las trazas en un sistema de AWS (X-Ray o CloudWatch): en local se ven en Jaeger.
- Secretos en AWS Secrets Manager: aquí están en `edge.dev_secret`.
- Salida: mTLS hacia el ERP (OAuth2 y HMAC ya están, AV-17), y probar OAuth2 contra un ERP real; el circuit breaker y el límite por negocio son de cada réplica, en memoria.
- Limpieza del diccionario local de límites degradados (crece mientras Redis está caído).
- Pruebas de carga y percentiles (RNF-01, RNF-02).



//RESULTADOS DE LA PRUEBA