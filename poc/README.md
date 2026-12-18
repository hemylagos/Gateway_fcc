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

**Hallazgo:** con Redis caído, cada llamada tardaba ~1 s porque se esperaba la reconexión. Se agregó un camino rápido al límite local (ver ADR-021 D4): ahora tarda 1–3 ms.

Son mediciones en una sola máquina con Docker Desktop; no reemplazan la prueba de carga en AWS (SPEC-008 CA-14 y CA-15).

## Cómo correrla

Requisitos: Docker Desktop corriendo.

**Secretos.** Ningún secreto está escrito en el repositorio. Las claves de PostgreSQL, el app secret y el verify token de Meta, las API keys de prueba y los secretos HMAC se leen de un archivo `.env` que **no se sube a git** (está en `.gitignore`). `.env.example` es la plantilla. La primera vez, genera el tuyo con valores aleatorios (si tu `.env` es anterior al 2026-12-18, agrégale a mano `TRAFFIC_DB_PASSWORD` con un valor aleatorio: sin esa clave `docker compose` no arranca):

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
| Backend de prueba (echo), directo y sin pasar por el gateway | http://localhost:8090 |
| PostgreSQL | `localhost:55432` (usuario `postgres`, clave `POSTGRES_PASSWORD` de tu `.env`). Si ese puerto está ocupado, define `EDGE_DB_PORT` en el `.env` |

Todos los puertos escuchan solo en `127.0.0.1`: no se ven desde otras máquinas. Para que otra persona pruebe, se publica **solo el 8080** con un túnel (ver [docs/pruebas/informe-cambios-gateway.md](../docs/pruebas/informe-cambios-gateway.md), parte 2) y se cierra al terminar.

**API con JWT.** `/v1` acepta `Authorization: Bearer <jwt>` o `X-Api-Key`. En local, los tokens se firman con `JWT_DEV_SIGNING_KEY` del `.env` (emisor `fcc-dev`, audiencia `fcc-api`, claim `tenant_id`): `Probar-Jwt`. En AWS se usa `Jwt__Authority` con las claves de la identidad de FCC.

**Base creada antes del 2026-12-16.** Aplica la migración en lugar de borrar la base:

```powershell
Get-Content db\migraciones\001-cambios-gateway.sql -Raw | docker compose exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d fcc
```

**Base creada antes del 2026-12-18.** Crea la tabla `edge.traffic_log` y el rol que escribe en ella (toma la clave `TRAFFIC_DB_PASSWORD` del contenedor, sin escribirla en la consola), o borra la base con `docker compose down -v`:

```powershell
Get-Content db\migraciones\002-traffic-log.sql -Raw | docker compose exec -T postgres sh -c 'psql -v ON_ERROR_STOP=1 -U postgres -d fcc -v traffic_db_password="$TRAFFIC_DB_PASSWORD"'
```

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
  Logging/TrafficLog.cs             canal acotado; descarta el registro, nunca la llamada
  Logging/TrafficLogWriter.cs       guarda el registro en edge.traffic_log por lotes (COPY), sin la parte ?... de la ruta
src/Fcc.EchoBackend/                hace de ingesta y de API: devuelve lo que recibió
db/init.sql                         esquema edge, triggers de versión y NOTIFY, rol de solo lectura, datos de ejemplo (sin secretos)
db/init.sh                          pasa los secretos del .env a init.sql al crear la base
db/migraciones/                     cambios para bases ya creadas (002: edge.traffic_log y el rol fcc_gateway_log)
db/locales/fcc-local.sql            rutas hacia el FCC real en tu máquina (host.docker.internal:5180)
tests/Fcc.Gateway.Tests/            pruebas automáticas (dotnet test)
.env.example / crear-env.ps1        plantilla de secretos y generador del .env local (el .env no se sube)
env.ps1                             lee el .env para demo.ps1 y probar.ps1
probar.ps1                          pruebas manuales, una por una
```

## Qué NO cubre (queda para la implementación real)

- JWT contra la identidad real de FCC (SPEC-005): la validación ya está (`Jwt__Authority`), pero en local se prueba con una clave HS256 de desarrollo.
- Inbox durable, idempotencia por `wamid` y debounce (SPEC-009): el backend de prueba solo responde.
- Registro a SQS + S3 con enmascarado: aquí se escribe directo a la tabla particionada `edge.traffic_log` (decisión temporal, sin SQS ni cuerpos).
- OpenTelemetry con exportador y *span link* de la traza externa.
- Secretos en AWS Secrets Manager: aquí están en `edge.dev_secret`.
- Caché de configuración en disco para arrancar con PostgreSQL caído (CA-12, pendiente de decisión).
- Limpieza del diccionario local de límites degradados (crece mientras Redis está caído).
- Pruebas de carga y percentiles (RNF-01, RNF-02).



//RESULTADOS DE LA PRUEBA