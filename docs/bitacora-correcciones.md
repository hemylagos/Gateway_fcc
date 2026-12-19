# Bitácora de correcciones · Gateway FCC (prueba de concepto)

Registro de cada corrección hecha sobre `poc/` a partir de la carga inicial (commit `6c3afa0`): qué fallaba, por qué, qué se cambió y cómo se comprobó.

- **Origen:** los documentos de revisión `CAMBIOS-GATEWAY.md` (sobre `6c3afa0`), `CAMBIOS-GATEWAY-2.md` (sobre `2dcbc25`), `CAMBIOS-GATEWAY-3.md` (avance 3), `CAMBIOS-GATEWAY-4.md` (sobre `87e070b`) y `CAMBIOS-GATEWAY-5.md` (sobre `cc3187e`).
- **Verificación general:** `demo.ps1` pasa **49 de 49** (tenía 33 al inicio, 47 tras la primera revisión, 48 tras la segunda y 49 con el avance 3). `dotnet test Fcc.Gateway.Poc.slnx`: **31 de 31**.
- **Estado del código:** la primera revisión está en el commit `2dcbc25`, la segunda en `5efafe3` y el avance 3 en `87e070b` y el avance 4 en `cc3187e` y `82887a0`. Los ajustes de `CAMBIOS-GATEWAY-5.md`, sin commit al momento de escribir esta bitácora.

## Cómo leer esta bitácora

| Campo | Significado |
|---|---|
| **ID** | `COR-` corrección de la primera revisión · `AJ-` ajuste de la segunda revisión · `AV-` avance 3 y 4 · `FCC-` acuerdo con FCC · `EXT-` corrección no pedida · `PRU-` corrección de las pruebas |
| **Estado** | ✅ Hecho y probado · 🟡 Hecho en parte o sin prueba funcional · ❌ No hecho |

## Resumen

| ID | Fecha | Corrección | Estado |
|---|---|---|---|
| EXT-01 | Antes del 16-dic-2026 | Puertos internos cerrados a `127.0.0.1` | ✅ |
| COR-01 | 2026-12-16 | Límite por IP con la IP real, cupo propio de Meta, salud sin límite | ✅ |
| COR-02 | 2026-12-16 | Secreto de Meta obligatorio | ✅ |
| COR-03 | 2026-12-16 | `/edge/status` cerrado en el balanceador y 8080 a `127.0.0.1` | ✅ (completado en AJ-01) |
| COR-04 | 2026-12-16 | `503` a Meta cuando la ingesta no contesta | ✅ |
| COR-05 | 2026-12-16 | Contador real de registros de tráfico perdidos | ✅ (prueba en el avance 3) |
| COR-06 | 2026-12-16 | Traza propia en cada llamada | ✅ |
| FCC-01 | 2026-12-16 | WhatsApp se identifica por `phone_number_id` | ✅ |
| FCC-03 | 2026-12-16 | Mensajes de empresas suspendidas se reenvían marcados | ✅ |
| FCC-06 | 2026-12-16 | Tiempo de espera configurable por cluster | 🟡 |
| FCC-07 | 2026-12-16 | JWT en la API `/v1` | ✅ |
| EXT-02 | 2026-12-16 | Vulnerabilidad en dependencia transitiva | ✅ |
| EXT-03 | 2026-12-16 | Migración para bases existentes | ✅ |
| EXT-04 | 2026-12-16 | Tabla rota en el README | ✅ |
| PRU-01 | 2026-12-16 | Token "vencido" mal armado en las pruebas | ✅ |
| AJ-01 | 2026-12-16 | `/Edge/status` con mayúsculas seguía abierto | ✅ |
| AJ-02 | 2026-12-16 | Informe enlazado por el README no estaba en el repositorio | ✅ |
| AJ-03 | 2026-12-16 | Recargar las llaves JWT cuando el emisor las rota | ✅ (prueba en el avance 3) |
| AJ-04 | 2026-12-16 | JSON con forma inesperada daba 500 | ✅ |
| AV-01 | 2026-12-18 | Tokens de la URL en los registros de nginx y YARP | ✅ |
| AV-02 | 2026-12-18 | WebSocket (SignalR) a través del balanceador | ✅ |
| AV-03 | 2026-12-18 | Comentario `//` que rompía `Fcc.Gateway.Poc.slnx` | ✅ |
| AV-04 | 2026-12-18 | Registro de tráfico en `edge.traffic_log` | ✅ (decisión temporal) |
| AV-05 | 2026-12-18 | Pruebas automáticas del código (`dotnet test`) | ✅ |
| AV-06 | 2026-12-18 | `Ver-Trafico` y verificación del registro en la demo | ✅ |

---

## Correcciones pedidas en `CAMBIOS-GATEWAY.md`

### COR-01 · Límite por IP con la IP real
- **Problema:** el límite global por IP veía la IP del balanceador, no la del cliente. Todos compartían un solo cupo, así que una inundación en cualquier ruta podía dejar sin cupo a Meta y a `/healthz`. Si el balanceador recibía `429` en `/healthz`, sacaba a la réplica de servicio.
- **Causa:** no se procesaba `X-Forwarded-For`, Meta no tenía un cupo aparte y las rutas de salud no estaban excluidas.
- **Corrección:**
  - `UseForwardedHeaders` antes de `UseRateLimiter`. Solo se acepta `X-Forwarded-For` de proxies de confianza (`Edge:TrustedProxies`, en local `172.16.0.0/12`).
  - Cupo separado para `/webhooks/meta` (`Edge:MetaPerIpPerMinute`, 60 000/min). El resto usa `Edge:GlobalPerIpPerMinute` (6 000/min).
  - `/healthz` y `/readyz` con `DisableRateLimiting()`.
- **Archivos:** `poc/src/Fcc.Gateway/Program.cs`, `poc/docker-compose.yml`.
- **Verificación:** prueba manual de 6 200 llamadas sin credencial → 6 000 × `401` y 200 × `429`. Después, `/healthz` y Meta siguieron respondiendo `200`.
- **Estado:** ✅

### COR-02 · Secreto de Meta obligatorio
- **Problema:** con `Meta:AppSecret` vacío, la firma HMAC se calculaba con una clave vacía y una firma falsa podía pasar.
- **Corrección:**
  - El gateway no arranca si falta `Meta:AppSecret` o `Meta:VerifyToken`.
  - Como segunda barrera, la verificación de Meta responde `500 missing_app_secret` si el secreto llega vacío.
- **Archivos:** `poc/src/Fcc.Gateway/Program.cs`, `poc/src/Fcc.Gateway/Security/InboundVerifiers.cs`.
- **Verificación:** se arrancó una réplica con `Meta__AppSecret` vacío y se detuvo con `InvalidOperationException: Falta Meta:AppSecret`.
- **Estado:** ✅

### COR-03 · Estado interno y puertos cerrados
- **Problema:** `/edge/status` (versión, rutas, errores) se veía desde afuera por el balanceador, y el puerto 8080 escuchaba en toda la red de la oficina.
- **Corrección:**
  - nginx responde `404` en `location /edge/`.
  - El 8080 queda en `127.0.0.1`.
  - `Ver-Estado` en `probar.ps1` consulta la réplica directo (8081 u 8082).
- **Archivos:** `poc/nginx.conf`, `poc/docker-compose.yml`, `poc/probar.ps1`.
- **Verificación:** demo → `/edge/status` responde `404` en el 8080 y `200` en el 8081.
- **Efecto:** desde otra red solo se entra por un túnel (VS Code Dev Tunnels).
- **Nota:** la regla quedó incompleta: no cubría mayúsculas. Se completó en **AJ-01**.
- **Estado:** ✅

### COR-04 · `503` cuando la ingesta no contesta
- **Problema:** si el backend de ingesta estaba caído o colgado, Meta podía no recibir un código que provocara el reintento, y el mensaje se perdía.
- **Corrección:** después de reenviar, si YARP registró un error (`IForwarderErrorFeature`) en una ruta `meta_signature` y la respuesta no ha empezado, se responde `503` para que Meta reintente.
- **Archivos:** `poc/src/Fcc.Gateway/Pipeline/EdgeMiddleware.cs`.
- **Verificación:** demo con el contenedor `echo` apagado → Meta recibe `503`.
- **Estado:** ✅

### COR-05 · Contador de registros perdidos
- **Problema:** el canal del registro de tráfico usaba `BoundedChannelFullMode.DropWrite`. En ese modo `TryWrite` devuelve `true` aunque descarte el registro, así que `logDropped` nunca subía.
- **Corrección:** el canal pasa a `BoundedChannelFullMode.Wait`. Ahora `TryWrite` devuelve `false` cuando está lleno y el contador sube. La llamada no espera, porque se usa `TryWrite` y no `WriteAsync`.
- **Archivos:** `poc/src/Fcc.Gateway/Logging/TrafficLog.cs`.
- **Verificación:** **sin prueba funcional.** No se puede llenar un canal de 10 000 registros desde afuera de forma confiable.
- **Verificación posterior:** en el avance 3, la prueba `TrafficLogTests` llena el canal y comprueba que `LogDropped` sube (AV-05).
- **Estado:** ✅

### COR-06 · Traza propia en cada llamada
- **Problema:** el gateway continuaba el `traceparent` que mandaba cualquier cliente externo, así que alguien de afuera podía elegir o mezclar ids de traza.
- **Corrección:** nuevo `IgnoreInboundTracePropagator`. Ignora la traza y el *baggage* que llegan de afuera e inyecta la propia hacia los servicios de atrás.
- **Archivos:** `poc/src/Fcc.Gateway/Pipeline/IgnoreInboundTracePropagator.cs` (nuevo), `poc/src/Fcc.Gateway/Program.cs`.
- **Verificación:** demo → se envía un `traceparent` propio y la respuesta trae otro id.
- **Pendiente:** *span link* hacia la traza externa, junto con OpenTelemetry.
- **Estado:** ✅

---

## Acuerdos con FCC (parte 3 del documento)

Se programó la propuesta del documento en todo lo que vive en este repositorio. **FCC debe confirmarlas.**

### FCC-01 · Identificar la empresa de WhatsApp por número
- **Problema:** la empresa se resolvía por el WABA (`entry[].id`). Dos empresas que comparten un WABA, cada una con su número, no se podían separar.
- **Corrección:**
  - Nueva columna `edge.channel_binding.id_type` (`account` | `phone_number`) y nueva clave primaria `(channel, id_type, external_id)`.
  - Se resuelve por `changes[].value.metadata.phone_number_id`. El WABA solo se usa en eventos que no traen número.
  - `X-Fcc-Credential-Id` queda como `whatsapp:phone_number:<id>`.
- **Archivos:** `InboundVerifiers.cs`, `EdgeModels.cs`, `EdgeConfigLoader.cs`, `poc/db/init.sql`, migración `001`.
- **Verificación:** demo → con el WABA de A y el número de B, el mensaje llega como B. Un evento sin número se resuelve por el WABA.
- **Estado:** ✅

### FCC-03 · Empresa suspendida en WhatsApp
- **Problema:** un mensaje de una empresa suspendida se respondía `200` y se descartaba. Se perdía.
- **Corrección:**
  - Los mensajes de Meta se reenvían a la ingesta marcados `X-Fcc-Tenant-Status: suspended`.
  - Todas las llamadas llevan ahora `X-Fcc-Tenant-Status`.
  - La API y los hooks siguen respondiendo `403 tenant_suspended`.
- **Archivos:** `poc/src/Fcc.Gateway/Pipeline/EdgeMiddleware.cs`.
- **Verificación:** demo → la API responde `403`; Meta se reenvía con la marca.
- **Pendiente (FCC):** la ingesta tiene que leer el encabezado. Si no, atenderá mensajes de empresas suspendidas.
- **Estado:** ✅

### FCC-06 · Tiempo de espera por cluster
- **Problema:** el tiempo máximo sin actividad estaba fijo en 5 s. Una consola con SignalR (`/hubs`) necesita más.
- **Corrección:**
  - Nueva columna `edge.cluster.activity_timeout_ms` (por defecto 5 000), que se aplica sin reiniciar.
  - Un valor ≤ 0 excluye solo ese cluster.
- **Archivos:** `EdgeConfigLoader.cs`, `poc/db/init.sql`, migración `001`.
- **Verificación manual:**
  - 30 000 → rutas republicadas (v74 → v75).
  - 0 → cluster `api` y ruta `api-v1` excluidos.
  - Vuelta a 5 000 → 3 rutas y ninguna excluida.
- **Pendiente:** no se crearon rutas `/api` ni `/hubs`; la decisión sigue abierta con FCC.
- **Estado:** 🟡

### FCC-07 · JWT en la API pública
- **Problema:** `/v1` solo aceptaba API key. SPEC-008 RF-02 pide JWT.
- **Corrección:**
  - Nuevo `JwtVerifier`. Valida la firma, `iss`, `aud`, `exp` y `nbf` (30 s de tolerancia), exige el claim `tenant_id` y rechaza `alg=none`.
  - Las llaves salen de `Jwt:Authority` (OIDC/JWKS) o de `Jwt:DevSigningKey` (HS256, solo local).
  - Nuevos modos de autenticación: `jwt` y `jwt_or_api_key`. `/v1` usa `jwt_or_api_key`: JWT si llega `Authorization: Bearer`, si no API key.
- **Archivos:** `Security/JwtVerifier.cs` (nuevo), `EdgeMiddleware.cs`, `Program.cs`, `Fcc.Gateway.csproj`, `docker-compose.yml`, `.env.example`, `poc/db/init.sql`, migración `001`.
- **Verificación:** demo con 6 casos: válido, vencido, otro emisor, sin `tenant_id`, `alg=none` y firmado con otra clave.
- **Pendiente:** probarlo contra la identidad real (SPEC-005) y que `/readyz` revise el JWKS.
- **Estado:** ✅

### Temas de la parte 3 sin cambios en el gateway
| Tema | Motivo |
|---|---|
| FCC-02 · Ruta del webhook | Se mantiene `/webhooks/meta`; **FCC** cambia la suya |
| FCC-04 · `fcc.*` alimenta `edge.*` | ❌ El esquema `fcc.*` no está en este repositorio |
| FCC-05 · Lista única de planes | ❌ Falta acordar los códigos; luego son solo datos |

---

## Correcciones no pedidas

### EXT-01 · Puertos internos cerrados
- **Problema:** PostgreSQL (55432), Redis (56379, sin clave), las réplicas (8081 y 8082) y el eco (8090) escuchaban en toda la red.
- **Corrección:** todos atados a `127.0.0.1` en `poc/docker-compose.yml`.
- **Verificación:** revisión de puertos desde la red. Solo quedaba el 8080, que se cerró en COR-03.
- **Estado:** ✅

### EXT-02 · Vulnerabilidad en dependencia
- **Problema:** el paquete JWT traía `Microsoft.Bcl.Cryptography` 10.0.2, con una vulnerabilidad alta conocida (GHSA-jhxf-6qff-p2jg, aviso NU1903).
- **Corrección:** versión fijada en 10.0.16 en `Fcc.Gateway.csproj`.
- **Verificación:** `dotnet build` con 0 errores y 0 avisos.
- **Estado:** ✅

### EXT-03 · Migración para bases existentes
- **Problema:** los cambios de esquema solo estaban en `init.sql`, que corre únicamente al crear la base desde cero.
- **Corrección:** nuevo `poc/db/migraciones/001-cambios-gateway.sql`. Agrega `id_type`, `activity_timeout_ms`, los modos JWT y los vínculos por número sin borrar datos.
- **Verificación:** aplicada a la base local (COMMIT, código de salida 0).
- **Estado:** ✅

### EXT-04 · Tabla rota en el README
- **Problema:** una nota insertada dentro de la tabla de puertos la partió en dos.
- **Corrección:** tabla rehecha y nota movida debajo.
- **Archivos:** `poc/README.md`.
- **Estado:** ✅

---

## Correcciones de las pruebas

### PRU-01 · Token "vencido" mal armado
- **Problema:** la verificación "JWT vencido → `token_expired`" recibía `invalid_token` (la demo dio 46 de 47).
- **Causa:** el token de prueba tenía `nbf = ahora` y `exp = ahora − 10 min`, o sea que vencía antes de empezar a valer. La librería lo rechaza como vigencia inválida antes de revisar el vencimiento. **El gateway estaba bien.**
- **Corrección:** el token de prueba usa `iat = nbf = ahora − 20 min` y `exp = ahora − 10 min`.
- **Archivos:** `poc/demo.ps1`, `poc/probar.ps1`.
- **Verificación:** demo → 47 de 47, dos corridas seguidas.
- **Estado:** ✅

---

## Ajustes de la segunda revisión (`CAMBIOS-GATEWAY-2.md`)

### AJ-01 · `/edge/` cerrado con cualquier mezcla de mayúsculas
- **Problema:** `/edge/status` daba 404 en el balanceador, pero `/Edge/status` y `/EDGE/status` respondían **200** con el estado interno.
- **Causa:** nginx distingue mayúsculas en `location /edge/`, y ASP.NET Core no. La regla de COR-03 solo cerraba la forma en minúsculas.
- **Corrección:** `location ~* ^/edge(/|$) { return 404; }`, que ignora mayúsculas y cubre también `/edge` sin barra final. Nueva verificación en la demo.
- **Archivos:** `poc/nginx.conf`, `poc/demo.ps1`.
- **Verificación:** en el 8080, `/edge/status`, `/Edge/status`, `/EDGE/status`, `/edge` y `/Edge` → 404. En el 8081, `/edge/status` → 200 y `/healthz` → 200. Demo → **48 de 48**.
- **En AWS:** la regla del ALB o del WAF también tiene que cubrir mayúsculas.
- **Estado:** ✅

### AJ-02 · Informe que enlaza el README
- **Problema:** el README enlaza `docs/pruebas/informe-cambios-gateway.md` dos veces, pero la carpeta `docs/pruebas/` no se incluyó en el commit `2dcbc25`.
- **Corrección:** no requiere cambios de código. Se agregó `docs/pruebas/` al repositorio. Se revisó: no contiene llaves ni el enlace real del túnel.
- **Verificación:** `git ls-files docs/pruebas` muestra el informe y la guía.
- **Estado:** ✅

### AJ-03 · Recargar las llaves JWT cuando cambian
- **Problema:** con `Jwt__Authority`, el gateway guardaba las llaves públicas en caché. Si el servidor de identidad empezaba a firmar con otra llave, los tokens válidos daban 401 `invalid_token`.
- **Corrección:** si la validación falla con `SecurityTokenSignatureKeyNotFoundException`, se piden las llaves de nuevo (`RequestRefresh`) y se reintenta una sola vez. Si el servidor de identidad no responde, `503 jwks_unavailable`.
- **Archivos:** `poc/src/Fcc.Gateway/Security/JwtVerifier.cs`.
- **Verificación:** compila sin errores ni avisos y la demo sigue en 48 de 48. **No se probó la rotación** porque no hay un servidor de identidad local (el ambiente local usa `JWT_DEV_SIGNING_KEY`). La revisión la probó con uno de prueba: tras el cambio, una llamada 15 s después de la rotación dio 200.
- **Verificación posterior:** en el avance 3, la prueba `JwtRotationTests` levanta un servidor de identidad de prueba, cambia la llave y comprueba que los tokens nuevos pasan y los de la llave vieja dan 401 (AV-05).
- **Recomendación:** que el servidor de identidad publique la llave nueva antes de empezar a firmar con ella.
- **Estado:** ✅

### AJ-04 · JSON con forma inesperada: 400 en lugar de 500
- **Problema:** un webhook de Meta con firma válida y un JSON con otra forma (`[]` o `{"entry":[5]}`) lanzaba `InvalidOperationException`, que no se atrapaba, y respondía 500.
- **Corrección:** `catch (Exception ex) when (ex is JsonException or InvalidOperationException)` → `400 invalid_json`.
- **Archivos:** `poc/src/Fcc.Gateway/Security/InboundVerifiers.cs`.
- **Verificación:** webhooks firmados con `[]` y con `{"object":"whatsapp_business_account","entry":[5]}` → **400** `invalid_json`.
- **Estado:** ✅

---

## Avance 3 y 4 (`CAMBIOS-GATEWAY-3.md`, `CAMBIOS-GATEWAY-4.md` y `CAMBIOS-GATEWAY-5.md`)

### AV-01 · Tokens de la URL en los registros
- **Problema:** `hub.verify_token` de Meta y `access_token` de SignalR viajan en la consulta (`?...`). nginx y YARP escribían la URL completa en sus registros, con esos valores.
- **Corrección:**
  - nginx: formato `sin_consulta` con `$uri`, que no incluye la consulta, y `error_log` en `crit`, porque en `error` también escribe la URL completa.
  - YARP: `Logging__LogLevel__Yarp: Warning`, porque en `Information` escribe la URL completa.
  - `edge.traffic_log.path` se guarda sin la consulta.
- **Archivos:** `poc/nginx.conf`, `poc/docker-compose.yml`, `poc/src/Fcc.Gateway/Logging/TrafficLogWriter.cs`.
- **Verificación:** la revisión de `CAMBIOS-GATEWAY-5.md` hizo una verificación de Meta y una conexión de SignalR: ni `docker compose logs` ni `edge.traffic_log` mostraron el token. En local, `Probar-Api -Ruta '/v1/pedidos?token=prueba'` queda en `Ver-Trafico` con `path` = `/v1/pedidos` (guía, sección 3 G).
- **Efecto secundario:** con `crit`, nginx ya no muestra los errores de conexión con las réplicas. Para investigar uno, bajar el nivel un momento.
- **Estado:** ✅

### AV-02 · WebSocket a través del balanceador
- **Problema:** por el puerto 8080, SignalR respondía 400, porque nginx no pasaba los encabezados `Upgrade` y `Connection`.
- **Corrección:** `map $http_upgrade $connection_upgrade`, `proxy_http_version 1.1` y los dos encabezados. El cluster `fcc` de `fcc-local.sql` tiene `activity_timeout_ms` de 60 000, para que la conexión no se corte a los 5 s.
- **Archivos:** `poc/nginx.conf`, `poc/db/locales/fcc-local.sql`.
- **Verificación:** la revisión de `CAMBIOS-GATEWAY-5.md` comprobó que SignalR responde 101 por el 8080. **No se probó en esta máquina**, porque necesita FCC corriendo (queda para AV-07).
- **Estado:** ✅

### AV-03 · Comentario `//` en la solución
- **Problema:** `Fcc.Gateway.Poc.slnx` es XML y tenía un comentario `//`. `dotnet build` fallaba con MSB4025.
- **Corrección:** comentario quitado y carpeta `/tests/` agregada a la solución.
- **Archivos:** `poc/Fcc.Gateway.Poc.slnx`.
- **Estado:** ✅

### AV-04 · Registro de tráfico en PostgreSQL
- **Problema:** el registro de tráfico solo salía por la consola: no se podía consultar ni guardar.
- **Corrección:**
  - Tabla `edge.traffic_log`, particionada por día. `edge.traffic_log_mantener` crea las particiones de los próximos días y borra las de más de 7 (`TrafficLog:RetentionDays`).
  - Rol `fcc_gateway_log`: puede insertar, pero no leer. Solo puede borrar a través del mantenimiento, que borra particiones de más días que los que se le indiquen: llamado con 1 día, borraría el historial anterior. Su clave es `TRAFFIC_DB_PASSWORD` del `.env`.
  - `TrafficLogWriter` guarda por lotes (500 registros o 1 s) con `COPY`. Si falla, reintenta una vez y después descarta y cuenta en `logDropped`: nunca frena una llamada. Al apagarse, guarda lo que tenía pendiente.
  - `Ver-Trafico` en `probar.ps1` muestra las últimas llamadas guardadas.
- **Migración:** `poc/db/migraciones/002-traffic-log.sql`, para bases ya creadas (o borrar la base con `docker compose down -v`).
- **Decisión temporal:** el registro va directo a PostgreSQL, **sin SQS** como pide la SPEC-008 y sin guardar cuerpos. SQS y S3 con enmascarado siguen pendientes (CA-10 y CA-13). Cuando haya SQS, el escritor cambia y la tabla se mantiene.
- **Archivos:** `poc/db/migraciones/002-traffic-log.sql` (nueva), `poc/db/init.sh`, `poc/docker-compose.yml`, `poc/.env.example`, `poc/src/Fcc.Gateway/Logging/TrafficLogWriter.cs` (nuevo), `poc/probar.ps1`.
- **Verificación:** nueva verificación en la demo: la llamada queda en `edge.traffic_log` con el mismo `trace_id` que `X-Correlation-Id` (SPEC-008 CA-01). Demo → **49 de 49**. La revisión contó 708 filas de las dos réplicas, ninguna perdida, y comprobó que el rol no puede leer y que la retención borra las particiones viejas.
- **Estado:** ✅ (decisión temporal)

### AV-05 · Pruebas automáticas del código
- **Problema:** las verificaciones solo existían en `demo.ps1`, que necesita Docker y tarda unos 2 minutos.
- **Corrección:** proyecto `poc/tests/Fcc.Gateway.Tests` (xUnit), dentro de la solución. Corre con `dotnet test Fcc.Gateway.Poc.slnx`, sin Docker.

  | Archivo | Qué comprueba |
  |---|---|
  | `MetaTests.cs` | Empresa por número o por WABA, varias empresas en un envío, número sin registrar, firma ajena y JSON con forma inesperada (FCC-01, AJ-04) |
  | `TrafficLogTests.cs` | Con el canal lleno se cuentan los registros perdidos (COR-05) |
  | `JwtRotationTests.cs` | Rotación de llaves del servidor de identidad (AJ-03) |
  | `ConnectionTests.cs` | HMAC estilo Shopify y genérico, cuerpo alterado, marca de tiempo de más de 300 s, dos API keys activas, conexión desconocida o inactiva (CA-20) |
  | `JwtTests.cs` | Token válido, vencido, de otro emisor, sin `tenant_id`, `alg=none` y sin `Bearer ` (CA-05, CA-06) |
  | `RateLimiterTests.cs` | Sin Redis: la mitad del plan por réplica, `RateLimitDegraded` y sin esperar a Redis (CA-09) |

- **Verificación:** 31 de 31. Además, en una copia se quitó a propósito cada arreglo (tolerancia de la marca de tiempo, conexión inactiva, `token_expired`, `missing_tenant`, división del plan por réplicas, camino rápido sin Redis) y la prueba que lo cubre falló.
- **Archivos:** `poc/tests/Fcc.Gateway.Tests/` (proyecto y 6 archivos de pruebas), `poc/Fcc.Gateway.Poc.slnx`.
- **Verificación:** la revisión de `CAMBIOS-GATEWAY-5.md` introdujo otros 4 errores a propósito (ventana de tiempo, emisor del JWT, límite sin dividir y firma HMAC) y las pruebas detectaron cada uno.
- **Nota:** el camino rápido sin Redis tiene dos protecciones ("Redis no conectado" y "pausa de 5 s tras un fallo"). Quitando una sola, la otra lo sigue cubriendo y la prueba pasa; quitando las dos, falla.
- **Estado:** ✅

### AV-06 · `Ver-Trafico` y verificación en la demo
- **Cambio:**
  - `Ver-Trafico` en `probar.ps1` muestra las últimas llamadas guardadas, con `method` y `path` para ver qué se llamó.
  - La demo comprueba que una llamada quedó en `edge.traffic_log` con su `trace_id` (SPEC-008 CA-01).
  - La guía tiene la sección 2b (`dotnet test`) y, en la sección 3 G, filas para el registro, la ruta sin `?...` y `logDropped`.
- **Archivos:** `poc/probar.ps1`, `poc/demo.ps1`, `docs/pruebas/guia-validacion-gateway.md`, `poc/README.md`.
- **Ajuste a lo pedido:** la revisión proponía comprobar la ruta sin `?...` con `Probar-VerificacionMeta`. Esa llamada la responde el gateway directamente (`Program.cs`, `MapGet("/webhooks/meta")`), no pasa por el registro y nunca aparece en `Ver-Trafico`: la prueba habría pasado sin comprobar nada. Se usa `Probar-Api -Ruta '/v1/pedidos?token=prueba'`.
- **Verificación:** demo **49 de 49**. Si falla solo esta verificación, la base es anterior al 2026-12-18 y no tiene la tabla (pasó en una máquina del equipo; se arregla con `docker compose down -v`).
- **Estado:** ✅

---

## Pendientes que deja esta bitácora
1. Mensaje de punta a punta con FCC: del simulador de WhatsApp a la consola de FCC y de vuelta, con SignalR conectado 5 minutos (`CAMBIOS-GATEWAY-5.md`, tarea 3). Anotar el resultado como **AV-07**, aunque falle. **No abrir el túnel con las rutas de `fcc-local.sql` cargadas.**
2. Estado de la última recarga en `/edge/status` (CA-18), caché de configuración en disco (CA-12) y enmascarado de cuerpos (CA-13).
3. *Span link* y exportación a OpenTelemetry (COR-06).
4. FCC: leer `X-Fcc-Tenant-Status` en la ingesta y cambiar su ruta a `/webhooks/meta`.
   Acordar también el formato del token: `tenant_id` o `empresa_id`, emisor y audiencia, y algoritmo de firma (HS256 o RS256/ES256).
5. Decidir con FCC los temas FCC-04, FCC-05 y FCC-06.
6. JWT contra la identidad real y `/readyz` revisando el JWKS (FCC-07).
7. Registro de tráfico a SQS y S3 con enmascarado. Hoy va directo a `edge.traffic_log` (AV-04).

## Cómo agregar una entrada nueva
Copia este bloque al final de la sección que corresponda y súmala a la tabla del resumen:

```markdown
### AV-08 · Título corto
- **Problema:** qué fallaba y qué efecto tenía.
- **Causa:** por qué pasaba (si se sabe).
- **Corrección:** qué se cambió.
- **Archivos:** rutas.
- **Verificación:** cómo se comprobó y el resultado.
- **Estado:** ✅ / 🟡 / ❌
```
