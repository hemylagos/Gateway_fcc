# Guía de validación del gateway en local

Cómo saber si el gateway está bien hecho, probándolo en tu máquina. Sirve para la prueba de concepto (`poc/`) y para la implementación real del gateway: las pruebas solo hablan HTTP y escriben en el esquema `edge`, así que no les importa cómo esté programado por dentro.

Base: criterios de aceptación CA-01 a CA-21 y requisitos RNF-01 a RNF-07 de la [SPEC-008](../specs/SPEC-008-gateway-entrada.md).

---

## 1. Preparar el ambiente

Requisitos: Docker Desktop corriendo y PowerShell.

```powershell
cd C:\Users\elagos\Desktop\Proyects\Gateway_fcc\poc
Set-ExecutionPolicy -Scope Process Bypass -Force   # solo afecta a esta ventana
.\crear-env.ps1                                    # crea .env con secretos aleatorios, o le agrega los que falten
docker compose down -v                             # empieza de cero
docker compose up -d --build
```

Esto levanta 7 contenedores: balanceador (`:8080`), dos réplicas del gateway (`:8081` y `:8082`), la salida hacia el ERP (`gateway-out`, `:8083`), PostgreSQL, Redis y un backend de prueba (`echo`) que devuelve lo que recibió. En la demo, `echo` hace también de ERP.

### Si quieres probar la implementación real (no la PoC)

Cambia solo la imagen del gateway en `poc/docker-compose.yml` y deja todo lo demás igual:

```yaml
x-gateway: &gateway
  build: { context: ../ruta/al/repo-del-gateway, dockerfile: Dockerfile }
```

Para que las pruebas automáticas funcionen sin cambios, la implementación real debe cumplir este contrato. Es el mismo que fija la SPEC-008:

| Tema | Qué debe cumplir |
|---|---|
| Puerto | Escucha en `8080` dentro del contenedor |
| Configuración | Lee `ConnectionStrings__Edge`, `ConnectionStrings__Redis`, `Meta__AppSecret`, `Meta__VerifyToken` y `Edge__Replica` |
| Base de datos | Lee el esquema `edge` (tablas de `poc/db/init.sql`). Si la real usa otro esquema, ajusta `init.sql` |
| Salud | `GET /healthz` y `GET /readyz`. `/readyz` da `503` con `no_config` (sin configuración) o `jwks_unavailable` (con `Jwt:Authority` y sin llaves) |
| Estado | `GET /edge/status` con `configVersion`, `routesPublishedAtVersion`, `routes`, `excluded[]` (`kind`, `id`, `error`) y `lastReload` (`version`, `at`, `durationMs`, `ok`, `excludedCount`) |
| Cabeceras al backend | `X-Fcc-Tenant-Id`, `X-Fcc-Credential-Id`, `X-Fcc-Route-Id`, `X-Fcc-Limit-State`, `traceparent` |
| Cabecera de respuesta | `X-Correlation-Id` |
| Errores | JSON `{"error": "<código>", "traceId": "..."}` con los códigos de la sección 3 |

---

## 2. Validación rápida: la prueba automática (unos 2 minutos)

```powershell
.\demo.ps1
```

**Está bien si termina con:** `Resultado: 73 OK, 0 con falla`.

Si algo falla, la línea `[FALLA]` dice qué criterio no se cumple y qué respondió el gateway. Para revisarlo a mano, usa la sección 3.

> Si falla solo el límite (`200,200,200,200,429...`), puede ser que la prueba haya caído justo en el cambio de minuto. Vuelve a correrla.

> Si falla solo "La llamada quedó en edge.traffic_log", tu base es anterior al 2026-12-18 y no tiene la tabla del registro. Bórrala y vuelve a crearla con `docker compose down -v` y `docker compose up -d --build`, o aplica la migración `002` como dice el README.

> Si falla la sección "Salida hacia el ERP" desde la primera verificación, la base es anterior al 2026-12-19 y no tiene las tablas de la salida, o el `.env` no tiene `FCC_SERVICE_KEY` y `ERP_SIM_KEY`. Corre `.\crear-env.ps1` (agrega las que falten) y luego `docker compose down -v` y `docker compose up -d --build`.

---

## 2b. Pruebas automáticas del código (menos de un minuto, sin Docker)

```powershell
cd poc
dotnet test Fcc.Gateway.Poc.slnx
```

**Está bien si termina con:** `Con error: 0`. Hoy son 285 pruebas: la entrada completa hacia un FCC falso (`EntradaTests.cs`), la validación de cada conexión de entrada (`ConexionesEntradaTests.cs`), los fallos de la salida (`SalidaFallosTests.cs`), Meta, HMAC y API key de conexiones, JWT (también con los claims de FCC, `empresa_id` y `sub`), rotación de llaves JWT, límite sin Redis, registro de tráfico, estado de la recarga (`RecargaTests.cs`), arranque sin PostgreSQL (`SinConfiguracionTests.cs`), enmascarado (`EnmascaradoTests.cs`), trazas (`TrazasTests.cs`), JWKS en `/readyz` (`JwksReadyTests.cs`), OAuth2 y HMAC hacia el ERP (`SalidaAuthTests.cs`) y la salida hacia el ERP (`SalidaTests.cs`, 80 casos, con la revisión de la ruta).

---

## 3. Validación detallada, punto por punto

Carga las pruebas manuales:

```powershell
. .\probar.ps1
Ayuda
```

Marca cada casilla cuando obtengas el resultado esperado.

### A. Arranque y salud

| ✓ | Prueba | Comando | Resultado esperado |
|---|---|---|---|
| ☐ | Las dos réplicas están vivas y listas | `Ver-Salud` | 4 × `200`; `/readyz` muestra `version` mayor que 0 |
| ☐ | Cargó la configuración | `Ver-Estado` | `routes: 3`, `tenants: 2`, `excluded: []`, `listenConnected: true` |
| ☐ | Sin configuración no recibe tráfico | (revisión de código) | `/readyz` da `503` hasta cargar la configuración |

### B. Seguridad: nadie entra sin credencial válida

| ✓ | Criterio | Comando | Resultado esperado |
|---|---|---|---|
| ☐ | CA-03 Suscripción de Meta | `Probar-VerificacionMeta` | `200` con el texto `12345` (el `challenge`) |
| ☐ | CA-03 Token de suscripción incorrecto | `Probar-VerificacionMeta -TokenMalo` | `403` |
| ☐ | CA-01 Webhook de Meta válido | `Probar-Meta` | `200`, llega al backend con `X-Fcc-Tenant-Id` del cliente A |
| ☐ | CA-02 Firma de Meta falsa | `Probar-Meta -FirmaMala` | `401 invalid_signature`; **no** llega al backend |
| ☐ | CA-04 Número de WhatsApp sin cliente | `Probar-Meta -Numero 999` | `200` con `status: ignored`; **no** llega al backend |
| ☐ | Evento sin número (por WABA) | `Probar-Meta -SinNumero` | `200`, llega con el tenant A (se resolvió por el WABA) |
| ☐ | API sin llave | `Probar-Api -Llave ''` | `401 missing_credentials` |
| ☐ | CA-05 JWT válido | `Probar-Jwt` | `200` con `X-Fcc-Tenant-Id` del cliente A y `X-Fcc-Credential-Id: jwt:consola-A` |
| ☐ | CA-06 JWT vencido, de otro emisor o sin tenant | `Probar-Jwt -Vencido`, `-OtroEmisor`, `-SinTenant` | `401` (`token_expired`, `invalid_token`, `missing_tenant`) |
| ☐ | JWT sin firma o con clave ajena | `Probar-Jwt -AlgNone`, `Probar-Jwt -ClaveAjena` | `401 invalid_token` |
| ☐ | API con llave falsa | `Probar-Api -Llave inventada` | `401 invalid_credentials` |
| ☐ | CA-20 HMAC estilo Shopify | `Probar-Shopify` | `200` |
| ☐ | CA-20 Cuerpo alterado | `Probar-Shopify -Alterar` | `401 invalid_signature` |
| ☐ | CA-20 Firma vencida (más de 5 min) | `demo.ps1` | `401 stale_timestamp` |
| ☐ | Cuerpo de más de 1 MiB en `/hooks` (los de Meta admiten 3 MiB) | `Probar-CuerpoGrande` | `413 body_too_large` |

### C. Aislamiento entre clientes (multi-tenant)

| ✓ | Criterio | Comando | Resultado esperado |
|---|---|---|---|
| ☐ | CA-05 No se puede falsificar el cliente | `Probar-Api -TenantFalso 22222222-2222-2222-2222-222222222222` | El backend recibe el tenant **A** (el de la llave), no el B que se envió |
| ☐ | CA-06 Cliente suspendido | `Suspender-Cliente -Cliente A` y luego `Probar-Api` | `403 tenant_suspended` |
| ☐ | Suspendido en WhatsApp | (con A suspendido) `Probar-Meta` | `200` y **sí** llega al backend con `X-Fcc-Tenant-Status: suspended`: la ingesta lo guarda sin atenderlo, para no perderlo |
| ☐ | Reactivar | `Suspender-Cliente -Cliente A -Reactivar` y luego `Probar-Api` | `200` |

### D. Cambios sin reiniciar (el bug de YARP)

| ✓ | Criterio | Comando | Resultado esperado |
|---|---|---|---|
| ☐ | CA-21 Llave nueva al instante | `Crear-Llave -Llave mia` y luego `Probar-Api -Llave mia` | `200` sin reiniciar nada |
| ☐ | CA-21 Llave desactivada | `Desactivar-Llave -Llave mia` y luego `Probar-Api -Llave mia` | `401` en menos de 5 s |
| ☐ | CA-11 / CA-18 Ruta nueva | `Crear-Ruta -Id api-v2 -Ruta '/v2/{**rest}'` | "funcionando en gateway-a y gateway-b en N ms"; **N ≤ 5000** (se espera alrededor de 1000) |
| ☐ | CA-18 Ruta inválida no rompe nada | `Crear-RutaRota`, luego `Ver-Rutas` y `Probar-Api` | `ruta-rota` sale **EXCLUIDA** en las dos réplicas, con `Última recarga: ok` y `1 excluidos`, y `Probar-Api` sigue en `200`. En `Ver-Logs gateway-a`, **un solo** aviso `Excluido route/ruta-rota`, aunque haya otras recargas; al borrarla, `Ya no está excluido route/ruta-rota` |
| ☐ | CA-17 Cliente nuevo bajo tráfico | `demo.ps1` | Alta en ≤ 5 s y **0 errores** en el tráfico de los demás |
| ☐ | Limpieza | `Borrar-Ruta api-v2; Borrar-Ruta ruta-rota` | Las rutas vuelven a ser 3 |

### E. Límites del plan

| ✓ | Criterio | Comando | Resultado esperado |
|---|---|---|---|
| ☐ | CA-07 Límite compartido entre réplicas | `Probar-Limite` | 5 × `200` y luego `429 plan_limit_exceeded` con `Retry-After` |
| ☐ | CA-07 Otro cliente no se ve afectado | (justo después) `Probar-Api` | `200` (cliente A) |
| ☐ | CA-08 WhatsApp nunca se rechaza por límite | `demo.ps1` | Pasa con `X-Fcc-Limit-State: over` |
| ☐ | Límite global por IP | `Probar-Inundacion` | Las llamadas sin credencial terminan en `429`, pero `/healthz` y Meta siguen en `200` (Meta tiene su propio cupo). Espera un minuto antes de seguir: el cupo de tu IP queda agotado |

### F. Resiliencia: si algo se cae

| ✓ | Criterio | Comando | Resultado esperado |
|---|---|---|---|
| ☐ | CA-09 Sin Redis | `Apagar redis` y luego `Probar-Api` | `200` en milisegundos, **no** alrededor de 1 s (lo que pasaba antes de la corrección); `Ver-Estado` muestra `rateLimitDegraded: true`. Para medirlo: `Measure-Command { Probar-Api }` |
| ☐ | Vuelve Redis | `Encender redis` y luego `Ver-Logs` | Aparece "Redis disponible de nuevo" |
| ☐ | Sin PostgreSQL | `Apagar postgres` y luego `Probar-Api` | `200`: usa la última configuración buena |
| ☐ | CA-19 Vuelve PostgreSQL | `Encender postgres`, esperar 5 s y luego `Ver-Estado` | `listenConnected: true` y misma `configVersion` en las dos réplicas |
| ☐ | Cae una réplica | `Apagar gateway-a`, luego `Probar-Api` varias veces | Todas `200`, atendidas por `gateway-b` |
| ☐ | Vuelve la réplica | `Encender gateway-a` y luego `Ver-Salud` | 4 × `200` |
| ☐ | CA-12 Arranca sin PostgreSQL | `Apagar postgres`, luego `docker compose restart gateway-b` y `Ver-Estado 8082` | `configVersion: 0` y `lastReloadError` con la causa. `curl.exe -i http://localhost:8082/readyz` da `503` `no_config`, y `curl.exe -i -H "X-Api-Key: $KeyA" http://localhost:8082/v1/pedidos` da `503` con `X-Fcc-Error: no_config`. `/healthz` sigue en `200` |
| ☐ | CA-12 Vuelve PostgreSQL | `Encender postgres` y luego `Ver-Estado 8082` | En 10 s o menos, la misma `configVersion` que `gateway-a`, sin reiniciar `gateway-b` |

### G. Trazabilidad

| ✓ | Criterio | Cómo | Resultado esperado |
|---|---|---|---|
| ☐ | Cada llamada tiene su traza | `Probar-Api` | El backend recibe `traceparent` y la respuesta trae `X-Correlation-Id` con el mismo id |
| ☐ | CA-01 Cada llamada queda registrada | `Ver-Trafico` | Filas con `replica`, `method`, `path`, `route_id`, `tenant_id`, `status_code`, `latency_ms` y `trace_id`, de `gateway-a` y de `gateway-b`. El `trace_id` es el mismo que `X-Correlation-Id` |
| ☐ | La ruta guardada no lleva la parte `?...` | `Probar-Api -Ruta '/v1/pedidos?token=prueba'` y luego `Ver-Trafico -Cantidad 5` | La fila de esa llamada tiene `path` = `/v1/pedidos`, sin `?token=prueba`. (La verificación de Meta, `Probar-VerificacionMeta`, no sirve para esta prueba: la responde el gateway directamente y no queda en el registro) |
| ☐ | Registro sin pérdidas | `Ver-Estado` y `Ver-Estado 8082` | `logDropped: 0` en las dos réplicas |
| ☐ | COR-06 Trazas en Jaeger (opcional) | En el `.env`, `OTEL_EXPORTER_OTLP_ENDPOINT=http://jaeger:4317`; luego `docker compose --profile trazas up -d`, `curl.exe -H "X-Api-Key: $KeyA" -H "traceparent: 00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01" http://localhost:8080/v1/pedidos` y `Probar-Salida`. Abrir http://localhost:16686 | Servicios `fcc-gateway-ingress` y `fcc-gateway-egress`. Cada span con `fcc.tenant_id`, `fcc.route_id` y `fcc.direction`; el de la entrada, con un *link* al `traceparent` que mandaste y otro id de traza; ninguno con la consulta (`?...`) ni encabezados; el de la salida, con `/salida/{conexion}` y sin la ruta del ERP. Al terminar, vaciar la variable y `docker compose up -d` |
| ☐ | RNF-07 Sin secretos en los registros | `Ver-Logs -Lineas 200` y `Ver-Trafico -Cantidad 200` | No aparece ninguna llave, firma, token ni valor del `.env` |

### H. Salida hacia el ERP (rol `egress`, puerto 8083)

En la demo, el ERP es el backend `echo` (conexión `erp-echo` del cliente A). Con FCC corriendo y `db/locales/fcc-local.sql` cargado, la conexión `erp` va al simulador de ERP de FCC. Ese archivo también manda `/webhooks/meta` a FCC: antes de `demo.ps1` o de las pruebas de Meta de esta guía, regrésala a `echo` con el comando que trae el archivo.

| ✓ | Criterio | Cómo | Resultado esperado |
|---|---|---|---|
| ☐ | La salida está arriba y separada | `Ver-Estado 8083` | `role: egress`, `outboundConnections` 1 o más, `serviceKeys: 1`, `circuitsOpen: 0` |
| ☐ | Llamada correcta | `Probar-Salida` | `200`, `X-Fcc-Upstream-Status: 200`. El ERP recibió la ruta con su `?documento=...`, la credencial y **0** encabezados `X-Fcc-*` |
| ☐ | El ERP dice "no existe" ≠ el negocio no tiene conexión | `Probar-Salida -Conexion no-existe` | `404` con `X-Fcc-Error: unknown_connection` y sin `X-Fcc-Upstream-Status` |
| ☐ | FCC guarda, cambia y borra una credencial, y no puede leerla | `demo.ps1`, sección "Credenciales que guarda FCC" | Las 7 comprobaciones en `[OK]` |
| ☐ | Conexión mal configurada ≠ conexión que no existe | `demo.ps1`, la misma sección | `409 invalid_connection` si falta la credencial; `404 unknown_connection` si no existe o está desactivada |
| ☐ | Sin clave de servicio no se pasa | `Probar-Salida -Clave inventada` y `Probar-Salida -Clave $KeyA` | `401 invalid_service_key` las dos veces: la API key de un negocio no sirve aquí |
| ☐ | Negocio suspendido | `Suspender-Cliente -Cliente A`, luego `Probar-Salida` | `403 tenant_suspended`. Después: `Suspender-Cliente -Cliente A -Reactivar` |
| ☐ | Solo la salida atiende `/salida` | `Enviar GET 'http://localhost:8080/salida/erp-echo/x'` | `404`: la entrada no tiene salida |
| ☐ | Queda en el registro | `Probar-Salida`, luego `Ver-Trafico -Cantidad 5` | Fila con `direction = out`, `contrato = clientes`, `replica = gateway-out` y `path` = `/salida/erp-echo`: el registro guarda solo `/salida/{conexion}`, sin la ruta ni la parte `?...`, porque ahí puede ir el documento de una persona |
| ☐ | Con FCC: búsqueda de cliente | Desde FCC, buscar un cliente por documento | Pasa por `gateway-out` y aparece en `Ver-Trafico` con `direction = out` (parte de AV-07) |

SSRF, reintentos, circuit breaker, límite por negocio y respuestas de más de 1 MB se prueban en `SalidaTests.cs` (sección 2b): en local no hay un ERP que se pueda hacer fallar a pedido. La demo comprueba además el bloqueo de `169.254.169.254` y una conexión nueva sin reinicio.

> **El puerto 8083 no se publica nunca**, ni con un túnel: con la clave de servicio se puede llamar al ERP de cualquier negocio.

---

### I. Cola de entrada (opcional, perfil `cola`)

Enciéndela como dice el [README](../../poc/README.md#cola-de-entrada-opcional). `echo` hace de FCC, y `POST /_prueba` cambia lo que responde. Para hacerlo fallar:

```powershell
Invoke-RestMethod -Method Post http://localhost:8090/_prueba -ContentType application/json -Body '{"codigo":401}'
```

Y para dejarlo normal, el mismo comando con `-Body '{}'`.

| ✓ | Criterio | Cómo | Resultado esperado |
|---|---|---|---|
| ☐ | La demo pasa con la cola encendida | `.\demo.ps1` | 75 OK, 0 con falla |
| ☐ | FCC caído | `docker compose stop echo`, `Probar-Meta`, `docker compose start echo` | Meta recibe `200` con `status: queued`. En `http://localhost:8084/edge/status`, `fccDisponible: false`; al volver FCC, el mensaje se entrega en menos de un minuto |
| ☐ | RabbitMQ caído | `docker compose --profile cola stop rabbitmq`, `Probar-Meta`, y luego `start` | `503 queue_unavailable`; `Probar-Api` sigue en `200` |
| ☐ | FCC rechaza todo | `codigo` 401 y varios `Probar-Meta` | Van a fallidos; al quinto seguido, `detenida: true` y prueba uno por minuto |
| ☐ | Reenviar fallidos | `echo` normal y `.\reenviar-fallidos.ps1` | Los muestra por negocio y motivo, pide `SI` y `fallidos` queda en 0 |

## 4. Lo que NO se puede validar con la PoC local

Estos criterios necesitan algo que la PoC no tiene. **Un gateway "terminado" debe cubrirlos**, con su propia prueba:

| Criterio | Por qué no está aquí | Cómo validarlo |
|---|---|---|
| CA-10 Sin SQS | La PoC registra directo en PostgreSQL (`edge.traffic_log`), no en SQS: decisión temporal | LocalStack o SQS real, apagándolo durante el tráfico |
| CA-13 Enmascarado en S3 | La PoC no guarda cuerpos. La función (`Enmascarado.cs`) ya está, con sus pruebas | Revisar el objeto en S3 |
| CA-14 / CA-15 Carga y caída de réplica en AWS | Una laptop no representa producción | k6 o NBomber en AWS, con percentiles |
| RNF-01 ≤ 10 ms p99 / RNF-02 ≤ 250 ms p99 | Igual que la anterior | Informe de carga |
| CA-16 Aislamiento en métricas y trazas | Revisión, no prueba | Lista de verificación de la SPEC |
| Salida: circuit breaker y límite compartidos entre réplicas | En la PoC hay una sola `gateway-out` y su estado está en memoria | Decidir si en AWS hay más de una réplica de salida y si el estado se comparte |
| `/edge/status` cerrado a internet | En local, el balanceador responde 404 en `/edge/` con cualquier mezcla de mayúsculas; solo se ve por 8081 y 8082 | Comprobar que el ALB o el WAF lo bloquean, también con mayúsculas (`/Edge/status`) |

---

## 5. Cómo saber si "está bien"

El gateway está bien en local si se cumplen las cinco condiciones:

1. `.\demo.ps1` da **73 OK, 0 con falla**, dos veces seguidas.
2. Todas las casillas de la sección 3 están marcadas.
3. En `Ver-Logs` no hay excepciones (`fail:` o `Exception`) durante las pruebas, salvo las esperadas cuando apagas Redis o PostgreSQL.
4. Después de apagar y encender cada pieza, `Ver-Estado` vuelve a mostrar la misma `configVersion` en `gateway-a` y en `gateway-b`.
5. `dotnet test Fcc.Gateway.Poc.slnx` termina con `Con error: 0`.

Y está listo para producción cuando, además, se cubre la sección 4.
