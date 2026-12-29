# Bitácora de correcciones · Gateway FCC (prueba de concepto)

Registro de cada corrección hecha sobre `poc/` a partir de la carga inicial (commit `6c3afa0`): qué fallaba, por qué, qué se cambió y cómo se comprobó.

- **Origen:** los documentos de revisión `CAMBIOS-GATEWAY.md` (sobre `6c3afa0`), `CAMBIOS-GATEWAY-2.md` (sobre `2dcbc25`), `CAMBIOS-GATEWAY-3.md` (avance 3), `CAMBIOS-GATEWAY-4.md` (sobre `87e070b`), `CAMBIOS-GATEWAY-5.md` (sobre `cc3187e`) `CAMBIOS-GATEWAY-6.md` (sobre `82887a0`, la salida hacia el ERP) `CAMBIOS-GATEWAY-7.md` (sobre `33a0c0b`, con `gateway-avance-7.patch`) `CAMBIOS-GATEWAY-8.md` (sobre `4422efb`, con `gateway-avance-8.patch`), `CAMBIOS-GATEWAY-9.md` (sobre `0dd8fb0` y `bdcf766`), `CAMBIOS-GATEWAY-10.md` (sobre `ff7b8e6` y `e9561e4`), `CAMBIOS-GATEWAY-12.md` (sobre `d0f90b3`) `CAMBIOS-GATEWAY-13.md` (sobre `733ff04`) `CAMBIOS-GATEWAY-14.md` (resultado de AV-07, sobre `d0f90b3`), `CAMBIOS-GATEWAY-15.md` (sobre `b8a5865`; aprobó los avances 13 a 16 sin correcciones) y `CAMBIOS-GATEWAY-16.md` (sobre `b8a5865`, hecho encima del avance 17).
- **Verificación general:** `demo.ps1` pasaba **49 de 49** hasta el avance 4 (tenía 33 al inicio, 47 tras la primera revisión, 48 tras la segunda y 49 con el avance 3). Con la salida (AV-08) tuvo 59 y pasó **59 de 59**; con AV-09 tiene **60**, y la revisión de `CAMBIOS-GATEWAY-8.md` la corrió dos veces seguidas: **60 de 60**; con AV-11 tuvo 62 y con AV-13 tiene **66**, y con AV-18 pasó dos veces seguidas: **66 de 66**. Con AV-19, con AV-20 y con AV-21 volvió a pasar dos veces seguidas: **66 de 66**. Con AV-22 y AV-23 tiene **73** y pasó dos veces seguidas: **73 de 73**. Con AV-24 (cola apagada) volvió a pasar dos veces: **73 de 73**. Con AV-25 y AV-26 pasó dos veces en el stack con la cola apagada, y dos veces en una copia aislada con la cola encendida: **73 de 73**. Con AV-27 y AV-28 tiene **75** y pasó dos veces seguidas en el stack: **75 de 75**. Con AV-32, con AV-33 y con AV-36 volvió a pasar dos veces: **75 de 75**. `dotnet test Fcc.Gateway.Poc.slnx`: **403 de 403** con AV-36, **402 de 402** con AV-33, **376 de 376** con AV-32, **367 de 367** con AV-29, **362 de 362** con AV-27, **339 de 339** con AV-26, **306 de 306** con AV-24, **285 de 285** con AV-23, **268 de 268** con AV-21, **264 de 264** con AV-20 (31 hasta el avance 4, 86 con AV-08, 108 con AV-09, 111 con AV-10, 118 con AV-11, 165 con AV-14, 172 con AV-16, 205 con AV-17, 220 con AV-19).
- **Estado del código:** la primera revisión está en el commit `2dcbc25`, la segunda en `5efafe3`, el avance 3 en `87e070b`, las tareas de `CAMBIOS-GATEWAY-4.md` en `cc3187e`, la guía y la bitácora en `82887a0`, los ajustes de `CAMBIOS-GATEWAY-5.md` en `91fccee` la salida hacia el ERP (AV-08) en `33a0c0b` y los arreglos de `CAMBIOS-GATEWAY-7.md` (AV-09) en `4422efb`. Las tareas de `CAMBIOS-GATEWAY-8.md` (AV-10 a AV-18) están en `0dd8fb0`, y la bitácora con AV-14 en ✅ en `bdcf766`. La tarea 1 de `CAMBIOS-GATEWAY-9.md` (AV-19) está en `ff7b8e6`. La revisión del 2026-12-22 (AV-20) está en `e9561e4`. El límite de 3 MiB para Meta (AV-21) y `CAMBIOS-GATEWAY-10.md` (AV-22 y AV-23) están en `d0f90b3`; `CAMBIOS-GATEWAY-11.md` los revisó y no pidió correcciones. La etapa 1 de `CAMBIOS-GATEWAY-12.md` (AV-24) está en `66b6495`. Las etapas 2 a 4 (AV-25 y AV-26) están en `733ff04`; `CAMBIOS-GATEWAY-13.md` las aprobó sin correcciones. AV-27 y AV-28 están en `48c7a7c`. AV-29 está en `aa5658f`. AV-30 está en `6c24512`. AV-31 está en `b8a5865`. AV-32 está en `dc19ea8`. AV-33 está en `fce151e`; `CAMBIOS-GATEWAY-17.md` aprobó AV-32 y AV-33 sin correcciones. AV-34 está en `0c464c3`. AV-35 está en `b43e73d`. AV-36 está en `0a5294b`.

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
| FCC-06 | 2026-12-16 | Tiempo de espera configurable por cluster | ✅ (rutas `/api` y `/hubs` en `fcc-local.sql`) |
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
| AV-07 | 2026-12-23 | Mensaje de punta a punta con FCC | ✅ (lo probó Rubén con `d0f90b3`, antes de AV-24 a AV-29) |
| AV-08 | 2026-12-19 | Salida hacia el ERP (rol `egress`, `gateway-out`) | ✅ |
| AV-09 | 2026-12-19 | Ruta de la salida decodificada una sola vez y registro sin la ruta | ✅ |
| AV-10 | 2026-12-21 | `..;` escondido en la ruta de la salida | ✅ |
| AV-11 | 2026-12-21 | Estado de la última recarga y un aviso por elemento excluido (CA-18) | ✅ |
| AV-12 | 2026-12-21 | Enmascarado de cuerpos y encabezados (CA-13) | ✅ (S3 en la fase de AWS) |
| AV-13 | 2026-12-21 | Arranque sin PostgreSQL: falla de forma ordenada (CA-12) | ✅ |
| AV-14 | 2026-12-21 | OpenTelemetry, *span link* y Jaeger (COR-06) | ✅ (falta ver la pantalla de Jaeger, opcional) |
| AV-15 | 2026-12-21 | Contrato de `edge.*` para FCC (FCC-04) | ✅ (documento; el código es de FCC) |
| AV-16 | 2026-12-21 | `/readyz` revisa el JWKS (FCC-07) | ✅ (falta la identidad real de FCC) |
| AV-17 | 2026-12-21 | OAuth2 (`oauth2_cc`) y HMAC hacia el ERP | ✅ (falta un ERP real con OAuth2) |
| AV-18 | 2026-12-21 | nginx vuelve a resolver las IP de los gateways | ✅ |
| AV-19 | 2026-12-21 | El JWT de FCC: `empresa_id` y `sub` (3.5) | ✅ (falta probar con un token real de FCC) |
| AV-20 | 2026-12-22 | Siete fallos encontrados al revisar la entrada y la salida | ✅ |
| AV-21 | 2026-12-22 | Webhooks de Meta de hasta 3 MiB | ✅ |
| AV-22 | 2026-12-22 | Rol `fcc_edge_admin`: FCC guarda credenciales sin poder leerlas | ✅ |
| AV-23 | 2026-12-22 | `409 invalid_connection`: conexión mal configurada | ✅ |
| AV-24 | 2026-12-22 | Cola de entrada con RabbitMQ: guardar antes de responder a Meta (apagada) | ✅ |
| AV-25 | 2026-12-23 | Worker que entrega a FCC desde la cola (rol `delivery`) | ✅ |
| AV-26 | 2026-12-23 | Mensajes fallidos, reenvío, estado y medición | ✅ |
| AV-27 | 2026-12-23 | La salida no repite un pedido o un ticket (`reconoce_idempotencia`) | ✅ |
| AV-28 | 2026-12-23 | nginx tardaba hasta 30 segundos en ver las IP nuevas de los gateways | ✅ |
| AV-29 | 2026-12-23 | `/webhooks/meta` llega a FCC en local, y la clave de firma de Meta es la misma | ✅ (falta con FCC real) |
| AV-30 | 2026-12-24 | Preparación para UAT, parte 1: imagen sin root, base sin datos de demo y rutas hacia FCC | ✅ (falta en el PostgreSQL y el clúster de UAT) |
| AV-31 | 2026-12-24 | Preparación para UAT, parte 2: archivos de Kubernetes, prueba rápida y guía | 🟡 (probado en un clúster local con AV-34; falta UAT) |
| AV-32 | 2026-12-26 | `/v1` lleva a la API pública de FCC, con límites propios (apagada) | ✅ (falta con FCC real y en UAT) |
| AV-33 | 2026-12-28 | Avisos de proveedores de WhatsApp: `/webhooks/proveedor/{clave}` (apagada) | ✅ (falta con FCC real, un proveedor y en UAT) |
| AV-34 | 2026-12-28 | Los archivos de Kubernetes, probados en un clúster local; `probar-uat.ps1` daba 6 fallas falsas | ✅ (falta UAT) |
| AV-35 | 2026-12-28 | Pruebas automáticas en GitHub en cada subida | ✅ |
| AV-36 | 2026-12-28 | Un cliente que corta quedaba como `400` o `500` en el registro; dos pruebas inestables | ✅ |
| AV-37 | 2026-12-29 | Carga y caídas medidas en el clúster local | ✅ |
| AV-38 | 2026-12-29 | Muchos avisos grandes a la vez tumbaban el pod | ✅ |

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
- **Verificación posterior:** el *span link* y OpenTelemetry quedaron en AV-14.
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
- **Verificación posterior (`CAMBIOS-GATEWAY-8.md`):** `poc/db/locales/fcc-local.sql` crea las rutas `fcc-api` (`/api/{**rest}`) y `fcc-hubs` (`/hubs/{**rest}`) con `auth none`, porque FCC valida su propio token, y el cluster `fcc` con 60 000 ms.
- **Estado:** ✅

### FCC-07 · JWT en la API pública
- **Problema:** `/v1` solo aceptaba API key. SPEC-008 RF-02 pide JWT.
- **Corrección:**
  - Nuevo `JwtVerifier`. Valida la firma, `iss`, `aud`, `exp` y `nbf` (30 s de tolerancia), exige el claim `tenant_id` y rechaza `alg=none`.
  - Las llaves salen de `Jwt:Authority` (OIDC/JWKS) o de `Jwt:DevSigningKey` (HS256, solo local).
  - Nuevos modos de autenticación: `jwt` y `jwt_or_api_key`. `/v1` usa `jwt_or_api_key`: JWT si llega `Authorization: Bearer`, si no API key.
- **Archivos:** `Security/JwtVerifier.cs` (nuevo), `EdgeMiddleware.cs`, `Program.cs`, `Fcc.Gateway.csproj`, `docker-compose.yml`, `.env.example`, `poc/db/init.sql`, migración `001`.
- **Verificación:** demo con 6 casos: válido, vencido, otro emisor, sin `tenant_id`, `alg=none` y firmado con otra clave.
- **Pendiente:** probarlo contra la identidad real (SPEC-005) y que `/readyz` revise el JWKS.
- **Verificación posterior:** `/readyz` revisa el JWKS desde AV-16. Falta la identidad real.
- **Estado:** ✅

### Temas de la parte 3 sin cambios en el gateway
| Tema | Motivo |
|---|---|
| FCC-02 · Ruta del webhook | Se mantiene `/webhooks/meta`; **FCC** cambia la suya |
| FCC-04 · `fcc.*` alimenta `edge.*` | El esquema `fcc.*` no está en este repositorio. El contrato de lo que FCC tiene que llenar está en `docs/contrato-edge-fcc.md` (AV-15) |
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
- **Verificación:** la revisión de `CAMBIOS-GATEWAY-5.md` comprobó que SignalR responde 101 por el 8080. **No se probó en esta máquina**, porque necesita FCC corriendo. Quedó comprobado con FCC real en AV-07 (2026-12-23).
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
- **Verificación posterior (`CAMBIOS-GATEWAY-8.md`):** la revisión corrió la demo dos veces seguidas en una copia limpia de `4422efb`: **60 de 60** las dos. Los ajustes 1 a 12 se revisaron el 2026-12-21 y ninguno cambia el contrato que usa FCC.
- **Estado:** ✅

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
  - **Demo:** al reconstruir las imágenes, `lb` (nginx) se quedó con las IP viejas de `gateway-a` y `gateway-b`, y una le tocó a `gateway-out`: la mitad de las llamadas recibían 404. Se arregla con `docker compose restart lb`. No es un problema del parche.
- **Verificación posterior (`CAMBIOS-GATEWAY-8.md`):** en una copia limpia de `4422efb`: 108 de 108, la demo 60 de 60 dos veces seguidas, y con curl `..%2F`, `..%5C` y `..\` dan 403, y OData y `v1;x=1` pasan. Encontró un hueco que dejó el ajuste 2: ver AV-10.
- **Estado:** ✅

### AV-10 · `..;` escondido en la ruta de la salida
- **Problema:** desde AV-09, `;` no se codifica, así que `..;/admin` y `..%3B/admin` llegaban al ERP como `..;/admin`. Tomcat y Jetty quitan lo que va después del `;` en cada segmento, leen `..` y la llamada sale de la ruta permitida. La revisión no lo detectaba, porque `..;` no es igual a `..`.
- **Corrección:** `gateway-avance-8.patch`, de la revisión, sin cambios. En `SalidaHandler.RutaSegura`, antes de comparar con `.` y `..`, se corta cada parte en el primer `;`. `Clientes('0801')` y `v1;x=1` siguen pasando.
- **Archivos:** `poc/src/Fcc.Gateway/Salida/SalidaHandler.cs`, `poc/tests/Fcc.Gateway.Tests/SalidaTests.cs` (3 casos en `Una_ruta_que_sube_de_carpeta_se_rechaza`: `..;/admin`, `..%3B/admin` y `.;x=1/admin`).
- **Verificación:**
  - El parche aplicaba limpio sobre `4422efb`.
  - `dotnet test`: **111 de 111**.
  - **Pruebas que fallan si se quita lo que comprueban:** sin cortar en `;` fallan las 3 nuevas.
  - **Demo:** falta correrla dos veces seguidas en esta máquina: `docker compose up -d --build`, después `docker compose restart lb` y `.\demo.ps1` dos veces. No hace falta recrear la base.
- **Estado:** ✅ La demo pasó dos veces seguidas con 66 de 66 (2026-12-21).

## Tareas de `CAMBIOS-GATEWAY-8.md`

### AV-11 · Estado de la última recarga y un aviso por elemento excluido (CA-18)
- **Problema:** `/edge/status` mostraba `excluded` y `lastReloadError`, pero no si la última recarga salió bien, cuándo ni cuánto tardó. Además, cada recarga volvía a escribir un aviso por cada elemento excluido: una alarma sobre esos avisos saltaría en cada cambio de configuración, aunque el problema fuera el mismo.
- **Corrección:**
  - `/edge/status` tiene un bloque `lastReload`: `{ "version", "at", "durationMs", "ok", "excludedCount" }`. `ok` es `false` si la recarga falló entera; en ese caso `version` es la que sigue activa, y `lastReloadError` dice por qué.
  - `EdgeConfigLoader.AvisarExcluidos` escribe un aviso `Warning` por cada elemento que queda excluido y antes no lo estaba, por ejemplo `Excluido route/ruta-rota: Invalid path ...`. Si sigue excluido en la recarga siguiente, no se repite. Cuando deja de estar excluido, escribe `Ya no está excluido route/ruta-rota` con nivel `Information`. Ese aviso es la "alerta" de CA-18; en AWS se le pone una alarma de CloudWatch.
  - **Decisión:** un elemento que sigue excluido pero por otro motivo vuelve a avisar, porque el problema cambió. Si se rompe, se arregla y se vuelve a romper, también avisa otra vez.
  - `Ver-Rutas` (`probar.ps1`) muestra la última recarga de cada réplica.
- **Archivos:** `poc/src/Fcc.Gateway/Edge/EdgeState.cs`, `Edge/EdgeConfigLoader.cs`, `Program.cs`, `poc/tests/Fcc.Gateway.Tests/RecargaTests.cs`, `poc/demo.ps1`, `poc/probar.ps1`, `docs/pruebas/guia-validacion-gateway.md`, `poc/README.md`.
- **Verificación:**
  - `RecargaTests.cs`, 7 casos: una ruta inválida avisa una sola vez en dos recargas; al corregirla sale de `excluded` y se escribe el aviso `Information`; si se rompe otra vez vuelve a avisar; mismo elemento con otro motivo; un aviso por cada elemento nuevo; `lastReload` con versión, duración y excluidos; una recarga fallida queda con `ok: false` y la versión anterior. `dotnet test`: **118 de 118**.
  - **Pruebas que fallan si se quita lo que comprueban:** sin recordar los excluidos anteriores fallan 2; sin el aviso al corregir, 1; comparando solo por tipo e id, 1; sin guardar la duración ni el resultado, 2.
  - **Nota:** las pruebas llaman a `AvisarExcluidos` como lo hace `ReloadAsync`, porque `ReloadAsync` necesita PostgreSQL. Que `ReloadAsync` le pase los excluidos anteriores, y que `ExecuteAsync` anote `lastReload`, lo comprueban la demo y la prueba en Docker.
  - **Docker, aparte del stack de la demo:** PostgreSQL y la imagen nueva en contenedores temporales. Al arrancar, `lastReload` con `ok: true` y 0 excluidos. Una ruta inválida y otra recarga: `excludedCount: 1` y **un solo** aviso `Excluido route/ruta-rota` en el registro, aunque hubo dos versiones (v15 y v16). Al borrarla: `Ya no está excluido route/ruta-rota` y `excluded: []`. Quitando el permiso de lectura de una tabla, la recarga falló: `ok: false`, `version` siguió en la anterior y `lastReloadError` dijo la causa; al devolver el permiso, `ok: true` otra vez.
  - **Demo:** en la sección CA-18, después de la ruta inválida, se fuerza otra recarga y se comprueba que `lastReload` tenga `ok: true`, la versión nueva y los excluidos contados, y que el registro de `gateway-a` tenga **un** aviso de `ruta-rota`. Son 2 verificaciones más: **62**. Falta correrla dos veces seguidas.
- **Verificación posterior (2026-12-21):** la primera corrida de la demo con la imagen nueva dio una falla en "La ruta inválida quedó excluida y reportada", con `excluded` vacío. La causa venía de antes: la recarga publicaba las rutas en YARP y después guardaba los datos y los excluidos, así que la demo podía ver `/v2/ping` en 200 y leer `/edge/status` en ese instante. Ahora `EdgeConfigLoader` guarda primero los datos y los excluidos (`Swap` con `marcarCargada: false`), después publica las rutas y al final marca la configuración como cargada (`MarcarCargada`), para que en el primer arranque nunca se atienda sin rutas (CA-12). `dotnet test`: 205 de 205.
- **Estado:** ✅ La demo pasó dos veces seguidas con 66 de 66 (2026-12-21).

### AV-12 · Enmascarado de cuerpos y encabezados (CA-13)
- **Problema:** CA-13 pide que lo que se guarde de una llamada no tenga tarjetas, documentos ni credenciales. La prueba de concepto no guarda cuerpos (AV-04), pero en AWS se subirán a S3, y la función tiene que existir y estar probada antes.
- **Corrección:** `Logging/Enmascarado.cs`, con `Cuerpo(texto)` y `Encabezados(lista)`. Devuelve una copia segura y nunca lanza error por el contenido.
  - **Tarjetas:** de 13 a 19 dígitos, seguidos o con espacios o guiones, que pasan la prueba de Luhn, quedan como `************1111`. Dentro de un tramo de números se busca la tarjeta más larga que empiece en cada grupo, sin pasar de 19 dígitos, así el costo no crece con el largo del cuerpo.
  - **Documentos:** la lista `Enmascarado:Documentos` (por defecto el DNI de Honduras, `\d{4}-?\d{4}-?\d{5}`). Quedan los 4 últimos dígitos y los guiones: `****-****-*2345`. No se busca un documento dentro de un número más largo. Si se configura la lista, reemplaza a la de por defecto.
  - **Campos por nombre:** `password`, `clave`, `token`, `secret`, `authorization`, `cvv` y `pin` (configurables en `Enmascarado:Campos`), en cualquier nivel del JSON, sin importar mayúsculas, quedan como `"***"`, aunque el valor sea un objeto. También cuentan como parte del nombre: `accessToken`, `client_secret` o `X-Pin`, pero no `shipping` ni `spinner`.
  - **Texto y JSON mal formado:** `password=...`, `"clave": "..."` y `Authorization: Bearer ...` quedan como `***`; después se buscan tarjetas y documentos.
  - **Encabezados:** `Authorization`, `Proxy-Authorization`, `Cookie`, `Set-Cookie`, `X-Api-Key`, `X-Fcc-Service-Key`, las firmas (`*signature*`, `*firma*`) y los que tienen un campo sensible en el nombre (`X-Auth-Token`) no se devuelven nunca. Los demás, con el valor enmascarado.
  - **Decisión:** si una expresión tarda más de 250 ms, se devuelve `***` en lugar del cuerpo: es mejor perderlo que guardarlo sin enmascarar.
  - Hoy no se usa en ninguna llamada, porque el gateway no guarda cuerpos. En AWS se usa antes de subir a S3.
- **Archivos:** `poc/src/Fcc.Gateway/Logging/Enmascarado.cs`, `poc/tests/Fcc.Gateway.Tests/EnmascaradoTests.cs`.
- **Verificación:**
  - `EnmascaradoTests.cs`, 22 casos: tarjetas válidas (seguidas, con espacios, con guiones, Amex), 16 dígitos sin Luhn, teléfono y número de 23 dígitos sin tocar, DNI con y sin guiones, campos anidados, tarjeta como número JSON, JSON mal formado, formularios y `Authorization: Bearer`, encabezados, lista de documentos desde la configuración, un documento dentro de un número más largo, un cuerpo de 300 000 números y vacío o nulo.
  - **Pruebas que fallan si se quita lo que comprueban:** sin Luhn fallan 3; sin documentos, 5; documentos sin el límite de dígitos, 8; campos solo en el primer nivel, 3; campos por nombre exacto, 2; campos que contengan la palabra en cualquier parte, 1; sin las tarjetas escritas como número, 1; JSON mal formado que lanza error, 3; texto sin campos, 4; sin `Bearer`, 1; encabezados sin firmas, 1; sin la lista de encabezados prohibidos, 1; tarjetas sin separadores, 4; configuración ignorada, 1. Con la búsqueda sin el tope de 19 dígitos, la prueba del cuerpo grande no termina.
- **Estado:** ✅. Subir a S3, en la fase de AWS.

### AV-13 · Arranque sin PostgreSQL: falla de forma ordenada (CA-12)
- **Problema:** una réplica que arrancaba sin PostgreSQL no tenía configuración: `/readyz` ya daba 503, pero cualquier llamada llegaba a YARP sin rutas (404) o a la salida sin claves (401), con errores que no decían la causa.
- **Decisión** (propuesta de `CAMBIOS-GATEWAY-8.md`, confirmada por Rubén): fallar de forma ordenada, **sin caché en disco**. Una caché guardaría los secretos de los ERP (`edge.dev_secret`) y los hashes de las claves en un archivo del contenedor. Se puede volver a pensar cuando los secretos estén en Secrets Manager.
- **Corrección:**
  - `EdgeState.Cargada` pasa a `true` con la primera recarga buena. `/readyz` usa esa marca en lugar de `version > 0`, así una base recién creada con versión 0 también cuenta.
  - `Pipeline/SinConfiguracion.cs`: mientras no hay configuración, todo responde `503` con `X-Fcc-Error: no_config`, `Retry-After: 5` y `{error, traceId}`, sin reenviar nada, en la entrada y en la salida. `/healthz` (200), `/readyz` (503 `no_config`) y `/edge/status` siguen respondiendo.
  - `/healthz` y `/readyz` se movieron a `MapSalud`, para probarlos tal cual.
  - El cargador espera como máximo 5 s para conectar a PostgreSQL (Npgsql espera 15 s por defecto), salvo que la cadena traiga su propio `Timeout`. Con eso, y el reintento cada 2 s, la réplica carga en menos de 10 s cuando la base vuelve.
  - Una réplica que ya tenía configuración sigue con ella si PostgreSQL se cae (CA-19), como antes.
  - **Nota:** en local, nginx no revisa `/readyz`, así que mientras `gateway-b` no tiene configuración, la mitad de las llamadas por el 8080 reciben 503. En AWS, el ALB revisa `/readyz` y no le manda tráfico.
- **Archivos:** `poc/src/Fcc.Gateway/Pipeline/SinConfiguracion.cs` (nuevo), `Edge/EdgeState.cs`, `Edge/EdgeConfigLoader.cs`, `Program.cs`, `poc/tests/Fcc.Gateway.Tests/SinConfiguracionTests.cs`, `poc/demo.ps1`.
- **Verificación:**
  - `SinConfiguracionTests.cs`, 15 casos: `/healthz` 200, `/readyz` 503 `no_config`, cinco llamadas distintas con 503 y `X-Fcc-Error` sin reenviar, `/edge/status` disponible, carga sin reiniciar, una recarga fallida con configuración no saca a la réplica, versión 0 cargada y el tiempo de conexión.
  - **Pruebas que fallan si se quita lo que comprueban:** sin el middleware fallan 6; `/healthz` cerrado, 1; sin `X-Fcc-Error`, 5; `/edge/status` cerrado, 1; `/healthz/...` abierto, 1; `Cargada` que nunca pasa a `true`, 3; `/readyz` por versión, 1; sin los 5 s, 2; pisando un `Timeout` que ya estaba, 2.
  - **Docker, aparte del stack de la demo:** la entrada y la salida arrancaron sin PostgreSQL: `/healthz` 200, `/readyz` 503 `no_config`, `/v1/ping` y `/salida/...` 503 con `X-Fcc-Error: no_config`, `/edge/status` 200. Al crear la base, las dos cargaron la configuración en **1,8 s** desde que la base aceptó conexiones, sin reiniciar.
  - **Demo:** sección nueva "Arranque sin PostgreSQL", con 4 verificaciones: se apaga `postgres`, se reinicia `gateway-b` y se comprueban `/healthz`, `/readyz` y una llamada, y al volver la base, que cargue en 10 s o menos. Son **66**. Falta correrla dos veces seguidas.
- **Estado:** ✅ La demo pasó dos veces seguidas con 66 de 66 (2026-12-21).

### AV-14 · OpenTelemetry, *span link* y Jaeger (COR-06)
- **Problema:** las trazas solo existían dentro de cada réplica: no se exportaban. Además, la entrada descartaba la traza que mandaba el cliente, y no quedaba forma de relacionarla con la nuestra.
- **Corrección:**
  - **Paquetes:** `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Instrumentation.AspNetCore`, `OpenTelemetry.Instrumentation.Http` y `OpenTelemetry.Exporter.OpenTelemetryProtocol`, versión 1.22.0, de nuget.org. `dotnet list package --vulnerable`: sin vulnerabilidades conocidas.
  - **`Pipeline/Trazas.cs`:** solo se activa si está `OTEL_EXPORTER_OTLP_ENDPOINT`. Sin esa variable no se registra nada de OpenTelemetry y el gateway funciona igual que antes. Exporta las llamadas que recibe, las que hace con `HttpClient` y las de YARP, con el servicio `fcc-gateway-ingress` o `fcc-gateway-egress`.
  - **Atributos:** `fcc.tenant_id`, `fcc.route_id` y `fcc.direction`, que ponen `EdgeMiddleware` (`in`) y `SalidaHandler` (`out`, con la conexión como `route_id`).
  - **Lo que nunca se exporta:** `FiltroDeAtributos` quita `url.query`, los encabezados, los cuerpos, cualquier valor con `?` o `verify_token` y la consulta del nombre del span. Se aplica en `EnrichWithHttpRequest` (y en los demás `Enrich`) y otra vez al terminar cada span. Las excepciones no se guardan en el span, porque su mensaje puede traer datos de la llamada.
  - **Decisión: la salida tampoco exporta la ruta.** Como en el registro (AV-09), `url.path` queda en `/salida/{conexion}` y `url.full` hacia el ERP, solo con el host, porque el mapa del negocio puede poner el documento de una persona en la ruta. El documento no lo pedía.
  - **Span link (COR-06):** `UseTrazaExterna`, en la entrada. Si llega un `traceparent` válido de afuera, la traza propia sigue siendo la raíz y el id externo queda como `ActivityLink`.
  - **Hallazgo:** las instrumentaciones de OpenTelemetry tienen su propio propagador. Con el que traen, la de ASP.NET Core volvía a leer el `traceparent` de afuera y lo ponía como padre (se saltaba `IgnoreInboundTracePropagator`), y la de `HttpClient` le escribía al ERP la traza de FCC. Se cambió por `SinPropagacion`, que no lee ni escribe nada: así solo decide .NET, como antes. Las pruebas lo detectaron.
  - **Jaeger:** servicio `jaeger` (`jaegertracing/jaeger:2.5.0`) en `docker-compose.yml`, con `profiles: ["trazas"]` y la interfaz en `127.0.0.1:16686`. OTLP (4317) queda solo dentro de la red de Docker. Los gateways reciben `OTEL_EXPORTER_OTLP_ENDPOINT` del `.env`, vacío por defecto; `.env.example` explica cómo activarlo.
- **Archivos:** `poc/src/Fcc.Gateway/Pipeline/Trazas.cs` (nuevo), `Pipeline/IgnoreInboundTracePropagator.cs`, `Pipeline/EdgeMiddleware.cs`, `Salida/SalidaHandler.cs`, `Program.cs`, `Fcc.Gateway.csproj`, `poc/docker-compose.yml`, `poc/.env.example`, `poc/tests/Fcc.Gateway.Tests/TrazasTests.cs`, `poc/tests/Fcc.Gateway.Tests/SalidaTests.cs`.
- **Verificación:**
  - `TrazasTests.cs`, 9 casos: con un `traceparent` de afuera, la Activity no tiene padre y tiene un link con ese id, también en el span exportado; sin `traceparent`, con uno inválido o con basura, no hay link; ningún atributo tiene `?`, `verify_token`, la clave ni la consulta, tampoco en el span de `HttpClient`; el filtro solo; el filtro de la salida; sin la variable no se registra OpenTelemetry. En `SalidaTests.cs`, un caso más: la salida continúa la traza de FCC, el span lleva los tres atributos `fcc.*`, no tiene la ruta, la consulta ni el documento, y el ERP recibe una traza nueva. `dotnet test`: **165 de 165**, tres corridas seguidas.
  - **Pruebas que fallan si se quita lo que comprueban:** sin el link fallan 2; sin `SinPropagacion`, 6; con un propagador que escribe, 6; el filtro sin `url.query`, 3; sin `verify_token`, 1; dejando la consulta en `url.full`, 3; activado sin la variable, 1; la salida sin atributos, 1; la salida sin quitar la ruta, 2. Quitando solo el procesador del final, los `Enrich` lo cubren y las pruebas pasan: es una segunda defensa.
  - **Docker, aparte del stack de la demo:** entrada, salida, echo y PostgreSQL en contenedores temporales, exportando por OTLP a un receptor local que guardaba lo que llegaba. Llegaron spans de `fcc-gateway-ingress` y `fcc-gateway-egress` con `fcc.tenant_id`, `fcc.route_id` (`api-v1`, `erp-echo`) y `fcc.direction`; el span de `/v1/ping` tenía el link al `traceparent` de afuera; la salida siguió la traza de FCC y el ERP recibió otra. En lo exportado no aparecieron `verify_token`, el documento, `token=abc`, las claves ni ninguna consulta. La salida exportó `/salida/erp-echo` y `http://echo:8080`, sin la ruta.
  - **Falta:** verlo en Jaeger. La imagen no se descargó en esta revisión: se baja la primera vez que corras `docker compose --profile trazas up -d`.
- **Estado:** ✅ Todo lo que pide la 3.4 está hecho y probado: la exportación solo con `OTEL_EXPORTER_OTLP_ENDPOINT`, los atributos `fcc.*` sin la consulta, los encabezados ni los cuerpos, el *span link*, el servicio `jaeger` con el perfil `trazas` y las pruebas. La exportación se comprobó con un receptor OTLP local. **Pendiente, opcional:** abrir la interfaz de Jaeger con el stack de la demo (`OTEL_EXPORTER_OTLP_ENDPOINT=http://jaeger:4317` en `.env`, `docker compose --profile trazas up -d` y http://localhost:16686). La 3.4 no lo pide; no se hizo porque hay que descargar la imagen de Jaeger.

### AV-15 · Contrato de `edge.*` para FCC (FCC-04)
- **Problema:** FCC tiene que llenar las tablas de `edge.*` desde su administración, y no había un documento que dijera cuáles, qué columnas son obligatorias ni qué pasa si un dato está mal.
- **Corrección:** `docs/contrato-edge-fcc.md`. Por cada tabla: qué es, quién la escribe (FCC u operación), columnas obligatorias, qué valida el gateway y qué pasa con un dato malo, y cómo rotar cada clave sin cortar el servicio (dos activas, se cambia el cliente, se retira la vieja).
  - **Propuesta de rol `fcc_edge_admin`:** puede escribir las tablas de cada negocio (`tenant_edge`, `channel_binding`, `api_key`, `inbound_connection`, `outbound_connection` y, en local, `dev_secret`). Nunca `traffic_log`, ni `route`, `cluster`, `plan_limit`, `service_credential` o `config_version`, que afectan a todos los negocios y son de operación. Para que el trigger de versión funcione con ese rol, `edge.bump_version()` pasa a `security definer`. No está aplicada: la decide Rubén con FCC.
  - **Hallazgos al revisar el código:**
    1. Un `settings` de `inbound_connection` que no es JSON válido hace fallar la recarga entera (el gateway se queda con la configuración anterior), en lugar de excluir solo esa conexión.
    2. Un `secret_ref` de `inbound_connection` que no existe se ignora sin avisar.
    3. Un plan sin filas en `plan_limit` no tiene límite.

    Están anotados en el documento; los dos primeros deberían excluir la conexión, como en la salida.
- **Archivos:** `docs/contrato-edge-fcc.md` (nuevo).
- **Verificación:** cada regla del documento se comprobó contra `init.sql`, `003-salida.sql`, `EdgeConfigLoader.cs`, `SalidaExtensions.Build`, `InboundVerifiers.cs` y `TenantRateLimiter.cs`.
- **Estado:** ✅ (documento). El código que llena las tablas es de FCC.

### AV-16 · `/readyz` revisa el JWKS (FCC-07)
- **Problema:** con `Jwt:Authority`, una réplica sin ninguna llave de la identidad de FCC respondía `/readyz` 200, pero no podía validar ningún token de la API (`503 jwks_unavailable` en cada llamada).
- **Corrección:**
  - `JwtVerifier.RevisarJwksAsync` pide los metadatos y el JWKS. Si salen bien, guarda cuántas llaves hay; si fallan y ya había llaves, se queda con ellas y marca `JwksStale`. Un JWKS sin llaves no cuenta.
  - `Security/JwksMonitor.cs`: la llama al arrancar y después cada `Jwt:JwksCheckSeconds` (60 por defecto); mientras no haya llaves o estén viejas, cada 5 s.
  - `/readyz`: con `Jwt:Authority` y sin ninguna llave, `503` con `status: jwks_unavailable`. Si ya tenía llaves y la identidad se cae, sigue en `200`.
  - `/edge/status`: `jwksKeys`, `jwksStale` y `jwksLastOkUtc` (`null` con la llave de desarrollo).
  - La validación de tokens no cambió: sigue con su caché y la recarga por rotación (AJ-03).
  - Con la llave de desarrollo (`Jwt:DevSigningKey`), como en la demo, no cambia nada.
- **Archivos:** `poc/src/Fcc.Gateway/Security/JwtVerifier.cs`, `Security/JwksMonitor.cs` (nuevo), `Pipeline/SinConfiguracion.cs`, `Program.cs`, `poc/tests/Fcc.Gateway.Tests/JwksReadyTests.cs`.
- **Verificación:**
  - `JwksReadyTests.cs`, 7 casos, con el servidor de identidad de `JwtRotationTests`: sin servidor da `503 jwks_unavailable`; antes de la primera revisión, también; con el servidor, `200`; si el servidor se cae después, sigue en `200`, `jwksStale` pasa a `true` y los tokens se siguen validando, y al volver pasa a `false`; un JWKS sin llaves no cuenta; con la llave de desarrollo no cambia nada; el monitor revisa solo y detecta la caída. `dotnet test`: **172 de 172**.
  - **Pruebas que fallan si se quita lo que comprueban:** `/readyz` sin revisar el JWKS, 3; sin mirar si usa JWKS, 1; `jwksStale` que nunca pasa a `true`, 2; borrar las llaves cuando la identidad se cae, 2; `jwksStale` que no se limpia, 1; un JWKS vacío que cuenta, 1; el monitor sin revisar, 1.
  - **Falta:** la prueba contra la identidad real, cuando FCC publique su JWKS. La demo usa la llave de desarrollo, así que no cambia.
- **Estado:** ✅. Falta la identidad real de FCC.

### AV-17 · OAuth2 y HMAC hacia el ERP
- **Problema:** la salida solo sabía poner una credencial fija (`api_key`, `bearer`, `basic`). Muchos ERP piden un token OAuth2 que vence, o una firma de cada llamada.
- **Corrección:**
  - **Migración `004-salida-oauth2-hmac.sql`:** agrega `oauth2_cc` y `hmac` al `check` de `auth_strategy`. Se puede correr más de una vez; `init.sh` la corre al crear la base.
  - **`oauth2_cc`** (client credentials), en `Salida/OAuth2Tokens.cs`:
    - `auth_settings`: `{"token_url", "client_id", "scope"}`, y `client_auth` (`basic` por defecto, como pide RFC 6749; `post` manda el secreto en el formulario). El `client_secret` va en `secret_ref`.
    - El token se guarda en memoria por conexión y se usa hasta 60 s antes de que venza (sin `expires_in`, 5 minutos). Si varias llamadas lo necesitan a la vez, se pide una sola vez. Si cambia la URL, el `client_id`, el `scope` o el secreto, se pide otro.
    - Si el ERP responde `401`, se pide un token nuevo y se reintenta **una** vez, aunque sea un `POST`: con `401` el ERP no hizo nada. No cuenta como reintento.
    - **`token_url` pasa por la misma revisión que el destino:** HTTPS (HTTP solo en un sistema de prueba), host en `allowed_hosts` e IP no interna, antes de llamar (`SalidaHandler.DestinoPermitido`, que ahora usa también `BuildTarget`), y al conectar, por `SsrfGuard`, con el mismo `HttpClient`. Si no se permite: `403 destination_blocked`, sin pedir el token.
    - **Código nuevo de `X-Fcc-Error`: `502 token_unavailable`**, si el servidor de tokens no responde, responde un error, o no da un `access_token` `bearer`. No marca el circuit breaker del ERP: el ERP no tiene la culpa.
  - **`hmac`:** `auth_settings` `{"header", "timestamp_header", "prefix"}` (por defecto `X-Signature`, `X-Timestamp` y sin prefijo). La firma es `hex(HMAC-SHA256(secreto, timestamp + "." + cuerpo))`, con el timestamp en segundos Unix: el mismo formato que la entrada acepta en `/hooks`. Si FCC manda esos encabezados, se quitan.
  - **Validación al cargar** (se excluye la conexión): `token_url` que no es `http(s)` o lleva usuario, `?` o `#`; `client_id` vacío; `client_auth` que no es `basic` ni `post`; encabezados que no son nombres válidos o son de FCC (`X-Fcc-*`), de la conexión (`Host`, `Content-Length`, `Content-Type`…) o de la traza; `timestamp_header` igual a `header`; `prefix` con espacios o más de 32 caracteres; una `auth_strategy` desconocida.
- **Archivos:** `poc/db/migraciones/004-salida-oauth2-hmac.sql` (nuevo), `poc/db/init.sh`, `poc/docker-compose.yml`, `poc/src/Fcc.Gateway/Salida/OAuth2Tokens.cs` (nuevo), `Salida/SalidaHandler.cs`, `Salida/SalidaExtensions.cs`, `Edge/EdgeModels.cs`, `poc/tests/Fcc.Gateway.Tests/SalidaAuthTests.cs` (nuevo), `SalidaTests.cs` (servidor de tokens falso en el escenario), `docs/contrato-edge-fcc.md`, `poc/README.md`.
- **Verificación:**
  - `SalidaAuthTests.cs`, 33 casos: el token se pide una vez y se reutiliza (y el ERP nunca ve el `client_secret`); `client_auth: post`; se renueva a 59 s de vencer y no a 61 (con un reloj de prueba); 8 llamadas a la vez piden un solo token; un `401` pide un token nuevo y reintenta una vez un `POST`, y el token nuevo queda guardado; si el `401` sigue, se reintenta una sola vez; con `bearer` fijo, un `401` no se reintenta; `token_url` hacia `127.0.0.1` en una conexión normal y hacia un host fuera de `allowed_hosts` dan `403` sin pedir el token ni llamar al ERP; un nombre que resuelve a loopback lo bloquea `SsrfGuard` al conectar; el servidor de tokens caído da `502 token_unavailable` y queda en el registro; seis respuestas malas del servidor de tokens dan `502 token_unavailable`; la firma HMAC coincide con la que calcula la prueba y el ERP la recibe con su timestamp, aunque FCC mande otra; la entrada acepta la firma de la salida; y 14 casos de validación al cargar. `dotnet test`: **205 de 205**.
  - **Pruebas que fallan si se quita lo que comprueban:** sin caché (la revisión con el candado), 1; sin el margen de 60 s, 1; sin candado, 14; sin renovar el token rechazado, 2; sin `scope`, 2; aceptar cualquier `token_type`, 1; sin el reintento por `401`, 2; reintento sin límite, 1; reintento también con `bearer`, 1; sin revisar `token_url`, 1; `token_unavailable` cambiado, 7; firma sin el timestamp, 2; sin el prefijo, 1; dejar la firma o el timestamp de FCC, 1 cada uno; sin validar `token_url`, 2; sin encabezados reservados, 2; estrategia desconocida, 1. Quitar solo la primera lectura del caché no hace fallar ninguna: es un atajo, la segunda lectura con el candado da el mismo resultado.
  - **Docker, aparte del stack de la demo:** PostgreSQL 17 con `init.sh` y claves falsas: la base nueva queda con el `check` nuevo; `004` se puede correr dos veces; sobre una base con el `check` anterior, `004` lo cambia; una fila `oauth2_cc` y una `hmac` se guardan y suben la versión; `magia` se rechaza.
  - **Falta:** probarlo contra un ERP real con OAuth2. La demo no cambia: `erp-echo` sigue con `api_key`.
- **Estado:** ✅. mTLS y Secrets Manager quedan para la fase de AWS.

---

### AV-18 · nginx vuelve a resolver las IP de los gateways
- **Problema:** la segunda corrida seguida de la demo falló en "Con una réplica apagada, 20 de 20 webhooks llegan por la otra" (20 errores, `502` en 0 ms). nginx (`lb`) averiguaba las IP de `gateway-a` y `gateway-b` una sola vez, al arrancar. La sección nueva "Arranque sin PostgreSQL" (AV-13) reinicia `gateway-b`, que puede quedar con otra IP; nginx seguía con la vieja. Con `gateway-a` arriba no se notaba (nginx salta a la que responde), pero al apagarlo no quedaba a dónde mandar. Comprobado: 10 llamadas por el 8080 quedaron en `edge.traffic_log` todas atendidas por `gateway-a`. Es lo mismo que obligaba a hacer `docker compose restart lb` después de cada `up -d --build`.
- **Corrección:** en `poc/nginx.conf`, `zone gateway 64k;` en el upstream y `resolve` en cada `server`. nginx vuelve a preguntar al DNS de Docker cada 5 s (`resolver 127.0.0.11 valid=5s`, que ya estaba). Es lo que hace el ALB en AWS: sigue a las réplicas aunque cambien de IP. nginx 1.27.5 lo trae desde la 1.27.3.
- **Archivos:** `poc/nginx.conf`.
- **Verificación:**
  - `nginx -t` correcto dentro de `lb`.
  - Después de reiniciar `lb`: 10 llamadas por el 8080, 5 a cada réplica.
  - Se intercambiaron las IP de `gateway-a` y `gateway-b` (se apagaron las dos y se arrancaron en orden inverso). Un minuto después, con `gateway-a` apagado, **20 de 20** llamadas llegaron por `gateway-b`; antes del cambio daban 20 errores.
  - **Ojo:** nginx no sigue el cambio al instante. En una prueba hecha a los pocos segundos de cambiar las IP todavía mandaba a la vieja; a los 25 s ya repartía bien. En la demo pasa más de un minuto entre el reinicio de `gateway-b` y la prueba de la réplica apagada de la corrida siguiente.
  - Las pruebas dejaron filas `401` en `edge.traffic_log` con rutas `/v1/diagnostico-*` y `/v1/diag-*`; se borran solas con la partición en 7 días.
- **Estado:** ✅ La demo pasó dos veces seguidas con 66 de 66 (2026-12-21). Desde ahora `docker compose restart lb` ya no hace falta después de `up -d --build`.

## Tareas de `CAMBIOS-GATEWAY-9.md`

### AV-19 · El JWT de FCC: `empresa_id` y `sub`
- **Problema:** el token de FCC trae la empresa en el claim `empresa_id` (un GUID) y al agente en `sub`, sin `client_id`. El gateway leía fijos `tenant_id` y `client_id`: con el token de FCC daba `401 missing_tenant`, y aunque pasara, la credencial quedaba `jwt:sin-client-id` y el registro de tráfico no decía qué agente llamó. Era la tarea 3.5 de `CAMBIOS-GATEWAY-8.md`, que esperaba a FCC; la respuesta vino en `CAMBIOS-GATEWAY-9.md`.
- **Corrección:**
  - `Jwt:TenantClaim` (por defecto `tenant_id`): nombre del claim con la empresa. El valor tiene que ser texto con un GUID; si no, sigue siendo `401 missing_tenant`.
  - `Jwt:CredentialClaims` (por defecto `client_id`): lista separada por comas; se usa el primer claim que tenga un valor usable. Para FCC, `client_id,sub`: la credencial queda `jwt:<id del agente>`.
  - **No pedido, por seguridad:** como la credencial va al encabezado `X-Fcc-Credential-Id` y a `edge.traffic_log`, un claim vacío, de más de 128 caracteres o con caracteres que no son ASCII visibles (espacios, saltos de línea, tildes) se salta y se prueba el siguiente; si no queda ninguno, `jwt:sin-client-id`, como antes.
  - `docker-compose.yml`: `Jwt__Issuer`, `Jwt__Audience`, `Jwt__TenantClaim` y `Jwt__CredentialClaims` se toman de `JWT_ISSUER`, `JWT_AUDIENCE`, `JWT_TENANT_CLAIM` y `JWT_CREDENTIAL_CLAIMS` del `.env`, con los valores de siempre por defecto (`fcc-dev`, `fcc-api`, `tenant_id`, `client_id`). Sin nada en el `.env` no cambia nada. Antes estaban fijos en el compose y no se podían cambiar desde el `.env`.
  - `db/locales/fcc-local.sql` y `.env.example`: comentario con lo que hay que poner para FCC (`fcc-api`, `fcc-consola`, `empresa_id`, `client_id,sub` y la llave de FCC copiada a mano al `.env`). La llave no está en el repositorio.
- **Hay que tener en cuenta:**
  - **El token del superadmin de FCC no lleva `empresa_id`:** da `401 missing_tenant`. Está bien: el superadmin no usa la API de un negocio.
  - **Las rutas de `fcc-local.sql` no lo usan:** `fcc-api` y `fcc-hubs` van con `auth_mode = 'none'` y FCC valida su propio token. No conviene pasarlas a `jwt`: el inicio de sesión no lleva token, el superadmin no lleva empresa y SignalR manda el token en la URL (`access_token`), que el gateway no lee. La configuración sirve para rutas `jwt`.
  - **La configuración de FCC y la de la demo no van juntas:** con `JWT_ISSUER=fcc-api` y las demás, los tokens de `demo.ps1` (`fcc-dev`, `fcc-api`, `tenant_id`) dejan de valer y la demo falla en la parte de JWT.
  - **La llave de FCC tiene que medir 32 bytes o más:** si es más corta, el gateway no arranca (`Jwt:DevSigningKey debe tener al menos 32 bytes`).
- **Archivos:** `poc/src/Fcc.Gateway/Security/JwtVerifier.cs`, `poc/tests/Fcc.Gateway.Tests/JwtTests.cs`, `poc/docker-compose.yml`, `poc/.env.example`, `poc/db/locales/fcc-local.sql`.
- **Verificación:**
  - `JwtTests.cs`, 15 casos nuevos: con `empresa_id` pasa con esa empresa; con `TenantClaim=empresa_id`, un token con solo `tenant_id` y un `empresa_id` que no es GUID (3 valores) dan `missing_tenant`; sin configurar nada sigue leyendo `tenant_id` y `client_id`, y no toma `empresa_id` por su cuenta; con `client_id,sub`, sin `client_id` la credencial es el `sub` y con los dos gana `client_id` (también con espacios en la lista); el token de superadmin da `missing_tenant`; sin ninguno de los claims queda `jwt:sin-client-id`; un `client_id` vacío, con espacio, con salto de línea o con tildes se salta; 128 caracteres se aceptan y 129 no. `dotnet test`: **220 de 220**.
  - **Pruebas que fallan si se quita lo que comprueban:** ignorar `TenantClaim`, 10; ignorar `CredentialClaims`, 6; recorrer la lista al revés, 2; no exigir GUID, 3; no revisar los caracteres, 3; sin límite de largo, 1; aceptar vacío, 1; otro valor por defecto, 2; no recortar espacios en la lista, 1; límite en 129, 1.
  - `docker compose config` con `.env.example`: los tres gateways quedan con `fcc-dev`, `fcc-api`, `tenant_id` y `client_id`; con las cuatro variables de FCC agregadas, toman `fcc-api`, `fcc-consola`, `empresa_id` y `client_id,sub`.
  - **Demo:** con la configuración por defecto pasó dos veces seguidas, 66 de 66 (2026-12-21).
  - **Falta:** probar con un token real de FCC (opcional; no lo pide `CAMBIOS-GATEWAY-9.md`).
- **Para producción, decisión pendiente de Rubén con FCC (no se programa):** FCC firma con HS256. Para validar esos tokens, el gateway tiene que tener la llave de FCC, y con ella podría fabricar tokens válidos de cualquier empresa. La propuesta es que FCC firme con RS256 o ES256 y publique su JWKS; el gateway usaría `Jwt__Authority` y solo tendría las llaves públicas. Eso ya está hecho y probado (FCC-07, AV-16).
- **Estado:** ✅ La demo pasó dos veces seguidas con 66 de 66 sin cambiar la configuración (2026-12-21).

## Revisión propia de la entrada y la salida

### AV-20 · Siete fallos encontrados al revisar los dos gateways
- **Origen:** no lo pide ningún documento `CAMBIOS-GATEWAY`. El 2026-12-22 se revisaron la entrada y la salida contra SPEC-008 y ADR-021, con un gateway y un PostgreSQL aparte del stack de la demo.
- **Problema, causa y corrección:**

| # | Qué fallaba | Corrección |
|---|---|---|
| 1 | Un solo `edge.inbound_connection.settings` mal escrito (p. ej. `{"toleranceSeconds":"300"}`) hacía fallar la recarga **de todos los negocios**, en la entrada y en la salida; una réplica que reiniciara así quedaba en `503 no_config` | `Edge/ConexionesEntrada.cs` valida cada fila por separado. La mala se excluye sola, aparece en `excluded` y da `404 unknown_connection` |
| 2 | Un `expires_in` como texto (`"3599"`) en la respuesta de OAuth2 terminaba en 500 sin `X-Fcc-Error` | Se acepta como número o como texto. Si no se entiende, 300 s |
| 3 | Un encabezado del ERP o de FCC con una tilde terminaba en 500: Kestrel solo acepta ASCII por defecto | Los encabezados de respuesta salen con los mismos bytes con que llegaron (Latin-1) |
| 4 | El límite por IP alto, el de Meta, solo cubría `/webhooks/meta`. `/webhooks/whatsapp`, la ruta de `fcc-local.sql`, usaba el general (6 000/min) | Cubre todo `/webhooks` (`RateLimiting/LimitePorIp.cs`) |
| 5 | Un error interno respondía 500 pero quedaba en `edge.traffic_log` como **200** y sin error | Se registra el código real. En la salida, además, FCC recibe `X-Fcc-Error: internal_error`. Si quien llama corta antes de la respuesta, queda `499 client_closed` |
| 6 | Otros 500: `plan_limit.window_seconds = 0` (dividía entre cero, también en los webhooks de Meta), `"header": null` en `/hooks`, y un cuerpo de más de 1 MiB enviado por partes (*chunked*) | La fila de `plan_limit` y la conexión se excluyen con su aviso; el cuerpo da `413 body_too_large` |
| 7 | Si fallaba la conexión con el ERP (DNS, certificado, apagado) o el token, el registro no decía por qué | Un aviso por llamada fallida con el negocio, la conexión, el host y la causa. Nunca la ruta, la consulta, los secretos ni lo que respondió el ERP |

- **Cambios de comportamiento a tener en cuenta:**
  - Una conexión `hmac` sin ninguno de sus secretos ahora se excluye y da `404 unknown_connection`. Si le falta uno de dos, sigue funcionando.
  - Un plan con un límite inválido queda **sin ese límite** hasta que se corrija, igual que un plan sin fila. Se ve en `excluded`.
  - Códigos nuevos: `internal_error` (500), `client_closed` (499, solo en el registro) y `bad_request` (petición HTTP mal formada).
- **Archivos:** nuevos `Edge/ConexionesEntrada.cs`, `Pipeline/Errores.cs` y `RateLimiting/LimitePorIp.cs`; cambiados `Edge/EdgeConfigLoader.cs`, `Pipeline/EdgeMiddleware.cs`, `Program.cs`, `Salida/SalidaHandler.cs`, `Salida/OAuth2Tokens.cs` y `Salida/SalidaExtensions.cs` (en `poc/src/Fcc.Gateway/`). Pruebas: `EntradaTests.cs`, `ConexionesEntradaTests.cs` y `SalidaFallosTests.cs`. Sin migraciones ni variables nuevas.
- **Verificación:**
  - 44 casos nuevos. `EntradaTests.cs` es la primera prueba automática que pasa por la entrada completa (límite por IP, YARP y `EdgeMiddleware`) hacia un FCC falso. `dotnet test`: **264 de 264**.
  - **Pruebas que fallan si se quita lo que comprueban:** se metieron 14 errores a propósito en copias del proyecto y las pruebas detectaron los 14.
  - **PostgreSQL aparte:** con dos `settings` malos, un límite con ventana de 0 y un negocio nuevo, los dos gateways recargaron bien (`lastReload.ok: true`), excluyeron las filas malas con su motivo y atendieron al negocio nuevo; una réplica que arrancó con esos datos dio `/readyz` 200. Al corregirlos, `excluded` quedó vacío. Un ERP con un host que no existe dejó en el registro `NameResolutionError: Host desconocido`.
  - **Demo:** pasó dos veces seguidas, 66 de 66 (2026-12-22).
- **Estado:** ✅ La demo pasó dos veces seguidas con 66 de 66 (2026-12-22).

### AV-21 · Webhooks de Meta de hasta 3 MiB
- **Problema:** Meta avisa que un envío de WhatsApp puede pesar [hasta 3 MB](https://developers.facebook.com/documentation/business-messaging/whatsapp/webhooks/overview), y la entrada rechazaba los de más de 1 MiB con `413`. Meta reintenta el mismo envío durante 7 días como máximo y luego lo descarta: esos mensajes se perdían.
- **Causa:** SPEC-008 fijaba 1 MiB para todo. Había dos límites: el del gateway y el de nginx, que sin configurar corta en 1 MB antes de llegar al gateway.
- **Corrección:** 3 MiB solo para los webhooks de Meta, en los dos sitios. `/hooks` sigue en 1 MiB en el gateway, y en nginx todo lo que no es `/webhooks/` sigue en 1 MB. SPEC-008 (RF-03, pruebas y riesgos) quedó igual que el código.
- **A tener en cuenta:**
  - Los dos límites se cambian juntos: `MaxMetaBodyBytes` en `EdgeMiddleware.cs` y `client_max_body_size` en `nginx.conf`.
  - FCC también debe aceptar 3 MiB en su webhook, y en AWS el WAF no debe bloquear esos cuerpos por tamaño.
  - El cuerpo se lee en memoria antes de comprobar la firma. Con 3 MiB, un pico ocupa hasta el triple: hay que medirlo en las pruebas de carga.
- **Archivos:** `poc/src/Fcc.Gateway/Pipeline/EdgeMiddleware.cs`, `poc/nginx.conf`, `poc/tests/Fcc.Gateway.Tests/EntradaTests.cs` y `docs/specs/SPEC-008-gateway-entrada.md`. Sin migraciones ni variables nuevas.
- **Verificación:**
  - `dotnet test`: **268 de 268**. Un envío de Meta de 3 MiB llega completo a FCC y uno de un byte más da `413`, de una vez o por partes. En `/hooks`, 1 MiB pasa y un byte más da `413`.
  - Con `nginx.conf` en un contenedor aparte: `/webhooks/meta` y `/webhooks/whatsapp` pasan con 3 MiB y dan `413` con un byte más; `/hooks` y `/v1` dan `413` por encima de 1 MiB; `/edge` sigue en 404 y los encabezados siguen llegando.
  - **Demo:** pasó dos veces seguidas, 66 de 66 (2026-12-22). No envía un cuerpo de 3 MiB: eso lo cubren las pruebas de arriba.
- **Estado:** ✅ La demo pasó dos veces seguidas con 66 de 66 (2026-12-22).

## Avance 10: `CAMBIOS-GATEWAY-10.md`
El documento pide numerar estas entradas AV-21 y AV-22, pero AV-21 ya era el límite de 3 MiB: quedaron como AV-22 y AV-23.

### AV-22 · Rol `fcc_edge_admin`: FCC guarda credenciales sin poder leerlas
- **Problema:** cada negocio va a conectar sus sistemas desde una pantalla de FCC, y no había forma de que FCC guardara la clave.
- **Corrección:** `005-fcc-edge-admin.sql`, con el SQL del documento. FCC escribe negocios, números y conexiones, guarda la credencial con `edge.guardar_credencial_salida` y la borra con `edge.borrar_conexion_salida`. Si cambia el destino o la autenticación, la credencial se desconecta.
- **Ajustes al documento, encontrados al probarlo:**
  1. **La clave podía quedar en el registro de PostgreSQL** con la configuración por defecto: si la función falla y la clave va escrita en el SQL, `log_min_error_statement` guarda la sentencia completa. El rol la tiene en `panic`, y FCC no puede cambiarlo. El contrato pide mandarla siempre como parámetro.
  2. **La migración se corre con `-f` dentro del contenedor.** Con `Get-Content |`, como las anteriores, Windows PowerShell 5.1 dañaba las tildes de los mensajes y la base ya creada no quedaba igual que una nueva.
  3. **La demo se conecta por la red de Docker** (`-h postgres`): desde dentro del contenedor PostgreSQL no pide la contraseña y no se probaría.
- **A tener en cuenta:** `docker compose` no arranca sin `FCC_EDGE_ADMIN_PASSWORD` en el `.env`; la agrega `crear-env.ps1`. Lo que debe saber FCC está en `docs/contrato-edge-fcc.md`.
- **Archivos:** `poc/db/migraciones/005-fcc-edge-admin.sql`, `poc/db/init.sh`, `poc/docker-compose.yml`, `poc/.env.example`, `poc/crear-env.ps1`, `poc/demo.ps1`, `poc/src/Fcc.EchoBackend/Program.cs` (devuelve el hash de `Authorization`), `poc/README.md` y `docs/contrato-edge-fcc.md`.
- **Verificación:** en una copia aislada del stack, con una base creada con `e9561e4`:
  - La migración corre dos veces, conserva los datos, y el esquema (`pg_dump -s`) es idéntico al de una base nueva.
  - La demo pasó dos veces seguidas, **73 de 73**, con 7 comprobaciones nuevas.
  - Como `fcc_edge_admin`, da `permission denied` leer o escribir `dev_secret`, cambiar `secret_ref` o `es_sistema_prueba`, borrar directo y tocar las tablas del operador. Con una contraseña incorrecta no entra.
  - Ninguna clave en los registros de PostgreSQL ni de los gateways, tampoco cuando la función falla.
- **Estado:** ✅ La demo pasó dos veces seguidas en el stack con 73 de 73 (2026-12-22).

### AV-23 · `409 invalid_connection`: conexión mal configurada
- **Problema:** una conexión sin credencial daba `404 unknown_connection`, como si no existiera. Con AV-22 pasaría cada vez que alguien cambie el destino.
- **Corrección:** si la conexión está activa pero mal configurada, `409` con `X-Fcc-Error: invalid_connection`, sin el motivo. Las que no existen, las desactivadas y las de otro negocio siguen en `404`.
- **Ajustes al documento:**
  1. **La lista va dentro de `EdgeData`** (`OutboundInvalidas`), no en `state.Excluded`: los dos se cambian por separado, y una llamada en plena recarga podía ver una lista de otra versión.
  2. **Una credencial que no se puede enviar también da `409`.** Una clave pegada con un salto de línea daba `500 internal_error`, y una con tilde, `502 upstream_unreachable`, como si el ERP estuviera caído.
- **Archivos:** `Edge/EdgeModels.cs`, `Edge/EdgeConfigLoader.cs`, `Salida/SalidaHandler.cs` y `Salida/SalidaExtensions.cs` (en `poc/src/Fcc.Gateway/`). Pruebas: `SalidaConexionInvalidaTests.cs`.
- **Verificación:** 17 casos nuevos; `dotnet test`: **285 de 285**. Se metieron 4 errores a propósito en copias y las pruebas detectaron los 4. Con PostgreSQL y el gateway corriendo, una clave con salto de línea dio `409` y su motivo salió en `/edge/status`, sin la clave.
- **Estado:** ✅ La demo pasó dos veces seguidas en el stack con 73 de 73 (2026-12-22).

### AV-24 · Cola de entrada: guardar antes de responder a Meta (etapa 1)
- **Problema:** con FCC caído o lento, el gateway da `503` a Meta y el mensaje llega tarde, cuando Meta reintenta.
- **Corrección:** con `Cola__Activa=true`, el webhook ya verificado se guarda en RabbitMQ y Meta recibe `200` solo cuando RabbitMQ confirma. Si no, `503 queue_unavailable`. **Nace apagada**, y así el gateway hace lo mismo que antes.
- **Ajustes al documento:**
  1. **Los estados de entrega también se reparten por cliente** (`recipient_id`). Traen al cliente: solo con el número del negocio, todos caerían en una misma cola.
  2. **El límite, el rechazo y el destino de fallidos van en una política**, no en los argumentos de la cola. Los argumentos no se pueden cambiar sin borrar la cola y sus mensajes.
  3. **Las definiciones se escriben al arrancar** (`cola/iniciar.sh`), con las claves del `.env`: un archivo fijo las dejaría en el repositorio. Con definiciones, RabbitMQ no crea `guest`.
  4. **RabbitMQ deja de aceptar mensajes con menos de 2 GB libres.** De fábrica son 50 MB.
- **A tener en cuenta:**
  - **Quien puede leer una cola también puede vaciarla:** RabbitMQ no separa esos permisos, así que `fcc_gateway_entrega` puede hacerlo.
  - Con un solo consumidor por cola, la consola de RabbitMQ no puede leer mensajes de las colas de entrada.
  - Tras un `503` por tiempo vencido, el mensaje puede haber quedado guardado y llegar otra vez con el reintento. FCC descarta los repetidos.
- **Archivos:** `poc/src/Fcc.Gateway/Cola/` (nuevo), `Pipeline/EdgeMiddleware.cs`, `Program.cs`, `Fcc.Gateway.csproj` (`RabbitMQ.Client` 7.3.1), `poc/cola/` (nuevo), `poc/docker-compose.yml`, `poc/.env.example`, `poc/README.md` y `.gitattributes` (`rabbitmq.conf` siempre con LF: con finales de Windows, RabbitMQ no arrancó). Pruebas: `ColaEntradaTests.cs`; en `EntradaTests.cs` el escenario pasó a una clase base.
- **Verificación:** 21 casos nuevos; `dotnet test`: **306 de 306**. En copias aisladas del stack:
  - **Cola apagada:** la demo pasó una vez, **73 de 73**.
  - **Contenido:** el cuerpo llega idéntico byte por byte, y 30 mensajes de un cliente quedaron en orden.
  - **RabbitMQ apagado, congelado o sin disco:** `503` (inmediato si está apagado, 2 segundos en los otros). `/v1` siguió bien, el gateway arrancó sin RabbitMQ y se reconectó solo.
  - **Corte:** tras matar RabbitMQ con 467 mensajes guardados, siguieron los 467.
  - **Cola llena:** `503` sin borrar los guardados, y las demás colas siguieron aceptando.
  - **Permisos:** quien publica no puede leer, crear ni borrar colas; el del worker no puede publicar en la entrada; `guest` no entra.
  - Ni claves, ni teléfonos, ni textos de prueba en los registros de los gateways y de RabbitMQ.
- **Decisiones de Rubén (2026-12-22):** confirmó que guardar antes del `200` pasa de la ingesta al gateway, y que los mensajes fallidos no se borran. Quedaron en la ADR-021 (D2 y D6) y en la SPEC-008 (RF-03 y pruebas de caos). La ADR-021 sigue como propuesta.
- **Estado:** ✅ La demo pasó dos veces seguidas en el stack con la cola apagada: 73 de 73 (2026-12-22).

### AV-25 · Worker que entrega a FCC desde la cola (etapa 2)
- **Problema:** con AV-24 los mensajes quedaban guardados, pero nada los entregaba.
- **Corrección:** rol `delivery`, contenedor `gateway-entrega` (perfil `cola`). Toma un mensaje a la vez por cola, lo entrega con la misma ruta, cuerpo y encabezados, y confirma a RabbitMQ solo después del `2xx`. No usa PostgreSQL ni Redis, y solo publica salud y estado. La tabla de respuestas está en el README.
- **Cambios al documento, aceptados el 2026-12-22:**
  1. **Tiempo vencido, `502` y `504` también consultan `/health`.** Repetidos sin límite, un mensaje que siempre tarda habría frenado para siempre a 1 de cada 8 clientes.
  2. **Con 5 mensajes seguidos a fallidos, la entrega se detiene** y prueba con uno por minuto. Con un secreto de Meta equivocado, FCC daría `401` a todos y todos irían a fallidos. El acuerdo era para los `4xx`; cuenta cualquier fallido, porque FCC lento para todos tendría el mismo efecto.
- **A tener en cuenta:** detenida, el mensaje de cada prueba va a fallidos si FCC lo rechaza. Si se quedara esperando y fuera él el malo, la entrega no se reanudaría nunca.
- **Archivos:** `poc/src/Fcc.Gateway/Entrega/` (nuevo), `Edge/EdgeState.cs`, `Program.cs`, `poc/docker-compose.yml` y `poc/src/Fcc.EchoBackend/Program.cs` (`/health` y `/_prueba`). Pruebas: `EntregaTests.cs`.
- **Verificación:** 33 casos nuevos; `dotnet test`: **339 de 339**. Con RabbitMQ real, en copias aisladas, las pruebas del documento:
  - **5 y 11, FCC apagado o con su base caída:** llegaron todos, en orden por cliente, y ninguno fue a fallidos. Se probó también devolver los mensajes a su cola: conservan el orden.
  - **7, RabbitMQ reiniciado y recreado:** llegaron los 50 pendientes.
  - **8, worker muerto a media entrega:** se entregó de nuevo. Detenido con orden, terminó la entrega y no la repitió.
  - **9, dos workers:** 40 mensajes sin repetidos, y al caer uno siguió el otro.
  - **10, mensaje malo:** a fallidos en 51 segundos, y el siguiente de su cola avanzó.
  - **12, 22 reconexiones:** RabbitMQ pasó el mensaje a fallidos por su límite de entregas; no se perdió.
  - **15:** ni textos, ni teléfonos, ni firmas, ni claves en los registros.
- **Estado:** ✅ La demo pasó dos veces seguidas en el stack con la cola apagada: 73 de 73 (2026-12-23).

### AV-26 · Mensajes fallidos, reenvío, estado y medición (etapas 3 y 4)
- **Corrección:** el mensaje que FCC no acepta se guarda en `fcc.entrada.fallidos` con su motivo, código e intentos, y después se quita de su cola. `reenviar-fallidos.ps1` los muestra sin el contenido y, con confirmación, los devuelve a su cola. El estado y las alertas están en el README.
- **Ajuste al documento:** **fallidos va sin límite de entregas.** Con el de fábrica (20) y sin otro destino, RabbitMQ podía borrar mensajes solo por revisarlos muchas veces. Se revisó 25 veces y el mensaje siguió ahí.
- **Demo:** funciona con la cola apagada y encendida: si Meta recibe `queued`, le pregunta a `echo` qué recibió. Se corrigió además un fallo ocasional anterior a la cola: si el minuto cambiaba en medio de la prueba del límite por minuto, fallaba.
- **Medición** (`cola/medir.cs`, una sola máquina con Docker Desktop, 2 réplicas; 50 envíos por segundo):

  | FCC (`echo`) | Respuesta a Meta p50 / p99 | Entregados |
  |---|---|---|
  | Responde al instante, 60 s | 12 / 30 ms | 50 por segundo, sin acumular |
  | Tarda 500 ms, 15 s | 10 / 15 ms | 15,5 por segundo: la cola crece |
  | Tarda 2 s, 15 s | 10 / 15 ms | 3,7 por segundo: la cola crece |
  | Caído 60 s | 10 / 16 ms | Los 3 000 llegaron 50 s después de que FCC volvió; 48 s fueron la espera hasta el siguiente intento |

  La meta de la SPEC-008 es 250 ms. Memoria por réplica de entrada, de 67 a 74 MiB; el worker, 46 MiB; RabbitMQ, hasta 169 MiB.
- **Lo que muestra:** la respuesta a Meta no depende de FCC, pero la velocidad de entrega sí. Para sostener 50 por segundo, FCC tiene que responder en 160 ms o menos.
- **Archivos:** `Entrega/Reenvio.cs`, `poc/reenviar-fallidos.ps1`, `poc/cola/medir.cs`, `poc/cola/iniciar.sh`, `poc/demo.ps1`, README, contrato, guía, ADR-021 y SPEC-008.
- **Estado:** ✅ La demo pasó dos veces seguidas en el stack con la cola apagada: 73 de 73 (2026-12-23).

## Avance 13: `CAMBIOS-GATEWAY-13.md`

### AV-27 · No repetir un pedido o un ticket
- **Problema:** la salida repetía toda llamada con `Idempotency-Key`, también si el sistema del negocio no contestó a tiempo. Muchos sistemas ignoran esa clave: si uno tardaba más que el límite, quedaban dos tickets o dos pedidos.
- **Corrección:** dato nuevo por conexión, `reconoce_idempotencia`, en `false` por defecto (migración `006`). Con `false`, un POST, PUT, PATCH o DELETE solo se repite si no se pudo abrir la conexión. La tabla completa está en el contrato. La clave se sigue mandando al sistema.
- **Ajustes al documento:**
  1. **DELETE sin cuerpo.** .NET lo repite por su cuenta si el sistema corta la conexión sin responder: una llamada llegaba 4 veces. Ahora va con un cuerpo vacío (`Content-Length: 0`) y llega una.
  2. **Si FCC cambia `base_url`, `reconoce_idempotencia` vuelve a `false`:** el sistema nuevo quizá no reconoce la clave. Va en un trigger aparte, para que volver a correr la `005` no lo quite.
  3. **Un tiempo agotado al conectar no se repite.** .NET da el mismo error que cuando el sistema recibió la llamada y tardó.
- **A tener en cuenta:**
  - **La migración va antes de levantar la versión nueva:** sin la columna, `gateway-out` no puede leer su configuración.
  - **Un GET que se corta sin respuesta** también lo repite .NET, además del gateway. No crea nada y queda como estaba.
  - **`upstream_unreachable` no distingue** «no se pudo conectar» de «se cortó a la mitad». El contrato pide a FCC no repetir sin revisar. Distinguirlos necesita un código nuevo: lo decide Rubén.
- **Archivos:** `poc/db/migraciones/006-reconoce-idempotencia.sql` (nuevo), `poc/db/init.sh`, `poc/docker-compose.yml`, `Salida/SalidaHandler.cs`, `Edge/EdgeModels.cs`, `Edge/EdgeConfigLoader.cs`, `poc/demo.ps1`, README, contrato, guía y ADR-021. Pruebas: `SalidaTests.cs`.
- **Verificación:** 23 casos nuevos; `dotnet test`: **362 de 362**. Se metieron 4 errores a propósito en una copia y las pruebas los detectaron. En copias aisladas del stack:
  - **La demo pasó dos veces seguidas, 75 de 75**, con 2 comprobaciones nuevas.
  - **La migración corrió dos veces** sobre una base creada con `733ff04`; conservó los datos y el esquema quedó idéntico al de una base nueva.
  - **Con los reintentos reales:** ante un `503`, un POST con clave volvió en 20 ms con `false` (sin repetir) y en 742 ms con `true`. Con el puerto cerrado se repitió en los dos casos.
- **Estado:** ✅ La demo pasó dos veces seguidas en el stack: 75 de 75 (2026-12-23).

### AV-28 · nginx tardaba hasta 30 segundos en ver las IP nuevas
- **Problema:** al correr la demo justo después de `docker compose up -d --build`, `/webhooks/meta` daba `404`. nginx mandaba los webhooks a `gateway-out`.
- **Causa:** mientras se recrean los gateways, el DNS de Docker falla un momento. nginx sigue entonces con las IP viejas y vuelve a preguntar a los 30 segundos (`resolver_timeout` de fábrica), no a los 5 de AV-18. Docker reparte de nuevo las IP, y una vieja podía ser ya la de `gateway-out`, que no atiende webhooks. No tiene relación con AV-27.
- **Corrección:** `resolver_timeout 2s`. nginx responde `404` a `/salida`, para que la salida no quede expuesta por el balanceador ni un momento. La demo espera a que el balanceador llegue a la entrada antes de empezar.
- **Archivos:** `poc/nginx.conf` y `poc/demo.ps1`.
- **Verificación:** se reprodujo con las IP cambiadas a propósito: con la configuración anterior, `404` durante 25 segundos; con la nueva, hasta 3 segundos. En una copia aislada, la demo pasó 75 de 75 recién recreados los gateways.
- **Estado:** ✅ La demo pasó dos veces seguidas en el stack: 75 de 75 (2026-12-23).

## Avance 14: `CAMBIOS-GATEWAY-14.md`

### AV-07 · Mensaje de punta a punta con FCC
- **Quién y con qué:** se probó en la máquina de Rubén, con el gateway en `d0f90b3` y FCC en `d5d26fd`. Rubén quitó la pausa del 2026-12-22. Los resultados son los de `CAMBIOS-GATEWAY-14.md`; no se repitieron aquí.
- **Resultado:**

  | Paso | Resultado |
  |---|---|
  | `fcc-local.sql` cargado | 6 rutas, 0 excluidos |
  | Consola de FCC por el 8080 | Bien, repartida entre las dos réplicas |
  | El cliente escribe desde el simulador | Llega por el gateway, el bot atiende y el chat aparece en la bandeja sin recargar |
  | El agente responde | Le llega al cliente |
  | Consola abierta más de 5 minutos | El mensaje siguiente llega sin recargar: SignalR sigue conectado |
  | Registro de tráfico | `/webhooks/whatsapp`, `/api` y `/hubs` responden bien |
  | Empresa suspendida | El gateway reenvía el mensaje, y FCC abre el chat como a cualquiera: pendiente de FCC |
  | Buscar un cliente por la salida | Encuentra uno y dice que no existe el otro; queda con `direction = out` |

- **A tener en cuenta:**
  - **`d0f90b3` es anterior a AV-24.** La cola de entrada y los cambios de AV-27 y AV-28 no se han probado con FCC real.
  - No se revisó el encabezado `X-Fcc-Tenant-Status` que llegó a FCC, solo el resultado.
  - La consola se abrió en su propio puerto: el gateway no sirve sus archivos.
  - El indicador «Servidor con problemas» sale porque `/health` no llega a FCC. Lo resolverá FCC con una dirección bajo `/api`.
- **Estado:** ✅

### AV-29 · `/webhooks/meta` llega a FCC en local
- **Problema:** con `fcc-local.sql` cargado, `/webhooks/meta` seguía en `echo`: un mensaje de Messenger o Instagram no llegaba a FCC. Además, `crear-env.ps1` inventa `META_APP_SECRET`; si no es igual a `WhatsApp:AppSecret` de FCC, el gateway rechaza todos los mensajes con `401 invalid_signature`.
- **Corrección:** `fcc-local.sql` apunta `meta-webhook` al grupo `fcc` y dice cómo regresarla para `demo.ps1`. La regla de la clave está en ese archivo, en `.env.example` y en el README. El código del gateway no cambió.
- **Ajuste al documento:** la instrucción para quitar las rutas de FCC borraba todas las del grupo `fcc`, y ahora se habría llevado también `/webhooks/meta`. Primero se regresa a `ingest` y después se borran las demás. Si alguien ya la borró, cargar el archivo la repone.
- **Archivos:** `poc/db/locales/fcc-local.sql`, `poc/.env.example`, README y ADR-021. Pruebas: `MetaTests.cs`.
- **Verificación:** 5 casos nuevos de Messenger e Instagram; `dotnet test`: **367 de 367**. En una copia aislada del stack, con un segundo `echo` en el lugar de FCC:
  - **Página y cuenta registradas:** los avisos de Messenger e Instagram llegaron a FCC con la empresa correcta. Antes de cargar el archivo llegaban a `echo`.
  - **Página sin registrar:** `200`, no llega a FCC y queda como `orphan_channel`. **Con otra clave de firma:** `401 invalid_signature`.
  - **De regreso a `ingest`:** la demo pasó dos veces seguidas, 75 de 75, con las demás rutas de FCC cargadas.
  - **Quitarlo todo:** con las instrucciones nuevas quedan las tres rutas de siempre. Con las anteriores se borraba también `meta-webhook`.
- **Estado:** ✅ Falta probarlo con FCC real y una página registrada.

## Avance 15: preparación para UAT

### AV-30 · Imagen sin root, base de UAT y rutas hacia FCC
- **Origen:** no viene de un documento de revisión. El gateway se va a desplegar en un clúster de UAT y otra persona hará las pruebas ahí.
- **Problema:** la imagen corría como `root`, y muchos clústeres la rechazan. `init.sql` mezclaba las tablas con negocios y claves inventados. Las rutas normales van a `echo`, y `fcc-local.sql` es solo para una máquina local.
- **Corrección:**
  - **Imagen:** corre con el usuario `app` (1654) que ya trae la imagen de .NET.
  - **Base:** `init.sql` queda solo con las tablas y el rol de lectura; los datos inventados pasan a `datos-demo.sql`. `db/uat/crear-base.sh` crea o actualiza la base de UAT, y se niega a correr sobre una con los datos de la demo.
  - **Rutas (`db/uat/rutas-fcc.sql`):** los webhooks de Meta van a FCC con 5 segundos (SPEC-008). La consola usa otro grupo, con 60, por SignalR.
  - **Migración `005`:** ya no falla sin superusuario; avisa y sigue. En una base local no cambia nada.
- **Decisiones que tomamos y se pueden cambiar:** `/api` y `/hubs` nacen apagadas (`RUTAS_CONSOLA`), y también `/hooks` y `/v1`, porque no se ha confirmado que FCC las atienda.
- **A tener en cuenta:**
  - **Las credenciales de los negocios quedan en `edge.dev_secret`**, dentro de la base. En UAT, solo de prueba, y lo tiene que aprobar Rubén.
  - **Sin superusuario**, el SQL de una llamada de FCC que falle puede quedar en el registro de PostgreSQL. FCC manda la credencial siempre como parámetro.
  - Sin la lista de planes (FCC-05), no hay límite por plan.
- **Archivos:** `poc/Dockerfile`, `poc/db/init.sql`, `poc/db/datos-demo.sql` (nuevo), `poc/db/init.sh`, `poc/db/uat/` (nuevo), `poc/db/migraciones/005-fcc-edge-admin.sql`, `poc/docker-compose.yml` y README. El código del gateway no cambió.
- **Verificación**, en copias aisladas:
  - **La demo pasó dos veces seguidas, 75 de 75**, con la imagen sin root y la base separada.
  - **Base de UAT** con un administrador sin superusuario: se creó y se repitió sin perder datos. Con datos de la demo, una dirección mal escrita o una variable vacía, se detiene. Si falla a la mitad, no deja tablas a medias.
  - **Contraseña en el registro:** al fallar la creación del rol, PostgreSQL la escribía. Ahora el rol se crea primero sin contraseña, y no aparece.
  - **Gateway sobre esa base**, con el disco en solo lectura: los avisos de WhatsApp y Messenger llegaron con su negocio, uno sin registrar no llegó, y las rutas apagadas dieron `404`. La salida funcionó con una credencial guardada por `fcc_edge_admin`, y sin clave de servicio dio `401`.
- **Estado:** ✅ Falta probarlo en el PostgreSQL y el clúster reales de UAT.

### AV-31 · Archivos de Kubernetes, prueba rápida y guía
- **Corrección:** `poc/k8s/` con dos réplicas de la entrada, una de la salida, PostgreSQL y Redis opcionales, y un Job que crea la base. La guía para quien despliega es `poc/k8s/README.md`.
- **Cómo se protege:**
  - **Hacia afuera solo se publica `/webhooks`**, como lista cerrada: `/edge` y `/salida` no están en el Ingress. La consola (`/api` y `/hubs`) va en un archivo aparte, apagado.
  - **La salida es interna.** Una `NetworkPolicy` deja pasar solo a los pods de FCC con su etiqueta, y además pide la clave de servicio.
  - **Los pods** corren sin root, con el disco en solo lectura y sin permisos del sistema.
  - **El Ingress no registra las llamadas:** escribiría la URL completa, con `hub.verify_token` o `access_token` (el mismo caso de AV-01). El gateway ya las registra sin esos datos.
  - **Contraseñas:** solo la plantilla está en git. `secretos.env` está en `.gitignore`.
- **Recursos:** límites de la empresa (1 vCPU y 750Mi por pod). Se reservan 100m y 128Mi en el gateway, y no 20m y 50Mi, porque en las pruebas usó hasta 74 MiB.
- **Archivos:** `poc/k8s/` (nuevo), `poc/db/Dockerfile` (nuevo), `.gitignore` y README. El código del gateway no cambió.
- **Verificación, sin clúster:** los archivos se arman con `kubectl kustomize`. PostgreSQL, Redis, el Job y el gateway funcionaron en Docker con las mismas restricciones de los pods, y el gateway se conectó con la misma cadena que arma Kubernetes.
- **Estado:** 🟡 El orden de despliegue, las reglas de red, el Ingress y `probar-uat.ps1` se probaron en un clúster local (AV-34). Faltan la red, el dominio, el certificado, el registro de imágenes y el controlador de entrada reales.

## Avance 17: la API pública de FCC

### AV-32 · `/v1` lleva a la API pública de FCC
- **Origen:** `CAMBIOS-GATEWAY-15.md`.
- **Problema:** el gateway revisaba la credencial de `/v1`, pero la de FCC es de otro tipo: `Basic` para pedir el token, un JWT sin la empresa para lo demás, y nada en `/v1/openapi.json`. Daba `401` a todo.
- **Corrección:**
  - **Ruta de UAT (`rutas-fcc.sql`):** `api-v1` pasa a `auth_mode = 'none'` y se enciende con `RUTAS_API=true`. FCC valida todo. `/hooks` sigue apagada, porque FCC no la atiende.
  - **Cupo por IP propio de `/v1`:** 600 llamadas por minuto (`Edge:ApiPerIpPerMinute`). No gasta el de Meta ni el de la consola.
  - **Tamaño:** 128 KiB. El cuerpo se lee antes de reenviarlo, así que uno que se pasa no llega a FCC ni en parte.
  - **Kubernetes:** `ingress-api.yaml`, apagado, y `probar-uat.ps1 -Api`.
  - **En local:** `fcc-local.sql` también lleva `/v1` a FCC y dice cómo regresarla para la demo. La demo no cambia.
- **Ajustes que el documento no pedía:**
  - `rutas-fcc.sql` conservaba a propósito el valor anterior de `api-v1`. Con eso, `RUTAS_API` no habría cambiado nada en una base ya creada.
  - El cupo se puede cambiar en `uat.env` (`LIMITE_API_POR_IP`): la prueba de carga sale de pocas IP y chocaría con él.
- **A tener en cuenta:**
  - **El cupo es por réplica.** Con dos, una IP puede llegar a 1 200 por minuto.
  - **El registro ya no dice de qué negocio es cada llamada de `/v1`,** porque solo FCC lo sabe. Guarda la ruta, así que no debe llevar datos personales. `CAMBIOS-GATEWAY-17.md` confirmó que solo lleva identificadores de FCC.
  - No hay que encenderla hasta que la API esté lista en el backend de FCC de UAT.
- **Archivos:** `LimitePorIp.cs`, `EdgeMiddleware.cs`, `EntradaTests.cs`, `poc/db/uat/`, `fcc-local.sql`, `poc/k8s/`, README, contrato, ADR-021 y SPEC-008.
- **Verificación**, en copias aisladas y con un FCC simulado:
  - `dotnet test`: **376 de 376**, 9 nuevas. **La demo pasó dos veces seguidas, 75 de 75**, y otra vez después de cargar `fcc-local.sql` y regresar las rutas. En el stack local también pasó dos veces seguidas.
  - `Authorization` llegó idéntico con `Basic` y con `Bearer`, y un `X-Fcc-Tenant-Id` puesto desde afuera no llegó.
  - Ni la credencial ni la consulta aparecieron en los registros ni en `edge.traffic_log`.
  - Un cuerpo de 200 KiB dio `413` y no llegó a FCC; uno de 128 KiB, sí.
  - En una réplica pasaron 600 llamadas en el minuto y las demás dieron `429`; el webhook de Meta siguió en `200` desde esa IP.
  - `crear-base.sh` repetido con `RUTAS_API` en `true` y luego en `false` dejó el último valor, y con `false` la ruta dio `404`. Con otro valor, se detiene.
- **Estado:** ✅ Falta con la API real de FCC y en el clúster.

## Avance 18: proveedores de WhatsApp

### AV-33 · `/webhooks/proveedor/{clave}` lleva a FCC
- **Origen:** `CAMBIOS-GATEWAY-16.md`. Algunas empresas tienen su número con un proveedor y no con Meta directo.
- **Corrección:**
  - **Ruta `fcc-proveedor`:** `GET` y `POST`, sin credencial del gateway. Solo FCC conoce el token de cada canal. Una clave con otra forma da `404` sin llegar a FCC.
  - **Cuerpo:** hasta 1 MiB, leído antes de reenviarlo.
  - **Registros:** `edge.traffic_log`, las trazas y nginx guardan `/webhooks/proveedor`, sin la clave (`RutaProveedor.cs`).
- **Ajustes que el documento no pedía:**
  - **nginx borraba sin avisar los encabezados con guion bajo o punto,** y el token puede venir en uno. `nginx.conf` ya los deja pasar. En UAT es una opción del controlador de entrada, que decide Infraestructura.
  - **Una tilde en un encabezado daba `502`.** Ahora toda la entrada los pasa con los mismos bytes.
  - **Con FCC caído, `503`** para que el proveedor reintente, igual que con Meta.
  - **Nace apagada en UAT:** `RUTAS_PROVEEDOR`.
- **A tener en cuenta:**
  - Queda abierta a internet sin credencial del gateway. La protegen la clave, el cupo por IP y la firma que comprueba FCC.
  - La cola no guarda estos avisos: con FCC caído, dependen de que el proveedor reintente.
- **Archivos:** `RutaProveedor.cs` (nuevo), `EdgeMiddleware.cs`, `Trazas.cs`, `Program.cs`, `EntradaTests.cs`, `TrazasTests.cs`, `nginx.conf`, `poc/db/uat/`, `fcc-local.sql`, `poc/k8s/`, README, contrato, ADR-021 y SPEC-008.
- **Verificación**, en copias aisladas y con un FCC simulado:
  - `dotnet test`: **402 de 402**, 26 nuevas. **La demo pasó dos veces seguidas, 75 de 75**, y otras dos en el stack local.
  - Un `POST` con espacios raros y un encabezado con guion bajo, otro con punto y otro con tilde llegó idéntico. El `GET` de comprobación llegó con su consulta.
  - Un `X-Fcc-Tenant-Id` puesto desde afuera no llegó. Un cuerpo de 2 MiB dio `413` y `/webhooks/proveedor/otra-cosa` dio `404`, sin llegar a FCC.
  - Ni la clave ni el token aparecieron en `edge.traffic_log` ni en los registros del gateway y de nginx. En las trazas se comprobó con pruebas automáticas, no con Jaeger.
  - `/webhooks/meta` y `/webhooks/whatsapp` siguen pidiendo su firma.
- **Estado:** ✅ Falta con FCC real, con un proveedor de verdad y en el clúster.

## Avance 19: clúster local

### AV-34 · Los archivos de Kubernetes, probados en un clúster local
- **Origen:** `CAMBIOS-GATEWAY-18.md`, tarea 1. Cambia lo decidido el 2026-12-24, que era probar directamente en UAT.
- **Qué se agregó:** `poc/k8s-local/`, que usa los archivos de UAT y cambia solo imágenes y dominio. `instalar.ps1` crea el clúster con `kind` v0.33.0 (Kubernetes 1.35.8, dos nodos de trabajo) y `probar.ps1` corre `probar-uat.ps1` por dentro y desde afuera.
- **Errores encontrados y corregidos:**
  - **`probar-uat.ps1` daba 6 fallas falsas.** PowerShell no distingue mayúsculas: `$e`, el estado, borraba `$E`, la dirección de la entrada. El gateway estaba bien.
  - **La guía no decía cómo crear el secreto del certificado,** ni que cambiar `uat.env` reinicia PostgreSQL y hay que esperarlo antes de la base.
- **Diferencias con el documento:**
  - **La carpeta es `k8s-local/` y no `k8s/local/`.** Kustomize no deja que una carpeta use como base a la que la contiene (`cycle detected`).
  - **Windows no confía en el certificado de prueba.** `probar.ps1` acepta solo ese, por su huella y mientras corre.
- **Verificación**, con la entrada en dos nodos distintos:

| Prueba | Resultado |
|---|---|
| Instalar desde cero | `Base lista` y todos los pods listos |
| `probar-uat.ps1` por dentro y desde afuera | 26 de 26. Con `/v1` y proveedores encendidos, 28 de 28; al apagarlos, `404` y otra vez 26 de 26 |
| Aviso de Meta firmado, con un canal registrado con el rol `fcc_edge_admin` | Llegó a `echo` por el Ingress, con su negocio |
| Encabezados con guion bajo y con punto en `/webhooks/proveedor` | Se pierden con el controlador como viene; llegan con las dos opciones de la guía |
| Salida, PostgreSQL y Redis desde un pod sin etiquetas | No conecta. Con las etiquetas de FCC conecta a la salida y a PostgreSQL, no a Redis ni a la entrada |
| Borrar un pod de la entrada con envíos en marcha | 2 201 envíos, 0 fallidos |
| Actualizar a otra etiqueta y regresar | 4 186 envíos, 0 fallidos. Las dos etiquetas tenían el mismo código: se probó el cambio de pods, no de versión |
| Reiniciar PostgreSQL | 2 712 envíos, 0 fallidos. El canal y los registros siguen ahí |
| Límite por IP en `/v1` | Con 1 800 llamadas seguidas, 1 200 pasaron (600 por réplica) y 600 dieron `429`. Otro cliente siguió en `200`, y fingir la IP con `X-Forwarded-For` no sirvió |

  Todo aviso con `200` llegó a `echo`: se comparó la huella de cada cuerpo.
- **A tener en cuenta:**
  - **Durante las pruebas faltaron 78 registros de 9 921 en `edge.traffic_log`.** Coincide con lo que dice el diseño: sin PostgreSQL se descarta el registro, no la llamada (RF-07).
  - Los envíos eran unos 75 por segundo. Cuánto aguanta una réplica se mide en la tarea 3.
- **Archivos:** `poc/k8s-local/` (nuevo), `poc/k8s/probar-uat.ps1`, `poc/k8s/README.md` y README. El código del gateway y los `.yaml` de UAT no cambiaron.
- **Estado:** ✅ en el clúster local. Falta UAT (AV-31).

## Avance 20: pruebas automáticas

### AV-35 · Pruebas automáticas en GitHub
- **Origen:** `CAMBIOS-GATEWAY-18.md`, tarea 2.
- **Qué se agregó:** `.github/workflows/pruebas.yml`. En cada subida y en cada *pull request* corre cuatro trabajos a la vez: `dotnet test`, construir las dos imágenes, armar los archivos de Kubernetes (también con `/v1` y la consola, y los de `k8s-local`) y la demo completa.
- **Seguridad:** solo permiso de lectura, sin secretos del repositorio y con las acciones fijadas por commit. El repositorio es público y cualquiera ve los registros: el `.env` se genera en cada corrida, no se muestra y GitHub tapa sus valores.
- **A tener en cuenta:**
  - **`demo.ps1` no devuelve error cuando algo falla.** El trabajo revisa su última línea y sale en rojo si hay fallas o si la demo no llega al final. La demo no se cambió.
  - Si dos subidas a la misma rama van seguidas, se cancela la primera.
- **Archivos:** `.github/workflows/pruebas.yml` (nuevo) y README. El código no cambió.
- **Verificación, antes de subirlo:**
  - En un contenedor Linux: `dotnet test`, **402 de 402**; `crear-env.ps1` creó las 18 claves con PowerShell 7 y las 18 quedaron tapadas.
  - El control de la demo, con salidas simuladas: sale bien con 0 fallas, y en rojo con 1, con 10 y si se corta.
  - Los pasos de Kubernetes pasan, y fallan con un Ingress roto.
  - En todo el historial del repositorio no hay valores del `.env` ni archivos de claves.
  - **La demo completa en Linux no se pudo ensayar aquí:** se ve en la primera corrida.
- **Primera corrida (`b43e73d`):** demo completa en Linux ✅ (1 min 27 s), imágenes ✅ (27 s) y Kubernetes ✅ (16 s). `dotnet test` salió en rojo (51 s): la causa está en AV-36. El trabajo ahora muestra el nombre de cada prueba que falle.
- **En verde (`0a5294b`, 2026-12-28):** los cuatro trabajos. `dotnet test` 48 s, demo 1 min 15 s, imágenes 31 s y Kubernetes 7 s. Corren a la vez, así que el resultado está en menos de dos minutos.
- **En rojo a propósito (2026-12-29):** una rama con una prueba rota dejó `dotnet test` en ❌ y los otros tres en ✅. La rama no se une a `main` y se borra.
- **Falta ver:** una corrida desde un *pull request*. Está configurada, pero todavía no se ha abierto ninguno.
- **Estado:** ✅

### AV-36 · Un cliente que corta quedaba como `400` o `500`, y dos pruebas inestables
- **Origen:** la primera corrida en GitHub (AV-35).
- **Error del gateway:** si quien llama corta a mitad del cuerpo, `edge.traffic_log` debía guardar `499 client_closed` (AV-20). En Linux, 58 de 72 cortes quedaban como `400 bad_request` o `500 internal_error`. La excepción de Kestrel puede llegar antes que el aviso de cancelación. Solo afectaba al registro, pero esos `500` parecían fallas internas.
- **Corrección:** `Errores.Clasificar` también reconoce las excepciones de corte de Kestrel. Vale para la entrada y la salida.
- **Dos pruebas inestables, sin error del gateway:**
  - `Un_webhook_valido_se_guarda_identico...` necesitaba una traza que solo existía si otra prueba tenía las trazas encendidas a la vez. Sola fallaba siempre. Es la que falló en todos los ensayos en Linux, y por eso la causa más probable de la corrida en rojo: GitHub no muestra el detalle sin iniciar sesión.
  - `Al_detenerse_corta_la_espera...` tenía un plazo de 200 ms, muy justo para una máquina lenta.
- **Archivos:** `Errores.cs`, `EntradaTests.cs`, `EntregaTests.cs` y `.github/workflows/pruebas.yml`.
- **Verificación:**
  - `dotnet test`: **403 de 403** en Windows, y cuatro veces seguidas en Linux con 2 procesadores.
  - En Linux, con el arreglo, los 72 cortes quedaron como `499`: la mitad bruscos y la mitad con aviso.
  - En una copia aislada del stack, la demo pasó dos veces, **75 de 75**, y 20 cortes reales quedaron como `499`.
- **Estado:** ✅

### AV-37 · Carga y caídas medidas en el clúster local
- **Origen:** `CAMBIOS-GATEWAY-18.md`, tarea 3. Cierra la medición que dejó pendiente AV-21.
- **Qué se hizo:** un guion de carga con k6 en `poc/k8s-local/carga`, que mide capacidad, avisos grandes, media hora sostenida y caídas. El código del gateway no cambió aquí; el arreglo que salió de esta medición es AV-38.
- **Resultado:** está en `docs/pruebas/informe-carga-gateway.md`. Una réplica con 1 CPU y 750 MiB atiende 500 avisos por segundo y agrega entre 4 y 6 ms en el p99. Media hora a ese ritmo: 899 277 avisos, 0 fallos y memoria estable. Quitar una réplica, Redis o PostgreSQL no hizo fallar ninguno; sin `echo`, `503`. Ningún `200` sin entregar.
- **Problema encontrado:** con 150 avisos de 3 MiB a la vez falla casi la mitad, y con 200 el pod se cae. Se llenan la memoria y `/tmp` (64 MiB), porque cada aviso se copia varias veces antes de comprobar la firma. Corregido en AV-38.
- **También:** `probar.ps1` necesita que Windows resuelva `gateway.localhost`, y eso depende de la red. Quedó en la guía de `k8s-local`.
- **Archivos:** `poc/k8s-local/carga/` (`carga.js`, `medir.ps1`, `red.yaml`, `README.md`), `poc/k8s-local/README.md` y `docs/pruebas/informe-carga-gateway.md`.
- **Falta:** repetirlo en UAT; el tope de una réplica con otra máquina y con FCC detrás será distinto.
- **Estado:** ✅ Sin commit al momento de escribir esta bitácora.

### AV-38 · Muchos avisos grandes a la vez tumbaban el pod
- **Problema:** con 200 avisos de 3 MiB a la vez, el pod se quedaba sin memoria, y Kubernetes lo sacaba por llenar `/tmp`. Pasaba antes de comprobar la firma: se podía provocar sin claves (AV-37).
- **Causa:** cada cuerpo se copiaba varias veces en memoria y en `/tmp`, sin tope. Además, Linux guardaba hasta 6 MiB por conexión sin leer, y cada conexión abierta conservaba el último cuerpo.
- **Corrección:**
  - **`LectorDeCuerpos`:** una sola copia, que es la misma que se reenvía, y un tope de 100 MiB por réplica (`Edge:LargeBodiesMiB`) para los cuerpos de más de 64 KiB. Lo que pasa recibe `503 large_bodies_busy` con `Retry-After: 5`. Los normales no cuentan para el tope.
  - **128 KiB de espera por conexión,** en el socket y en Kestrel.
- **Diferencia con lo propuesto:** el informe proponía solo la copia única y un tope de 150 MiB. Con eso el pod se seguía cayendo; se midió en qué se iba la memoria y se agregó lo demás.
- **A tener en cuenta:** vale para Meta, `/hooks`, `/v1` y proveedores. Con más de unos 33 avisos de 3 MiB a la vez por réplica hay `503`. Con 200 o más también falla cerca de un tercio de los normales, por falta de CPU; ninguno se da por recibido.
- **Archivos:** `LectorDeCuerpos.cs` y `CuerposGrandesTests.cs` (nuevos), `EdgeMiddleware.cs`, `RutaProveedor.cs`, `EntradaTests.cs`, el informe de carga, SPEC-008, el contrato con FCC y la guía de Kubernetes. Sin migraciones.
- **Verificación:**
  - `dotnet test`: **414 de 414** en Windows y dos veces en Linux con 2 procesadores; 11 casos nuevos.
  - **La demo pasó dos veces seguidas, 75 de 75,** en una copia aislada. Ahí mismo, 300 avisos de 3 MiB por `nginx`, 150 a la vez, contestados todos con `200`.
  - En el clúster local, hasta 400 a la vez sin reinicios, y la capacidad con avisos normales igual que antes. Los números están en el informe.
- **En GitHub (`09b4b30`):** la demo, las imágenes y Kubernetes ✅. `dotnet test` salió en rojo por una prueba anterior, no por este cambio: buscaba el token `abc` en todo el registro, y el id de la traza, que es hexadecimal y al azar, a veces lo contiene. Se reprodujo repitiéndola. Las dos pruebas con esa trampa usan ahora un valor que no puede salir en hexadecimal (`EntradaTests.cs`).
- **Falta:** comprobar en UAT que el controlador de entrada junta el cuerpo antes de pasarlo.
- **Estado:** ✅ AV-37 y AV-38 están en `09b4b30`; el ajuste de las pruebas, sin commit al momento de escribir esta bitácora.

## Pendientes que deja esta bitácora
Según `CAMBIOS-GATEWAY-8.md`, parte 2, y `CAMBIOS-GATEWAY-9.md`. Al cerrar cada uno, se anota su entrada.

| Pendiente | Cómo se cierra | Quién | Estado |
|---|---|---|---|
| Mensaje de punta a punta (AV-07) | Simulador de WhatsApp → gateway → consola de FCC, y de vuelta, con SignalR conectado 5 minutos. La búsqueda de un cliente por la salida espera a que FCC tenga su lado. **No abrir el túnel con las rutas de `fcc-local.sql` cargadas, y nunca publicar el puerto 8083.** | Rubén, con FCC corriendo | ✅ pasó el 2026-12-23, con `d0f90b3` |
| Messenger e Instagram con FCC real | Un aviso firmado con `object: page` y una página registrada llega a FCC por `/webhooks/meta` (AV-29) | Quien tenga FCC corriendo | ⏸ falta |
| Probar los archivos de Kubernetes (AV-31) | Desplegarlos en UAT siguiendo `poc/k8s/README.md` y pasar `probar-uat.ps1`. En un clúster local ya pasó (AV-34) | Quien despliega en UAT | ➡ UAT |
| Controlador de entrada de UAT | `ingress-nginx` está archivado desde marzo de 2026. Infraestructura dice cuál usa, y si es otro se cambian las anotaciones de los Ingress | Infraestructura | ➡ Infraestructura |
| Datos de UAT | Dirección de FCC, si la consola entra por el gateway, y si FCC atiende `/hooks` y `/v1` | FCC e Infraestructura | ➡ FCC |
| Encender la cola de entrada con FCC | Los 4 pendientes de FCC de `CAMBIOS-GATEWAY-12.md`, repetir el mensaje de punta a punta con la cola encendida, y saber cuánto tarda FCC en responder y cuántos mensajes llegan en la hora pico | FCC y Rubén | ➡ FCC |
| FCC vuelve a `Idempotency-Key` | Hoy la manda como `X-Idempotency-Key` para evitar el repetido. Con AV-27 ya puede volver, y encender `reconoce_idempotencia` solo en los sistemas que la reconocen | FCC | ➡ FCC |
| CA-18: estado de la última recarga | `lastReload` en `/edge/status` y un aviso por elemento excluido nuevo (`CAMBIOS-GATEWAY-8.md`, 3.1) | Nosotros | ✅ hecho en AV-11 |
| CA-12: arranque sin PostgreSQL | Fallar de forma ordenada (`/readyz` 503 `no_config`), sin caché en disco, porque guardaría los secretos (3.2). Rubén lo confirmó | Nosotros | ✅ hecho en AV-13 |
| CA-13: enmascarado | `Logging/Enmascarado.cs` con sus pruebas (3.3). S3 queda para la fase de AWS | Nosotros | ✅ hecho en AV-12 (S3, fase AWS) |
| OpenTelemetry y *span link* (COR-06) | Exportación OTLP opcional, *span link* para el `traceparent` de afuera y Jaeger con el perfil `trazas` (3.4) | Nosotros | ✅ hecho en AV-14; la vista en Jaeger queda pendiente (opcional) |
| FCC lee `X-Fcc-Tenant-Status` | Fuera de este repositorio. En AV-07, FCC atendió a una empresa suspendida como a cualquiera. `/webhooks/meta` ya lo recibe, según `CAMBIOS-GATEWAY-14.md` | FCC | ➡ FCC |
| Nombre del claim de la empresa en el JWT | `Jwt:TenantClaim` con `empresa_id` y `Jwt:CredentialClaims` con `client_id,sub` para FCC (3.5). FCC confirmó que `empresa_id` es un GUID | Nosotros | ✅ hecho en AV-19 |
| Firma de los tokens de FCC en producción | Que FCC firme con RS256 o ES256 y publique su JWKS, para que el gateway no tenga la llave de FCC (`Jwt__Authority`, ya hecho en AV-16) | Rubén, con FCC | ⏸ decisión pendiente de Rubén |
| FCC-04: `fcc.*` alimenta `edge.*` | `docs/contrato-edge-fcc.md` con lo que FCC tiene que llenar (3.6). El código es de FCC | Nosotros (documento), FCC (código) | ✅ documento (AV-15); ✅ rol `fcc_edge_admin` (AV-22); ➡ FCC el código |
| FCC-05: lista única de planes | Esperar los códigos de plan. Después son solo datos | Rubén | ⏸ esperando a Rubén |
| FCC-06: `/api` y `/hubs` | Ya está en `fcc-local.sql` | — | ✅ |
| `/readyz` revisa el JWKS (FCC-07) | `jwks_unavailable` y `jwksStale` (3.7). La prueba contra la identidad real, cuando FCC publique su JWKS | Nosotros | ✅ hecho en AV-16; ⏸ falta la identidad real |
| SQS y S3 | La decisión temporal de AV-04 se mantiene | Fase AWS | ➡ fase AWS |
| Ajustes 1 a 12 de AV-08 | Revisados el 2026-12-21; ninguno cambia el contrato que usa FCC. Si Rubén objeta alguno, se avisa | — | ✅ |
| OAuth2 y HMAC hacia el ERP | `oauth2_cc` y `hmac` con la migración `004` (3.8) | Nosotros | ✅ hecho en AV-17; ⏸ falta un ERP real con OAuth2 |
| Avisos de 3 MiB a la vez (AV-37) | Una sola copia del cuerpo y un tope de lo que se atiende a la vez | Nosotros | ✅ hecho en AV-38 |
| mTLS hacia el ERP, Secrets Manager, y carga y caída de réplicas en la nube | Fuera de la prueba de concepto | Fase AWS | ➡ fase AWS |

## Cómo agregar una entrada nueva
Copia este bloque al final de la sección que corresponda y súmala a la tabla del resumen:

```markdown
### AV-39 · Título corto
- **Problema:** qué fallaba y qué efecto tenía.
- **Causa:** por qué pasaba (si se sabe).
- **Corrección:** qué se cambió.
- **Archivos:** rutas.
- **Verificación:** cómo se comprobó y el resultado.
- **Estado:** ✅ / 🟡 / ❌
```
