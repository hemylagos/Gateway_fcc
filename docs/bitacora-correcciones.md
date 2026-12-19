# Bitácora de correcciones · Gateway FCC (prueba de concepto)

Registro de cada corrección hecha sobre `poc/` a partir de la carga inicial (commit `6c3afa0`): qué fallaba, por qué, qué se cambió y cómo se comprobó.

- **Origen:** los documentos de revisión `CAMBIOS-GATEWAY.md` (sobre `6c3afa0`), `CAMBIOS-GATEWAY-2.md` (sobre `2dcbc25`), `CAMBIOS-GATEWAY-3.md` (avance 3), `CAMBIOS-GATEWAY-4.md` (sobre `87e070b`), `CAMBIOS-GATEWAY-5.md` (sobre `cc3187e`) `CAMBIOS-GATEWAY-6.md` (sobre `82887a0`, la salida hacia el ERP) y `CAMBIOS-GATEWAY-7.md` (sobre `33a0c0b`, con `gateway-avance-7.patch`).
- **Verificación general:** `demo.ps1` pasaba **49 de 49** hasta el avance 4 (tenía 33 al inicio, 47 tras la primera revisión, 48 tras la segunda y 49 con el avance 3). Con la salida (AV-08) tuvo 59 y pasó **59 de 59**; con AV-09 tiene **60**. `dotnet test Fcc.Gateway.Poc.slnx`: **108 de 108** (31 hasta el avance 4, 86 con AV-08).
- **Estado del código:** la primera revisión está en el commit `2dcbc25`, la segunda en `5efafe3`, el avance 3 en `87e070b`, las tareas de `CAMBIOS-GATEWAY-4.md` en `cc3187e`, la guía y la bitácora en `82887a0`, los ajustes de `CAMBIOS-GATEWAY-5.md` en `91fccee` y la salida hacia el ERP (AV-08) en `33a0c0b`. Los arreglos de `CAMBIOS-GATEWAY-7.md` (AV-09), sin commit al momento de escribir esta bitácora.

## Cómo leer esta bitácora

| Campo | Significado |
|---|---|
| **ID** | `COR-` corrección de la primera revisión · `AJ-` ajuste de la segunda revisión · `AV-` avances 3 en adelante · `FCC-` acuerdo con FCC · `EXT-` corrección no pedida · `PRU-` corrección de las pruebas |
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
| AV-07 | — | Mensaje de punta a punta con FCC | ❌ (pendiente, necesita FCC) |
| AV-08 | 2026-12-19 | Salida hacia el ERP (rol `egress`, `gateway-out`) | 🟡 (falta la demo dos veces seguidas en 60 de 60) |
| AV-09 | 2026-12-19 | Ruta de la salida decodificada una sola vez y registro sin la ruta | 🟡 (falta la demo) |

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

## Salida hacia el ERP (`CAMBIOS-GATEWAY-6.md`)

### AV-08 · Salida hacia el ERP
- **Pedido:** que FCC llame al ERP de cada negocio por el gateway, sin conocer su host ni su clave (ADR-021 D6, contrato v1 de `CAMBIOS-GATEWAY-6.md`).
- **Cambio:**
  - **Mismo binario, otro rol.** Con `Edge__Role=egress` el gateway solo atiende `/salida/{conexion}{ruta}`, `/healthz`, `/readyz` y `/edge/status`. No usa Redis, ni el límite por IP, ni los secretos de Meta. Con el rol de entrada, `/salida` responde 404.
  - **Servicio `gateway-out`** en `127.0.0.1:8083`, fuera del balanceador y del túnel.
  - **Orden del contrato (1.2):** clave de servicio (`401 invalid_service_key`) → negocio (`404 unknown_tenant`, `403 tenant_suspended`) → conexión (`404 unknown_connection`) → destino (`403 destination_blocked`) → límite por negocio (`429 too_many_outbound`) → circuit breaker (`503 circuit_open`) → llamada con reintentos → registro.
  - **Dos tipos de respuesta (1.3):** si el ERP respondió, su código y su cuerpo con `X-Fcc-Upstream-Status`; si no, `X-Fcc-Error` y `{"error","traceId"}`. Los `X-Fcc-*` que mande el ERP se quitan, para que no pueda fingir un error del gateway.
  - **SSRF:** solo HTTPS, salvo `es_sistema_prueba`; host en `allowed_hosts`; el DNS se revisa al conectar y se conecta a la IP revisada. Si una sola IP del nombre es interna, se bloquea. El `HttpClient` no sigue redirecciones ni usa el proxy del sistema.
  - **Reintentos:** solo GET, HEAD o con `Idempotency-Key`; como máximo 2, con espera creciente, ante tiempo agotado, error de conexión, 502, 503 o 504.
  - **Credenciales** `api_key`, `bearer` y `basic`, leídas de `edge.dev_secret`.
  - **Datos:** migración `003-salida.sql` con `edge.outbound_connection` y `edge.service_credential`, que corre `init.sh` al crear la base, y `salida-demo.sql`, con la clave de servicio de FCC (solo su hash) y la conexión `erp-echo`. `fcc-local.sql` agrega la conexión `erp` al simulador de ERP de FCC.
  - **Secretos nuevos en el `.env`:** `FCC_SERVICE_KEY` y `ERP_SIM_KEY`. `crear-env.ps1` ahora agrega a un `.env` existente las variables que le falten, sin cambiar las que ya tiene.
  - **Herramientas:** `Probar-Salida`, `Ver-Estado 8083`, y `Ver-Trafico` con las columnas `direction` y `contrato`.
- **Ajustes al documento** (avisar a Rubén; ninguno cambia lo que Kiro programa, salvo el punto 2, que es de configuración):
  1. **SSRF en un sistema de prueba.** El documento bloquea toda IP privada y solo exceptúa `host.docker.internal`. Pero el ERP de la demo (echo) tiene una IP privada de Docker, y el de las pruebas, `127.0.0.1`. En una conexión `es_sistema_prueba` se permiten IP privadas y loopback, solo para los hosts de su `allowed_hosts`. Link-local y los metadatos de AWS (`169.254.169.254`, `fd00:ec2::254`) se bloquean siempre.
  2. **Dirección de la salida.** `http://gateway-out:8080` solo existe dentro de Docker. FCC corre en la máquina y llama a `http://localhost:8083`. FCC debe leer esa dirección de su configuración.
  3. **Trazas.** El documento decía "se continúa" (1.1) y "traza propia hacia el ERP" (1.2, paso 5). Se hacen las dos: la salida continúa la traza de FCC, y `X-Correlation-Id` y `trace_id` son los de FCC; el ERP recibe un `traceparent` nuevo, sin el id de FCC. Por eso el propagador que ignora la traza de afuera solo se registra con el rol de entrada.
  4. **Redirecciones.** No estaban en el documento. Seguir una redirección hacia una IP interna saltaría la revisión SSRF. No se siguen: la respuesta `3xx` llega a FCC tal cual, con `X-Fcc-Upstream-Status`, como cualquier respuesta del ERP.
  5. **Qué cuenta en el circuit breaker.** Se cuenta la llamada completa, no cada intento: un GET con sus 2 reintentos fallidos es una falla. Cuentan el tiempo agotado, el error de conexión y las respuestas 502, 503 y 504; un 4xx del ERP no. El estado es de cada réplica, en memoria.
  6. **`direction = 'out'`**, no `'salida'`: la tabla ya usa `'in'` para la entrada. El contrato va en una columna nueva, `contrato`.
  7. **Cuerpo de FCC de hasta 1 MiB**, como en la entrada. Si es más grande, `413 body_too_large`. Es un código que el contrato no tenía.
  8. **Tiempo por contrato:** columna nueva `timeouts_contrato` (p. ej. `{"productos": 8000}`), porque el documento lo pedía y la tabla no tenía dónde guardarlo.
  9. **`X-Fcc-Contrato` no se exige.** Si falta, la llamada sigue con el tiempo de la conexión y el registro queda sin contrato. Exigirlo agregaría otro código de error al contrato.
  10. **Migración aparte.** `003-salida.sql` no se copió en `init.sql`: `init.sh` la corre al crear la base, igual que la 002. Así hay un solo lugar con las tablas. Además, da permiso de lectura al rol del gateway y agrega las tablas al trigger de versión, que el documento no mencionaba.
  11. **Validación por elemento:** una conexión con la URL mal escrita, sin su secreto o con un secreto `basic` sin `usuario:clave` se excluye y aparece en `excluded` de `/edge/status`. HTTP, un host fuera de la lista o una IP interna no la excluyen: esas se rechazan en cada llamada con 403, para que FCC vea la causa.
  12. **Circuit breaker y límite hechos a mano**, sin Polly. Así se controla exactamente qué cuenta como falla (punto 5), y no hace falta agregar paquetes.
- **Archivos:** `poc/src/Fcc.Gateway/Salida/` (`SalidaHandler.cs`, `SsrfGuard.cs`, `Resiliencia.cs`, `SalidaExtensions.cs`), `Program.cs`, `Edge/EdgeConfigLoader.cs`, `Edge/EdgeModels.cs`, `Edge/EdgeState.cs`, `Logging/TrafficLog.cs`, `Logging/TrafficLogWriter.cs`, `poc/src/Fcc.EchoBackend/Program.cs`, `poc/db/migraciones/003-salida.sql`, `poc/db/salida-demo.sql`, `poc/db/init.sh`, `poc/db/locales/fcc-local.sql`, `poc/docker-compose.yml`, `poc/.env.example`, `poc/crear-env.ps1`, `poc/demo.ps1`, `poc/probar.ps1`, `poc/tests/Fcc.Gateway.Tests/SalidaTests.cs`, `poc/README.md`, `docs/pruebas/guia-validacion-gateway.md`.
- **Verificación:**
  - `SalidaTests.cs`: 55 casos con un ERP falso en memoria, que cuenta también las conexiones TCP. Cubren todo el cuadro 2.1 del documento, más redirecciones, encabezados `X-Fcc-*` del ERP, codificación de la ruta, `bearer` y `basic`, tiempo por contrato, circuito medio abierto, 4xx que no abren el circuito, reglas de direcciones IPv4 e IPv6 y conexiones mal configuradas. `dotnet test`: **86 de 86**.
  - **Pruebas que fallan si se quita lo que comprueban:** en una copia se quitó cada protección y falló al menos una prueba: DNS revisado al conectar, 169.254 siempre bloqueada, solo HTTPS, `allowed_hosts`, redirecciones, regla de reintentos, máximo de reintentos, `X-Fcc-Upstream-Status`, `X-Fcc-Error`, `X-Fcc-*` en la ida y en la vuelta, 4xx fuera del circuito, circuito abierto, negocio suspendido, límite por negocio, límite de 1 MB y tiempo por contrato.
  - **Nota:** la IP escrita en la URL se revisa dos veces, al armar el destino y al conectar. Quitando solo la primera, la segunda la cubre y la prueba pasa; quitando las dos, falla.
  - **Docker, aparte del stack de la demo:** con PostgreSQL, `echo` y la imagen nueva en contenedores temporales y claves falsas: `init.sh` crea la base con la migración 003 y los datos de la demo; 003 y `salida-demo.sql` se pueden correr dos veces; `fcc-local.sql` carga la conexión `erp`. `gateway-out` respondió 200 con la credencial correcta y sin `X-Fcc-*`, 404 `unknown_connection`, 401, 502 hacia el simulador apagado, y 403 hacia `169.254.169.254` y hacia la IP privada de `echo` en una conexión normal. Además, continuó la traza de FCC y guardó cada llamada con `direction = out` y sin `?...` (desde AV-09 se guarda solo `/salida/{conexion}`). Con el rol de entrada, `/salida` dio 404, `/v1` siguió igual y el registro siguió guardando aun sin la columna `contrato` (base anterior), con `logDropped: 0`.
  - **Demo:** sección "Salida hacia el ERP", con 10 verificaciones nuevas. Con la base recreada (`.\crear-env.ps1`, luego `docker compose down -v; docker compose up -d --build`), la demo dio **59 de 59** el 2026-12-19. La primera vez se cortó porque el `.env` no tenía `FCC_SERVICE_KEY` ni `ERP_SIM_KEY`; ahora `demo.ps1` lo avisa al inicio. La segunda corrida habría fallado (ver AV-09, punto 3).
- **Verificación posterior (`CAMBIOS-GATEWAY-7.md`):** la revisión encontró tres problemas, arreglados en AV-09: la ruta se decodificaba dos veces y dejaba pasar `..` escondido; el registro guardaba la ruta, donde el mapa del negocio puede poner el documento; y la demo fallaba en la segunda corrida por una traza fija.
- **Estado:** 🟡 hasta que la demo pase dos veces seguidas con 60 de 60.

### AV-09 · Ruta de la salida decodificada una sola vez y registro sin la ruta
- **Problema:**
  1. **Ruta decodificada dos veces.** La ruta salía de `RouteValues["ruta"]`, que ASP.NET Core ya decodificó, y `PathString.ToUriComponent()` dejaba las secuencias `%XX` que quedaban. Lo que FCC mandó codificado dos veces llegaba al ERP codificado una sola vez (`%252e%252e%252fadmin` llegaba como `..%2fadmin`), y `..%2F` y `..%5C` pasaban sin revisión. Un ERP que decodifique `%2F`, o IIS, que trata `\` como `/`, se podía salir de la ruta base. Reproducido en una copia: las tres respondían 200.
  2. **El registro guardaba la ruta.** Ya no guardaba la parte `?...`, pero el mapa del negocio puede poner el documento en la ruta (`/clientes/{documento}`).
  3. **La demo fallaba en la segunda corrida.** Usaba una traza fija (`'f' * 32`), y la consulta encontraba también la fila de la corrida anterior: `filas: 2`.
- **Corrección:** `gateway-avance-7.patch`, de la revisión, con dos ajustes.
  - `SalidaHandler.RutaSegura` toma la ruta de `RawTarget`, sin decodificar, y decodifica una vez cada segmento. Rechaza con `403 destination_blocked` un segmento que, partido por `/` o `\`, tenga `.` o `..`, o que traiga un carácter de control. Después lo vuelve a codificar. La revisión de la ruta base queda como segunda defensa.
  - El registro guarda solo `/salida/{conexion}`. El contrato y el `trace_id` dicen qué se pidió.
  - La demo usa una traza al azar en cada corrida y comprueba que `..%5C` dé 403: **60 verificaciones**.
  - **Ajuste 1, ruta vacía:** con el parche, `/salida/erp` sin nada después daba 403, y antes daba 200. Ahora llama a la raíz de `base_url`, como antes.
  - **Ajuste 2, codificación:** el parche usaba `Uri.EscapeDataString`, que también codifica `( ) ' : @ + , ; =`. Así, `/odata/Clientes('0801')` llegaba al ERP como `/odata/Clientes%28%270801%27%29`. Ahora se codifica según RFC 3986: esos caracteres llegan como están, y `/`, `\`, `%`, los espacios y lo que no es ASCII van como `%XX`.
- **Archivos:** `poc/src/Fcc.Gateway/Salida/SalidaHandler.cs`, `poc/tests/Fcc.Gateway.Tests/SalidaTests.cs`, `poc/demo.ps1`, `docs/pruebas/guia-validacion-gateway.md`, `poc/README.md`.
- **Verificación:**
  - `dotnet test`: **108 de 108**: las 102 del parche y 6 casos más (ruta vacía con y sin `/`, OData, `; = : @ + ,`, UTF-8, `?` en la ruta).
  - **Pruebas que fallan si se quita lo que comprueban:** sin la revisión de `.` y `..` fallan 8; sin la decodificación por segmento, 13; con `Uri.EscapeDataString`, 2; sin aceptar la ruta vacía, 1.
  - Antes de aplicarlo: el parche aplicaba limpio sobre `33a0c0b` y daba 102 de 102 en una copia.
  - **Demo:** falta correrla dos veces seguidas en esta máquina. No hace falta recrear la base, porque no cambió el esquema, pero sí reconstruir las imágenes: `docker compose up -d --build`.
- **Estado:** 🟡 hasta que la demo pase dos veces seguidas con 60 de 60.

---

## Pendientes que deja esta bitácora
1. Mensaje de punta a punta con FCC: del simulador de WhatsApp a la consola de FCC y de vuelta, con SignalR conectado 5 minutos (`CAMBIOS-GATEWAY-5.md`, tarea 3). Con la salida lista, agregar: buscar un cliente por documento desde FCC, por la conexión `erp`, y verlo en `Ver-Trafico` con `direction = 'out'`. Anotar el resultado como **AV-07**, aunque falle. **No abrir el túnel con las rutas de `fcc-local.sql` cargadas, y nunca publicar el puerto 8083.**
2. Estado de la última recarga en `/edge/status` (CA-18), caché de configuración en disco (CA-12) y enmascarado de cuerpos (CA-13).
3. *Span link* y exportación a OpenTelemetry (COR-06).
4. FCC: leer `X-Fcc-Tenant-Status` en la ingesta y cambiar su ruta a `/webhooks/meta`.
   Acordar también el formato del token: `tenant_id` o `empresa_id`, emisor y audiencia, y algoritmo de firma (HS256 o RS256/ES256).
5. Decidir con FCC los temas FCC-04, FCC-05 y FCC-06.
6. JWT contra la identidad real y `/readyz` revisando el JWKS (FCC-07).
7. Registro de tráfico a SQS y S3 con enmascarado. Hoy va directo a `edge.traffic_log` (AV-04).
8. Salida: confirmar con Rubén los ajustes de AV-08 (sobre todo 1, 2 y 3); OAuth2, HMAC y mTLS hacia el ERP; secretos en Secrets Manager.

## Cómo agregar una entrada nueva
Copia este bloque al final de la sección que corresponda y súmala a la tabla del resumen:

```markdown
### AV-10 · Título corto
- **Problema:** qué fallaba y qué efecto tenía.
- **Causa:** por qué pasaba (si se sabe).
- **Corrección:** qué se cambió.
- **Archivos:** rutas.
- **Verificación:** cómo se comprobó y el resultado.
- **Estado:** ✅ / 🟡 / ❌
```
