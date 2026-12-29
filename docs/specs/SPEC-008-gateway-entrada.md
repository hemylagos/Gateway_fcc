# SPEC-008 · Gateway de entrada propio

| Campo | Valor |
|---|---|
| Estado | **Borrador** |
| Iteración | 1 · Fundación de plataforma · mes 0 a 2 · MVP |
| Capa | Plataforma |
| Origen | Nueva |
| Estimación | 13 días-persona en el plan v1.2; **15,5 (rango 10–23)** con el alta sin reinicio y las estrategias de entrada de esta versión, pruebas incluidas. Se ajusta en la revisión del equipo. |
| Decisión | [ADR-021](../adr/ADR-021-gateway-propio-yarp.md) |
| Depende de | SPEC-000 (bootstrap local), SPEC-002 (AWS), SPEC-004 (esquema multi-tenant e inbox), SPEC-005 (identidad OIDC), SPEC-007 (observabilidad) |
| La usan | SPEC-001 (canal Meta), SPEC-009 (ingreso durable), SPEC-031 (API pública), SPEC-038 (widget y SDK), SPEC-041 (tráfico en portales) |

---

## 1. Objetivo

Poner en producción un gateway de entrada propio de FCC, sobre YARP, que sea **la única puerta pública** de la plataforma. Por cada llamada debe:

1. Identificar al tenant.
2. Aplicar los límites de su plan.
3. Asignar la correlación de punta a punta.
4. Registrar la llamada sin frenarla.

Y debe correr con 2 réplicas o más en zonas distintas, sin perder tráfico si una cae.

**Salida de la iteración a la que contribuye:** «El núcleo recibe su primer mensaje, guardado bajo un cliente de prueba, y el failover está medido».

## 2. Alcance

### Dentro

- Servicio `Fcc.Gateway` (.NET 10 + YARP) en modo `ingress`.
- Rutas iniciales:
  - `POST /webhooks/meta` y `GET /webhooks/meta` (verificación de suscripción).
  - `/{v1}/**` hacia la API (con autenticación JWT; en esta iteración apunta a un *backend* de prueba).
  - `POST /hooks/{connectionId}` para webhooks entrantes de sistemas de clientes, con verificación configurable por conexión.
- Alta, suspensión y cambio de plan de clientes **sin reinicio ni despliegue** (ADR-021 D9).
- Estrategias de verificación de entrada del MVP: JWT, API key y firma HMAC configurable (ADR-021 D10).
  - `/healthz` (vida) y `/readyz` (listo).
- Resolución del tenant por JWT y por `channel_binding` de Meta.
- Validación de firma de Meta.
- Límites por tenant y plan, distribuidos en Redis, con degradación local.
- Correlación W3C Trace Context y OpenTelemetry con etiqueta de tenant.
- Registro de tráfico: metadatos en tabla particionada, cuerpos opcionales en S3, con enmascarado, por cola y sin bloquear.
- Configuración en PostgreSQL (esquema `edge`) con caché y recarga sin desplegar.
- Despliegue en AWS con 2 réplicas o más en zonas distintas detrás de WAF + ALB.
- Ambiente local completo en docker compose.

### Fuera (y dónde vive)

| Tema | SPEC |
|---|---|
| Inbox durable, idempotencia por `wamid`, debounce por contacto | SPEC-009 (en esta iteración basta un receptor mínimo que guarda en el inbox de SPEC-004) |
| Endpoints de negocio de la API pública, OAuth2 hacia terceros, OpenAPI | SPEC-031 |
| Gateway de salida, conectores, SSRF | SPEC-020 |
| Widget web / SDK móvil (WebSocket) | SPEC-038 (la SPEC-008 deja el diseño listo, no la ruta) |
| Pantallas de tráfico en portales y reenvío de webhooks | SPEC-041 |
| Alta de planes y límites desde el portal | SPEC-015 (aquí se cargan por *seed*) |

## 3. Requisitos funcionales

### RF-01 · Ruteo
- Las rutas y *clusters* de YARP se cargan desde `edge.route` y `edge.cluster`.
- Un cambio en la base se aplica en **≤ 5 s** en todas las réplicas, sin reiniciar ni desplegar (`LISTEN/NOTIFY` + consulta periódica de respaldo cada 30 s).
- Una configuración inválida se rechaza y se mantiene la última válida (*last-known-good*), con alerta.
- **Validación por elemento**: cada ruta y cluster se valida por separado antes de publicar. Uno inválido se excluye solo y se marca en `edge.route.last_error`; los demás se publican. Una ruta mala nunca bloquea una ruta nueva válida (evita el rechazo completo que hace YARP).
- **Publicación correcta**: cada publicación crea una instancia nueva de `IProxyConfig` con su propio token de cambio; se reemplaza la referencia y después se cancela el token de la configuración anterior.
- Cada réplica expone su `gateway_config_version`; una réplica con versión distinta a la de la base por más de 60 s dispara una alerta.

### RF-09 · Alta de clientes sin reinicio
- Dar de alta un tenant, vincular un canal, crear una credencial o una conexión, suspender o cambiar de plan **no crea ni modifica rutas de YARP**: solo actualiza datos en `edge`.
- Esos datos viven en diccionarios en memoria que se reemplazan de forma atómica al recibir `NOTIFY` o en la consulta periódica.
- El cambio se aplica en **≤ 5 s en todas las réplicas**, sin reinicio, sin despliegue y sin cortar llamadas en curso.
- No existe ninguna API para registrar rutas o clientes directamente en la memoria de una réplica.

### RF-10 · Verificación de entrada configurable por conexión
- `POST /hooks/{connectionId}`: el `connectionId` resuelve el tenant y la estrategia en `edge.inbound_connection`. Un id desconocido o inactivo → **404** (sin revelar si existe).
- Estrategias del MVP:
  - **API key**: encabezado configurable; se compara el hash SHA-256 de la clave en tiempo constante. Se permite más de una clave activa por conexión, para rotar sin cortar.
  - **HMAC**: encabezado, algoritmo (SHA-256 o SHA-1), codificación (hex o base64), prefijo opcional (`sha256=`) y contenido firmado (cuerpo, o marca de tiempo + cuerpo) configurables. Si hay marca de tiempo, tolerancia de ±5 min contra repeticiones.
  - **JWT** (como RF-02).
- Firma o clave inválida → **401**, registrado con `error_code`.
- Cada estrategia es una implementación de `IInboundVerifier`. Agregar una es código del producto, nunca código de un cliente.
- Fuera del MVP (iteración 4): mTLS y token + lista de IP.

### RF-02 · Tenant por JWT (API)
- **Cambio 2026-12-26 (`CAMBIOS-GATEWAY-15.md`):** la API pública de FCC (`/v1`) no usa esto: FCC valida la credencial, la empresa y los límites. El gateway pone 600 llamadas por minuto por IP en cada réplica y 128 KiB por cuerpo (si es mayor → **413**). Lo que sigue vale para rutas con `auth_mode = 'jwt'` o `'jwt_or_api_key'`.
- Valida firma (JWKS de la identidad de FCC, en caché con rotación), `iss`, `aud`, `exp` y `nbf`, con tolerancia de reloj de 30 s.
- Toma `tenant_id` y `client_id` de los claims. Un token sin `tenant_id` → **401**.
- El tenant debe existir y estar activo; si está suspendido → **403** con código `tenant_suspended`.

### RF-03 · Tenant por canal (webhook de Meta)
- `GET /webhooks/meta`: si `hub.mode=subscribe` y `hub.verify_token` coincide con el configurado, responde `hub.challenge` en texto plano; si no → **403**.
- `POST /webhooks/meta`:
  1. Lee el cuerpo crudo (máximo 3 MiB, porque Meta envía hasta 3 MB; si es mayor → **413**). Los cuerpos de más de 64 KiB comparten un tope de 100 MiB por réplica; si está lleno → **503** `large_bodies_busy` (AV-38).
  2. Valida `X-Hub-Signature-256` = HMAC-SHA256(app secret, cuerpo crudo), con comparación en tiempo constante. Si falla → **401**, se registra y no se reenvía.
  3. Lee solo `object` y `entry[].id` y resuelve `entry[].id` → `edge.channel_binding` → `tenant_id`.
  4. Si todas las entradas son de un tenant, ese es el tenant. Si son de varios, `tenant_id = multi`. Si hay una sin vínculo, se marca `orphan` (ver RF-03.5).
  5. Entrada sin vínculo: se responde **200** para que Meta no reintente, no se reenvía, se registra y se alerta «canal huérfano».
- **Nunca se responde 200 a Meta por un mensaje que no quedó guardado** (ADR-006). Quién lo guarda depende de la cola de entrada (ADR-021 D2, 2026-12-22):
  - **Con la cola activa:** lo guarda el gateway, y responde **200** cuando la cola confirma. Si no confirma en 2 s, rechaza el mensaje o está llena, responde **503** `queue_unavailable` para que Meta reintente.
  - **Con la cola apagada (por defecto):** lo guarda la ingesta y el gateway reenvía su respuesta. Si la ingesta no responde dentro del tiempo máximo (5 s), responde **503** para que Meta reintente.
  - Una firma inválida o un canal huérfano no entran a la cola.
  - Desde la cola, el rol `delivery` entrega a FCC con la misma ruta, cuerpo y encabezados, uno a la vez por cola. Con FCC caído repite sin límite; un mensaje que FCC no acepta va a fallidos y no se borra. Los casos están en el README de la prueba de concepto.

### RF-03b · Avisos de proveedores de WhatsApp (2026-12-28, `CAMBIOS-GATEWAY-16.md`)
- `GET` y `POST /webhooks/proveedor/{clave}`, con `{clave}` = `prov-` y 32 caracteres hexadecimales. Otra forma → **404** sin llegar a FCC.
- Sin verificación en el gateway: la hace FCC. Cuerpo y encabezados pasan byte por byte, hasta 1 MiB (si es mayor → **413**).
- Con FCC caído o sin respuesta → **503**. Las demás respuestas de FCC vuelven igual.
- Ni la clave, ni los encabezados, ni la consulta quedan en los registros o las trazas.

### RF-04 · Encabezados internos
- Elimina de la llamada entrante todo encabezado que empiece con `X-Fcc-`.
- Añade `X-Fcc-Tenant-Id`, `X-Fcc-Credential-Id`, `X-Fcc-Route-Id` y `X-Fcc-Limit-State` (`ok` u `over`).
- Propaga `traceparent`.

### RF-05 · Límites del plan
- Límite por `(tenant, familia de ruta)` con los valores de `edge.plan_limit`.
- **API**: al superarlo → **429** con `Retry-After` y los encabezados `RateLimit-Limit`, `RateLimit-Remaining` y `RateLimit-Reset`.
- **Webhooks de Meta**: nunca se rechazan por límite de plan. Se reenvían con `X-Fcc-Limit-State: over`, se registran y cuentan para la alerta de presupuesto.
- **Límite global de protección**, independiente del tenant, por IP de origen y por ruta. Al superarlo → **429**.
- **Si Redis no responde**: limitador local por réplica = límite del plan / número de réplicas, con métrica `gateway_ratelimit_degraded=1` y alerta. El tráfico no se corta.

### RF-06 · Correlación
- Si no llega `traceparent`, se genera uno. Si llega, el gateway inicia su propia traza y guarda el externo como *span link*.
- Respuesta con `X-Correlation-Id` (el *trace id*) para soporte.
- *Spans* y métricas con los atributos `fcc.tenant_id`, `fcc.route_id` y `fcc.credential_id`.

### RF-07 · Registro de tráfico
- Un registro por llamada con los campos de la §5.3.
- Escritura: `Channel<T>` acotado (10 000 elementos) → envío por lotes a SQS → consumidor → `edge.traffic_log` + S3.
- Cuerpo de la llamada y de la respuesta, solo si el plan del tenant lo habilita (`plan_limit.capture_body`) y hasta 64 KiB. Si es mayor, se trunca y se marca como truncado.
- **Enmascarado antes de encolar**:
  - Números de tarjeta (Luhn).
  - Documentos de identidad (patrones configurables por país).
  - Campos de salud configurados (lista por paquete vertical).
  - Encabezados `Authorization`, `Cookie` y `X-Hub-Signature-256`, que nunca se guardan.
- Si el canal está lleno o SQS falla, se descarta el registro y se incrementa `gateway_log_dropped_total`. La llamada sigue normal.

### RF-08 · Salud
- `/healthz`: el proceso está vivo.
- `/readyz`: hay configuración cargada y el JWKS está en caché. Redis, SQS y PostgreSQL caídos **no** marcan la réplica como no lista, porque todos tienen degradación.
- Cierre ordenado (*graceful shutdown*): deja de aceptar llamadas, termina las que están en curso (hasta 20 s) y vacía el canal de registro.

## 4. Requisitos no funcionales

| Id | Requisito | Meta |
|---|---|---|
| RNF-01 | Sobrecosto de latencia del gateway (sin captura de cuerpo) | ≤ 10 ms p99 |
| RNF-02 | Ack a Meta de punta a punta (gateway + receptor + inbox) | ≤ 250 ms p99 |
| RNF-03 | Capacidad por réplica (instancia de referencia de SPEC-003) | Se fija en SPEC-003; se mide aquí |
| RNF-04 | Disponibilidad | 2+ réplicas en 2+ zonas; perder una réplica en carga no pierde mensajes de Meta |
| RNF-05 | Recarga de configuración | ≤ 5 s |
| RNF-06 | Aislamiento | Ningún registro, métrica ni límite de un tenant es visible para otro |
| RNF-07 | Seguridad | Sin secretos en logs; TLS 1.2+ hasta el ALB y tráfico interno en red privada |

## 5. Modelo de datos (esquema `edge`)

> Rol de lectura `fcc_gateway_ro` con acceso transversal **solo** al esquema `edge` (excepción a RLS documentada en ADR-021 D5). La escritura de `traffic_log` la hace el consumidor con su propio rol.

### 5.1 Configuración

```sql
create table edge.cluster (
  cluster_id     text primary key,
  destinations   jsonb not null,          -- [{ "id": "...", "address": "http://..." }]
  health_check   jsonb,
  updated_at     timestamptz not null default now()
);

create table edge.route (
  route_id       text primary key,
  cluster_id     text not null references edge.cluster,
  match_path     text not null,           -- '/v1/{**catch-all}'
  match_methods  text[],
  auth_mode      text not null check (auth_mode in ('jwt','meta_signature','public_key','none')),
  route_family   text not null,           -- 'api', 'meta_webhook', ...
  timeout_ms     int  not null default 5000,
  max_body_bytes int  not null default 1048576,
  enabled        boolean not null default true,
  last_error     text,                    -- motivo si la validación la excluyó
  updated_at     timestamptz not null default now()
);

create table edge.config_version (       -- una fila; un trigger la incrementa en cada cambio de edge
  id             boolean primary key default true check (id),
  version        bigint not null
);

create table edge.inbound_connection (
  connection_id  text primary key,        -- aleatorio, no adivinable
  tenant_id      uuid not null,
  strategy       text not null check (strategy in ('jwt','api_key','hmac')),
  settings       jsonb not null,          -- encabezado, algoritmo, codificación, prefijo, tolerancia
  secret_refs    text[] not null default '{}', -- ARN en Secrets Manager (HMAC)
  key_hashes     text[] not null default '{}', -- SHA-256 de API keys activas
  target_route   text not null,           -- a qué servicio interno se reenvía
  active         boolean not null default true,
  updated_at     timestamptz not null default now()
);

create table edge.channel_binding (
  channel        text not null check (channel in ('whatsapp','messenger','instagram')),
  external_id    text not null,           -- WABA id / page id / IG account id
  tenant_id      uuid not null,
  active         boolean not null default true,
  primary key (channel, external_id)
);

create table edge.plan_limit (
  plan_code      text not null,           -- 'esencial' | 'profesional' | 'empresa'
  route_family   text not null,
  permits        int  not null,
  window_seconds int  not null,
  capture_body   boolean not null default false,
  primary key (plan_code, route_family)
);

create table edge.tenant_edge (
  tenant_id      uuid primary key,
  plan_code      text not null,
  status         text not null check (status in ('active','suspended')),
  updated_at     timestamptz not null default now()
);
-- NOTIFY 'edge_config_changed' por trigger en cada tabla.
```

### 5.2 Secretos

En AWS Secrets Manager, nunca en la base: el *app secret* de Meta, el *verify token* y la cadena de conexión.

### 5.3 Registro de tráfico

```sql
create table edge.traffic_log (
  id              uuid        not null,
  ts              timestamptz not null,
  tenant_id       uuid,                    -- null si no se pudo resolver
  tenant_marker   text,                    -- 'multi' | 'orphan' | null
  direction       text        not null default 'in',
  route_id        text,
  credential_id   text,
  method          text, path text,
  status_code     int, latency_ms int,
  req_bytes       int, resp_bytes int,
  limit_state     text,                    -- 'ok' | 'over' | 'rejected'
  trace_id        text not null,
  body_s3_key     text,                    -- si se capturó cuerpo
  error_code      text,
  primary key (ts, id)
) partition by range (ts);
-- particiones diarias (pg_partman o tarea programada), retención según SPEC-003.
-- RLS por tenant_id para lectura desde los portales (SPEC-041).
```

## 6. Diseño técnico

```
Internet → AWS WAF → ALB ─┬─ Fcc.Gateway (réplica zona a) ─┐
                          └─ Fcc.Gateway (réplica zona b) ─┴→ Receptor de ingesta / API (red privada)
                                    │  │  │
                     Redis (límites) │  │  └→ Channel<T> → SQS → consumidor → traffic_log + S3
                                    │  └→ OpenTelemetry → CloudWatch
                                    └→ PostgreSQL edge (solo al cargar o recargar configuración)
```

Orden del *pipeline* de ASP.NET Core / YARP:

1. Correlación (inicia la *activity* y asigna el `trace id`).
2. Límite global de protección (IP / ruta).
3. Limpieza de encabezados `X-Fcc-*`.
4. Autenticación según `auth_mode` de la ruta (JWT / firma Meta) y resolución del tenant.
5. Estado del tenant (activo / suspendido).
6. Límite del plan.
7. Escritura de encabezados internos.
8. Reenvío YARP.
9. Registro (en `finally`, al terminar la respuesta).

Piezas:

- `PostgresProxyConfigProvider : IProxyConfigProvider`, con caché inmutable y señal de cambio. Patrón de publicación:

  ```csharp
  private volatile EdgeProxyConfig _current = EdgeProxyConfig.Empty;

  public IProxyConfig GetConfig() => _current;

  private void Publish(IReadOnlyList<RouteConfig> routes, IReadOnlyList<ClusterConfig> clusters)
  {
      var previous = _current;
      _current = new EdgeProxyConfig(routes, clusters);   // instancia nueva, CTS nuevo
      previous.SignalChange();                            // cancela el token VIEJO después del cambio
  }

  sealed class EdgeProxyConfig : IProxyConfig
  {
      private readonly CancellationTokenSource _cts = new();
      public EdgeProxyConfig(IReadOnlyList<RouteConfig> r, IReadOnlyList<ClusterConfig> c)
      { Routes = r; Clusters = c; ChangeToken = new CancellationChangeToken(_cts.Token); }
      public IReadOnlyList<RouteConfig> Routes { get; }
      public IReadOnlyList<ClusterConfig> Clusters { get; }
      public IChangeToken ChangeToken { get; }
      public void SignalChange() => _cts.Cancel();
      public static readonly EdgeProxyConfig Empty = new([], []);
  }
  ```

  Antes de `Publish`, cada ruta y cluster pasa por `IConfigValidator.ValidateRouteAsync` y `ValidateClusterAsync`, y las rutas cuyo `ClusterId` no exista se excluyen.
- `EdgeDataCache`: tenants, `channel_binding`, `inbound_connection` y límites en diccionarios inmutables (`FrozenDictionary`) que se reemplazan de una vez. Es independiente de la configuración de YARP (RF-09).
- `IInboundVerifier` con las implementaciones `JwtVerifier`, `ApiKeyVerifier`, `HmacVerifier` y `MetaSignatureVerifier`, elegidas por `auth_mode` de la ruta o por `strategy` de la conexión.
- `MetaSignatureMiddleware`: `EnableBuffering`, HMAC sobre el cuerpo crudo y `CryptographicOperations.FixedTimeEquals`.
- `TenantResolver`: diccionario en memoria de `channel_binding` y `tenant_edge`, reconstruido en cada recarga.
- `DistributedRateLimiter`: script Lua en Redis (*token bucket*) y respaldo con `System.Threading.RateLimiting` local.
- `TrafficLogWriter`: `Channel.CreateBounded(... FullMode = DropWrite)` y `BackgroundService` que envía lotes de 10 a SQS.
- `BodyMasker`: Luhn, patrones configurables y lista de campos.

Local (docker compose): `gateway` x2, `postgres`, `redis`, `localstack` (SQS y S3), un `ingest-stub` que guarda en el inbox y un `api-stub`.

## 7. Criterios de aceptación

| Id | Dado / Cuando / Entonces | Evidencia |
|---|---|---|
| CA-01 | Dado un webhook de Meta con firma válida de un WABA vinculado al tenant de prueba, cuando llega al gateway, entonces el mensaje queda en el inbox bajo ese `tenant_id`, Meta recibe 200 y existe un registro en `traffic_log` con el mismo `trace_id` que el *span*. | Prueba de integración y captura de la traza |
| CA-02 | Dado un webhook con firma inválida o sin firma, entonces se responde 401, no llega al receptor y se registra `error_code = invalid_signature`. | Prueba de integración |
| CA-03 | Dado un `GET /webhooks/meta` con el `verify_token` correcto, entonces devuelve `hub.challenge`; con un token incorrecto, devuelve 403. | Prueba de integración |
| CA-04 | Dado un WABA sin vínculo, entonces se responde 200, no se reenvía, se registra `tenant_marker = orphan` y se dispara la alerta. | Prueba de integración y alerta |
| CA-05 | Dado un JWT válido del tenant A, entonces el *backend* recibe `X-Fcc-Tenant-Id = A`; si el cliente envía su propio `X-Fcc-Tenant-Id = B`, ese encabezado se descarta. | Prueba de integración |
| CA-06 | Dado un JWT vencido, con otro emisor o sin `tenant_id`, entonces se responde 401; con un tenant suspendido, 403 `tenant_suspended`. | Pruebas unitarias e integración |
| CA-07 | Dado un plan con N llamadas por minuto, cuando el tenant hace N+1 repartidas entre 2 réplicas, entonces la llamada N+1 recibe 429 con `Retry-After` y un tenant B no se ve afectado. | Prueba con 2 réplicas |
| CA-08 | Dado un tenant sobre su límite, cuando llega un webhook de Meta suyo, entonces **no** se rechaza: se reenvía con `X-Fcc-Limit-State: over` y se registra. | Prueba de integración |
| CA-09 | Con Redis detenido, el tráfico sigue pasando, se aplica el limitador local y se emite `gateway_ratelimit_degraded`. | Prueba de caos local |
| CA-10 | Con SQS detenido, el tráfico sigue sin errores ni aumento de latencia sobre RNF-01 y crece `gateway_log_dropped_total`. | Prueba de caos local |
| CA-11 | Un cambio de ruta en `edge.route` se aplica en ≤ 5 s en ambas réplicas sin reinicio; una ruta inválida se rechaza y se mantiene la configuración anterior. | Prueba de integración y log |
| CA-12 | Con PostgreSQL detenido, el gateway sigue atendiendo con la última configuración y un reinicio de réplica arranca desde la caché local en disco o falla de forma ordenada (definir en revisión). | Prueba de caos |
| CA-13 | Un cuerpo capturado con un número de tarjeta válido y un documento queda en S3 enmascarado; `Authorization` nunca aparece. | Prueba unitaria y revisión del objeto en S3 |
| CA-14 | En AWS, bajo carga sostenida de webhooks, apagar una réplica no pierde ningún mensaje: todos quedan en el inbox (con reintentos de Meta, simulados) y el tiempo de recuperación queda medido. | Informe de la prueba de failover |
| CA-15 | RNF-01 y RNF-02 se cumplen en la prueba de carga de referencia. | Informe con percentiles |
| CA-16 | Ningún registro, métrica ni traza de un tenant contiene datos de otro (revisión de aislamiento). | Lista de verificación de neutralidad y aislamiento |
| CA-17 | Con 2 réplicas bajo carga, se da de alta un tenant nuevo con su WABA, su credencial JWT y una conexión HMAC. En ≤ 5 s las dos réplicas atienden su tráfico, **sin reinicio**, sin despliegue y sin errores en el tráfico de los demás tenants. | Prueba automatizada y métricas de las dos réplicas |
| CA-18 | Se agrega a `edge.route` una ruta nueva válida y, en el mismo cambio, una ruta inválida (`ClusterId` inexistente). La válida queda activa en ≤ 5 s en todas las réplicas; la inválida se excluye con `last_error` y alerta. | Prueba de integración |
| CA-19 | Se corta la conexión `LISTEN` de una réplica y se hace un cambio en `edge`. La réplica lo aplica por la consulta periódica en ≤ 30 s y, al reconectar, recarga todo; `gateway_config_version` vuelve a coincidir. | Prueba de caos |
| CA-20 | Una conexión HMAC configurada como Shopify (`X-Shopify-Hmac-Sha256`, base64) y otra genérica (`X-Signature`, hex, `sha256=`) aceptan firmas válidas y rechazan las alteradas con 401; una firma con marca de tiempo vencida se rechaza. | Pruebas unitarias con vectores conocidos |
| CA-21 | Una conexión con dos API keys activas acepta ambas; al desactivar una, deja de aceptarse en ≤ 5 s y la otra sigue funcionando. | Prueba de integración |

## 8. Plan de pruebas

- **Unitarias**: firma de Meta (vectores conocidos), resolución del tenant, enmascarado, cálculo de límites y validación de configuración.
- **Integración** (docker compose, con Testcontainers donde aplique): CA-01 a CA-13.
- **Carga**: k6 o NBomber con perfiles de webhooks y de API; mide RNF-01 y RNF-02.
- **Caos**: detener Redis, SQS, PostgreSQL y una réplica durante la carga. Con la cola de entrada activa, también RabbitMQ: apagado, congelado, sin disco y con la cola llena. Meta debe recibir 503 y no se pierde ningún mensaje guardado.
- **Seguridad**: inyectar encabezados internos, cuerpos de más de 1 MiB (3 MiB en los webhooks de Meta), firmas alteradas y JWT con `alg=none` o claves ajenas.

## 9. Tareas y estimación

| # | Tarea | Días |
|---|---|---|
| T1 | Esqueleto `Fcc.Gateway`, YARP, salud, docker compose con *stubs* | 1 |
| T2 | `PostgresProxyConfigProvider`, esquema `edge`, `NOTIFY`, last-known-good | 2 |
| T3 | Autenticación JWT, firma y verificación de Meta, resolución del tenant y encabezados internos | 2,5 |
| T4 | Límites distribuidos en Redis, respaldo local, límite global | 1,5 |
| T5 | Correlación W3C y OpenTelemetry con etiqueta de tenant | 1 |
| T6 | Registro: canal, SQS, consumidor, tabla particionada, S3 y enmascarado | 2,5 |
| T7 | Endurecimiento: tamaños, tiempos máximos, cierre ordenado | 0,5 |
| T8 | Despliegue en AWS con 2 réplicas, carga, caos, failover y evidencia | 2 |
| T9 | Alta sin reinicio: validación por elemento, versión de configuración, `EdgeDataCache`, CA-17 a CA-19 | 1 |
| T10 | Ruta `/hooks/{connectionId}`, `inbound_connection`, verificadores API key y HMAC, CA-20 y CA-21 | 1,5 |
| | **Total** | **15,5** |

## 10. Riesgos

| Riesgo | Mitigación |
|---|---|
| SPEC-005 (identidad) no está lista a tiempo | Usar un emisor JWT de prueba con JWKS local; la validación es estándar. |
| SPEC-002 (AWS) se retrasa | Todo se prueba primero en local; T8 es lo único que depende de AWS. |
| Leer el cuerpo de Meta aumenta la memoria bajo picos | Límite de 3 MiB para Meta y 1 MiB para lo demás, `EnableBuffering` con umbral a disco y medición en la carga. |
| El DBA no aprueba el rol transversal sobre `edge` | Alternativa: una función `security definer` que expone solo la vista necesaria. |
| La recarga de rutas de YARP vuelve a fallar como en proyectos anteriores | El alta de clientes no depende de rutas (RF-09); la publicación sigue el patrón de §6 y CA-17 a CA-19 lo prueban con 2 réplicas en cada CI. |
| El ack a Meta excede RNF-02 por la escritura en el inbox | Medir temprano (T3 + receptor mínimo); el inbox es una inserción simple, sin lógica. |

## 11. Definición de terminado

- [ ] CA-01 a CA-21 verificados con evidencia adjunta.
- [ ] ADR-021 aprobada.
- [ ] Revisión de neutralidad: el gateway no contiene lógica de ningún cliente ni industria.
- [ ] Runbook: alertas, métricas clave y cómo vincular un canal o cambiar un límite.
- [ ] Tableros en CloudWatch: latencia, 4xx/5xx, límites, descartes de registro por tenant.
