# Informe: cambios solicitados vs. cambios hechos

Respuesta al documento `CAMBIOS-GATEWAY.md` (revisión del commit `6c3afa0`). Cambios hechos el 2026-12-16 sobre la prueba de concepto (`poc/`). **Sin commit todavía.**

## Resumen

| Parte | Solicitado | Hecho | Estado |
|---|---|---|---|
| 1. Correcciones | 6 correcciones | Las 6, como se pidieron | ✅ Completo |
| 2. Enlace de prueba | Publicar el 8080 con un túnel de VS Code | Todo preparado; falta que el dueño de la cuenta inicie sesión y publique el puerto | 🟡 Pasos manuales |
| 3. Acuerdos con FCC | 7 temas para decidir con FCC | 3 programados, 1 en parte, 3 no se pueden hacer en este repositorio | 🟡 Parcial |

**Verificación:** `demo.ps1` pasó **47 de 47, dos corridas seguidas**. Antes tenía 33 verificaciones; se agregaron 14 para estos cambios. Además se hicieron 3 pruebas manuales (ver al final).

**Actualización tras la segunda revisión (`CAMBIOS-GATEWAY-2.md`):** la demo tiene 48 verificaciones y pasa **48 de 48**. Detalle en la sección «Segunda revisión», al final.

---

## Parte 1. Correcciones

| # | Solicitado | Qué se hizo | ¿Igual al documento? | Cómo se comprobó |
|---|---|---|---|---|
| 1 | Límite por IP con la IP real; cupo propio de Meta; salud fuera del límite | `UseForwardedHeaders` con `Edge:TrustedProxies`, cupo `meta:` separado (60 000/min) y `/healthz` y `/readyz` con `DisableRateLimiting` | Sí. El rango `172.16.0.0/12` cubre la red de Docker local (`172.18.0.0/16`) | Manual: 6200 llamadas sin credencial → 6000 × `401` y 200 × `429`; después, `/healthz` y Meta siguieron en `200` |
| 2 | Secreto de Meta obligatorio | El gateway no arranca sin `Meta:AppSecret` o `Meta:VerifyToken`; `Meta()` devuelve `500 missing_app_secret` si el secreto llega vacío | Sí | Manual: arrancar con `Meta__AppSecret` vacío → `Unhandled exception ... Falta Meta:AppSecret` |
| 3 | Cerrar `/edge/status` y puertos internos | nginx responde `404` en `/edge/`; todos los puertos en `127.0.0.1`, incluido el 8080; `Ver-Estado` va directo a la réplica | Sí. Los puertos 55432, 56379, 8081, 8082 y 8090 ya se habían cerrado antes; faltaba el 8080 | Demo: `/edge/status` → `404` en el balanceador y `200` en la réplica. **Quedó incompleto:** no cubría mayúsculas; se completó en la segunda revisión (ajuste 1) |
| 4 | `503` si la ingesta no contesta | Después de reenviar, si YARP marcó error (`IForwarderErrorFeature`) en un webhook de Meta, la respuesta pasa a `503` | Sí | Demo: con `echo` apagado, Meta recibe `503` |
| 5 | Contador de registros perdidos | Canal en modo `Wait`: `TryWrite` devuelve `false` si está lleno y el contador sube | Sí | **Sin prueba funcional**: llenar un canal de 10 000 elementos no se puede forzar desde afuera. Queda para una prueba unitaria |
| 6 | Traza propia en cada llamada | `IgnoreInboundTracePropagator` registrado en DI | Sí. El *span link* sigue pendiente (va con OpenTelemetry) | Demo: se envía un `traceparent` propio y `X-Correlation-Id` trae otro id |

**Efecto del punto 3:** el 8080 ya no se ve desde la red de la oficina. Para que otra persona pruebe, se usa el túnel de la parte 2.

---

## Parte 2. Enlace de prueba (túnel)

**Estado:** el gateway está listo y escuchando en `http://localhost:8080`, y las correcciones 1, 2 y 3 (requisito del documento) están aplicadas. VS Code quedó abierto en la carpeta `poc`.

**Lo que falta, y lo tiene que hacer el dueño de la cuenta,** porque pide iniciar sesión:

1. En VS Code, abre el panel **Ports** (*Puertos*) → **Forward a Port** → escribe `8080`.
2. Inicia sesión con GitHub o Microsoft cuando lo pida.
3. Copia la URL de **Forwarded Address** (`https://xxxx-8080.devtunnels.ms`).
4. Solo si alguien más va a entrar: clic derecho → **Port Visibility** → **Public**.
5. **Al terminar:** clic derecho → **Stop Forwarding Port**. Así se detiene el puerto, como acordamos.

Publica **solo el 8080**. Para probar por el enlace:

```powershell
. .\probar.ps1
$LB = 'https://TU-ENLACE-8080.devtunnels.ms'
Probar-Meta ; Probar-Api ; Probar-Jwt ; Probar-Limite
```

**Riesgos aceptados:** con visibilidad *Public*, cualquiera que tenga la URL llega al gateway de esta PC, que es un equipo del dominio y tiene el firewall de Windows apagado. Usa solo datos ficticios y cierra el túnel al terminar.

---

## Parte 3. Acuerdos con FCC

El documento pedía decidirlos con el equipo de FCC antes de programarlos. Por instrucción del responsable, se programaron **las propuestas del documento** en todo lo que vive en este repositorio. **Conviene que FCC las confirme.**

| # | Tema | Propuesta del documento | Qué se hizo | Estado |
|---|---|---|---|---|
| 1 | Identificar la empresa en WhatsApp | Por `phone_number_id`; WABA solo en eventos sin número | Nueva columna `edge.channel_binding.id_type` (`account` o `phone_number`) y nueva clave primaria `(channel, id_type, external_id)`. El gateway resuelve por número y usa el WABA solo si el evento no trae número. `X-Fcc-Credential-Id` queda como `whatsapp:phone_number:<id>` | ✅ Hecho. Demo: mismo WABA de A con un número de B → llega como B; evento sin número → se resuelve por el WABA |
| 2 | Ruta del webhook | Mantener `/webhooks/meta`; se adapta FCC | Sin cambios en el gateway | ✅ Nada que hacer aquí. **FCC debe cambiar** `/webhooks/whatsapp` |
| 3 | Empresa suspendida | Guardar el mensaje sin atenderlo | Antes: `200` y se descartaba. Ahora: se reenvía a la ingesta con `X-Fcc-Tenant-Status: suspended`. Todas las llamadas llevan `X-Fcc-Tenant-Status`. La API sigue respondiendo `403` | ✅ Hecho en el gateway. ⚠️ **La ingesta de FCC tiene que leer ese encabezado**; si no, atenderá mensajes de empresas suspendidas |
| 4 | Datos de empresas y canales | `fcc.*` es la fuente y alimenta `edge.*` | **No se hizo** | ❌ Requiere el esquema `fcc.*`, que vive en el POC de FCC, fuera de este repositorio. Hay que decidir el mecanismo: trigger, vista o proceso de sincronización |
| 5 | Planes | Una sola lista de códigos | **No se hizo** | ❌ El documento no dice cuál lista. Una vez acordada, son solo datos en `edge.plan_limit` y `edge.tenant_edge`, sin cambiar código |
| 6 | Consola web (`/api`, `/hubs`) | Decidir si pasa por el gateway | Se preparó el requisito técnico: nueva columna `edge.cluster.activity_timeout_ms` (antes fijo en 5 s), configurable sin reiniciar. Un valor inválido excluye solo ese cluster | 🟡 En parte. No se crearon rutas `/api` ni `/hubs` porque la decisión sigue abierta y el backend de FCC no está aquí. SignalR necesitaría más de 15 s, por ejemplo 60 000 ms |
| 7 | Credencial de la API | Agregar JWT (SPEC-008 RF-02) | `JwtVerifier`: valida firma, `iss`, `aud`, `exp` y `nbf` (30 s de tolerancia); exige `tenant_id`; rechaza `alg=none`. Las claves vienen de `Jwt:Authority` (OIDC/JWKS de la identidad de FCC) o de `Jwt:DevSigningKey` (HS256, solo local). `/v1` usa el modo nuevo `jwt_or_api_key`: JWT si llega `Authorization: Bearer`, si no API key | ✅ Hecho. Demo: 6 casos (válido, vencido, otro emisor, sin tenant, `alg=none`, clave ajena). Pendiente: probarlo contra la identidad real (SPEC-005) y que `/readyz` revise el JWKS (RF-08) |

---

## Cambios que no pedía el documento

| Cambio | Por qué |
|---|---|
| `Microsoft.Bcl.Cryptography` fijado en 10.0.16 | La librería JWT traía la 10.0.2, con una vulnerabilidad alta conocida (GHSA-jhxf-6qff-p2jg). La compilación quedó sin avisos |
| `db/migraciones/001-cambios-gateway.sql` | Aplica los cambios de esquema a una base existente sin borrarla. Ya se aplicó a la base local |
| `JWT_DEV_SIGNING_KEY` en `.env.example` y en el `.env` local | Clave aleatoria para firmar tokens de prueba. El `.env` sigue fuera de git |
| 14 verificaciones nuevas en `demo.ps1` y funciones nuevas en `probar.ps1` | `Probar-Jwt`, `Probar-Inundacion`, `Probar-Meta -Numero`/`-SinNumero`, `Ver-Estado 8082`. El documento pedía pasar estos casos a pruebas automáticas |
| README y guía de validación actualizados | Resultados esperados nuevos: 47 OK, suspendido en WhatsApp, JWT, inundación. Además se corrigió una tabla rota del README |

## Archivos modificados

| Archivo | Cambio |
|---|---|
| `poc/src/Fcc.Gateway/Program.cs` | Correcciones 1, 2 y 6; registro de `JwtVerifier` |
| `poc/src/Fcc.Gateway/Pipeline/EdgeMiddleware.cs` | Corrección 4; JWT; suspendido en Meta; `X-Fcc-Tenant-Status` |
| `poc/src/Fcc.Gateway/Pipeline/IgnoreInboundTracePropagator.cs` | Nuevo (corrección 6) |
| `poc/src/Fcc.Gateway/Security/InboundVerifiers.cs` | Corrección 2; resolución por `phone_number_id` |
| `poc/src/Fcc.Gateway/Security/JwtVerifier.cs` | Nuevo (JWT) |
| `poc/src/Fcc.Gateway/Logging/TrafficLog.cs` | Corrección 5 |
| `poc/src/Fcc.Gateway/Edge/EdgeModels.cs`, `EdgeConfigLoader.cs` | `id_type` y `activity_timeout_ms` |
| `poc/src/Fcc.Gateway/Fcc.Gateway.csproj` | Paquetes JWT y versión fijada de `Microsoft.Bcl.Cryptography` |
| `poc/db/init.sql`, `poc/db/migraciones/001-cambios-gateway.sql` | Esquema y datos de ejemplo |
| `poc/docker-compose.yml`, `poc/nginx.conf` | Correcciones 1 y 3; configuración JWT |
| `poc/.env.example`, `poc/demo.ps1`, `poc/probar.ps1`, `poc/README.md`, `docs/pruebas/guia-validacion-gateway.md` | Secretos, pruebas y documentación |

## Pendientes

1. Publicar el túnel y cerrarlo al terminar (parte 2, pasos manuales).
2. Reunión con FCC para confirmar los temas 1, 3 y 7, y decidir los temas 4, 5 y 6.
3. FCC: leer `X-Fcc-Tenant-Status` en la ingesta y cambiar su ruta a `/webhooks/meta`.
4. Proyecto de pruebas unitarias. Hoy todo se valida con `demo.ps1`. La corrección 5 necesita una prueba unitaria.
5. *Span link* y OpenTelemetry; `/readyz` con el JWKS; JWT contra la identidad real.

---

## Segunda revisión (`CAMBIOS-GATEWAY-2.md`, sobre el commit `2dcbc25`)

| # | Solicitado | Qué se hizo | Cómo se comprobó |
|---|---|---|---|
| 1 | Cerrar `/edge/` con cualquier mezcla de mayúsculas | `nginx.conf`: `location ~* ^/edge(/\|$) { return 404; }`; nueva verificación en `demo.ps1` | `/edge/status`, `/Edge/status`, `/EDGE/status`, `/edge` y `/Edge` → `404` en el 8080; `200` en el 8081. Demo **48 de 48** |
| 2 | Subir este informe al repositorio | Sin cambios de código: va con `git add docs/pruebas` | Revisado: sin llaves ni enlace real del túnel |
| 3 | Recargar las llaves JWT cuando el emisor las rota | `JwtVerifier.cs`: ante una llave desconocida, `RequestRefresh` y un reintento; `503 jwks_unavailable` si el emisor no responde | Compila sin avisos y la demo pasa. **La rotación no se probó en local** (no hay servidor de identidad) |
| 4 | JSON con forma inesperada: `400` en lugar de `500` | `InboundVerifiers.cs`: también se atrapa `InvalidOperationException` | Webhooks firmados con `[]` y con `{"entry":[5]}` → `400 invalid_json` |

**Pendientes nuevos para acordar con FCC:** formato del token (`tenant_id` o `empresa_id`), emisor y audiencia por ambiente, algoritmo de firma (HS256 o RS256/ES256), token del superadmin sin empresa, registro de cada número al dar de alta la empresa y mensajes con dos empresas (`X-Fcc-Tenant-Marker: multi`). Al migrar otra base, cada cliente registrado solo por WABA necesita su fila `phone_number`.
