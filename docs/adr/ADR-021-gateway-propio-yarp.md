# ADR-021 · Gateway propio de FCC sobre YARP, con entrada y salida

| Campo | Valor |
|---|---|
| Estado | **Propuesta** (borrador para revisión) |
| Fecha | 2026-12-14 |
| Dueños | Arquitectura y Seguridad |
| Decidir antes de | Mes 1 |
| Relacionadas | ADR-003 (broker), ADR-006 (nada se confirma sin guardarse), ADR-011 (AWS propio), ADR-016 (multi-tenant con RLS), ADR-017 (plataforma abierta), ADR-022 (identidad propia OIDC) |
| SPECs que la implementan | SPEC-008 (entrada), SPEC-009 (ingreso durable), SPEC-020 (salida), SPEC-031 (API pública), SPEC-032 (webhooks), SPEC-041 (tráfico en portales) |
| Fuente | Plan de Producto FCC v1.2, sección «Gateway: entrada, salida y registro» |

---

## 1. Contexto

FCC es un SaaS multi-tenant. Todo el tráfico entre la plataforma y el exterior tiene que cumplir cuatro cosas, en las dos direcciones:

1. **Saber de qué cliente (tenant) es** cada llamada.
2. **Aplicar los límites del plan** de ese cliente.
3. **Seguir un mensaje de punta a punta**: desde WhatsApp hasta el sistema del cliente y de vuelta.
4. **Dejar registro** de cada llamada para soporte, salud por cliente y auditoría, sin frenar el tráfico.

Hay dos direcciones con naturalezas distintas:

- **Entrada** (exterior → FCC): webhooks de Meta (WhatsApp, Messenger, Instagram), API pública REST v1, widget web y SDK móvil (WebSocket).
- **Salida** (FCC → exterior): conectores hacia el ERP, la tienda, la pasarela o el CRM de cada cliente, y webhooks salientes firmados.

El plan v1.2 asigna al grupo «Gateway e ingesta» tanto responsabilidades de proxy (TLS, tenant, límites, correlación, registro) como de dominio (firma, inbox, idempotencia, debounce, adjuntos, traducción de canal). Esta ADR fija **la frontera** entre ambas para evitar que el gateway se vuelva un componente con estado y un cuello de botella (riesgo listado en el plan).

## 2. Decisión

### D1. Servicio propio en .NET 10 sobre YARP

- Se construye desde cero un servicio **`Fcc.Gateway`** en .NET 10 usando **YARP** (proxy inverso de código abierto de Microsoft) para el modo de entrada.
- No reutiliza ni modifica el gateway corporativo de Farsiman; solo aprovecha la experiencia del equipo con YARP.
- Corre en la cuenta de AWS de FCC (ADR-011), detrás de **AWS WAF + Application Load Balancer**, que terminan TLS público y filtran ataques comunes.
- **Sin estado local**: todo estado compartido vive en Redis (contadores de límites) o PostgreSQL (configuración). Cualquier réplica atiende cualquier llamada.
- **Mínimo 2 réplicas en zonas de disponibilidad distintas** por cada modo.

### D2. Frontera de responsabilidades

| Responsabilidad | Gateway (YARP) | Servicio de ingesta (SPEC-009) | Núcleo |
|---|:---:|:---:|:---:|
| Terminar TLS interno, límites de tamaño y tiempo | ✔ | | |
| Resolver el tenant | ✔ | | |
| Validar firma de Meta (`X-Hub-Signature-256`) | ✔ | | |
| Verificación de suscripción de Meta (`hub.challenge`) | ✔ | | |
| Límites del plan (rate limiting) | ✔ | | |
| Asignar / propagar correlación (`traceparent`) | ✔ | ✔ propaga | ✔ propaga |
| Registro de tráfico (metadatos, cuerpo opcional) | ✔ | | |
| Guardar el webhook de Meta antes del 200 (ADR-006), en una cola durable | ✔ | | |
| Idempotencia por id de mensaje (`wamid`, etc.) | | ✔ | |
| Debounce por contacto, turno agrupado | | ✔ | |
| Adjuntos a S3, notas de voz a transcripción | | ✔ | |
| Traducción canónico ↔ canal | | ✔ (entrada) / Salida SPEC-012 | |
| Autorización de negocio (qué recurso puede tocar) | | | ✔ |

Regla: **el gateway no conoce el dominio**. Lee, como máximo, los campos mínimos para resolver el tenant (ver D3). Si una regla necesita entender una conversación, un contacto o una orden, no va en el gateway.

*** (`CAMBIOS-GATEWAY-12.md`).** Guardar antes del 200 era de la ingesta y pasa al gateway: así un mensaje no se pierde ni llega tarde aunque FCC esté caído o lento.

- El gateway guarda el envío de Meta tal como llegó en una cola durable (RabbitMQ en la prueba de concepto) y responde 200 solo cuando la cola confirma. Si no confirma, 503 y Meta reintenta.
- La regla de arriba se mantiene. Además de los campos de D3, lee el id del cliente **solo** para que sus mensajes vayan siempre a la misma cola y lleguen en orden. No lo registra.
- La ingesta conserva la idempotencia, los adjuntos y la traducción.
- Los mensajes que FCC rechace van a una cola de fallidos y **no se borran solos** (Rubén, 2026-12-22).
- En AWS se decidirá entre RabbitMQ administrado y SQS. Para el gateway solo cambia la clase detrás de `IColaEntrada`.
- **Estado:** guardar en la cola está hecho y apagado por defecto (AV-24). Mientras esté apagada, el 200 lo sigue dando FCC. La entrega desde la cola (rol `delivery`, D6) y el reenvío de fallidos también están hechos (AV-25 y AV-26). Antes de encenderla con FCC, faltan los pendientes de FCC de `CAMBIOS-GATEWAY-12.md` y repetir la prueba de punta a punta con la cola encendida (AV-07 pasó el 2026-12-23 sin ella).

### D3. Resolución del tenant según el tipo de tráfico

| Tráfico | Cómo se identifica | Dónde se valida |
|---|---|---|
| API pública REST v1 | Token JWT de OAuth2 *client credentials* emitido por la identidad de FCC (ADR-022). El claim `tenant_id` manda. | Gateway valida firma (JWKS en caché), emisor, audiencia y expiración. **Cambio 2026-12-26 (`CAMBIOS-GATEWAY-15.md`):** la valida FCC. Su token no trae la empresa, y el gateway deja pasar `/v1` con un límite por IP y de tamaño. |
| Widget web / SDK móvil | Clave pública de publicación del punto de contacto + validación de `Origin` permitido + token de sesión de corta vida emitido por FCC. | Gateway. |
| Webhooks de Meta | **No traen credencial del tenant**: Meta llama a un endpoint único por app. El tenant se resuelve con `entry[].id` (WABA / página / cuenta IG) → `channel_binding` → `tenant_id`. | Gateway: valida la firma HMAC-SHA256 con el *app secret* sobre el cuerpo crudo, luego resuelve el tenant. |
| Avisos de proveedores de WhatsApp (2026-12-28, `CAMBIOS-GATEWAY-16.md`) | Una clave por canal en la ruta, y la firma o el token del proveedor. El gateway no resuelve el tenant. | FCC: solo él conoce el token de cada canal. El gateway limita por IP y tamaño. |
| Interno (servicios FCC) | mTLS o red privada + identidad de servicio. | Gateway / security groups. |

Consecuencias de D3:

- Para Meta, el gateway **debe leer el cuerpo completo** (con límite de tamaño, ver SPEC-008) para validar la firma. Es aceptable: los payloads de Meta son pequeños.
- Si un mismo POST de Meta trae `entry` de varios tenants (caso raro), el gateway lo registra como `tenant_id = multi`, aplica el límite global de la app y la ingesta lo separa por entrada.
- Un `entry[].id` sin `channel_binding` se responde 200 (para que Meta no reintente indefinidamente), se descarta y se alerta como «canal huérfano».
- El gateway **elimina** cualquier encabezado `X-Fcc-*` que venga del exterior y escribe los suyos (`X-Fcc-Tenant-Id`, `X-Fcc-Route`, `X-Fcc-Credential-Id`). Los servicios internos solo aceptan esos encabezados desde la red del gateway.

### D4. Límites del plan distribuidos

- Los contadores viven en **Redis (ElastiCache)**, no en memoria: con 2+ réplicas un limitador local multiplicaría el límite real.
- Algoritmo: *token bucket* o ventana deslizante por `(tenant, familia de ruta)`; los valores salen del plan del tenant (SPEC-015).
- **Si Redis no responde**: se pasa a un limitador local por réplica con límite = plan / número de réplicas (*fail-open degradado*), con métrica y alerta. Nunca se corta todo el tráfico por una falla de Redis.
- **Camino rápido sin Redis (hallazgo de la prueba de concepto, 2026-12-14)**: si en cada llamada se espera a que el cliente de Redis reconecte, cada una tarda ~1 s más con Redis caído. Por eso, si `IsConnected` es falso o Redis falló en los últimos 5 s, se usa el límite local sin consultar Redis, y cada consulta a Redis tiene un tope de 100 ms. Medido: de ~1000 ms a 1–3 ms por llamada con Redis caído.
- Los webhooks de Meta **no se rechazan con 429** por límite de plan del tenant (se perderían mensajes del cliente final): se marcan como «sobre límite», se registran y se dejan pasar. El límite de plan sobre mensajes se aplica como presupuesto y alerta (coherente con «presupuestos con alertas, no cortes»). Sí se aplica un límite global de protección por IP / app.

### D5. Configuración en PostgreSQL con caché

- Rutas, *clusters*, credenciales por cliente (hash), `channel_binding` y límites por plan viven en PostgreSQL, en un esquema `edge`.
- El gateway implementa un `IProxyConfigProvider` propio que **carga en memoria** y recarga por `LISTEN/NOTIFY` y, como respaldo, consulta periódica (30 s).
- **Last-known-good**: si PostgreSQL no está disponible, el gateway sigue con la última configuración válida. Nunca hay una consulta a la base en el camino de cada llamada.
- **Recarga de rutas sin reinicio (problema conocido del equipo con YARP).** En experiencias anteriores, una ruta nueva no se reconocía hasta reiniciar el proceso. Las causas habituales, y cómo se evitan aquí:

  | Causa | Cómo se evita en FCC |
  |---|---|
  | El proveedor devuelve la misma instancia de `IProxyConfig` o no cancela el `ChangeToken` de la configuración **anterior** | Cada publicación crea una instancia nueva con su propio `CancellationTokenSource`; primero se reemplaza la referencia y después se cancela el token viejo. |
  | YARP **rechaza la actualización completa** si una sola ruta o cluster es inválido (`ClusterId` inexistente, `RouteId` duplicado, patrón de ruta inválido) y sigue con la configuración vieja, solo con un log de error | Antes de publicar, cada ruta y cluster se valida por separado con `IConfigValidator`; los inválidos se excluyen individualmente, se marcan en la base y se alerta. Las rutas válidas se publican igual. |
  | La ruta se registró en memoria en **una sola réplica** (por ejemplo, con una llamada a una API de administración) y las demás nunca se enteraron | No existe registro de rutas en memoria. La única fuente es PostgreSQL; **cada réplica** escucha `NOTIFY` y además consulta la versión de configuración cada 30 s. |
  | Se perdió la conexión de `LISTEN` y nadie lo notó | Reconexión automática con recarga completa al reconectar y métrica `gateway_config_version` por réplica para detectar réplicas desfasadas. |

### D9. Alta de clientes sin rutas nuevas

Para que conectar un cliente nunca dependa de recargar rutas:

- **Las rutas de YARP son pocas, estáticas y por familia de tráfico**, no por cliente: `/webhooks/meta`, `/v1/**`, `/widget/**` y `/hooks/{connectionId}` (webhooks entrantes de sistemas de clientes, ver D10). Cambian solo con una versión del producto.
- **Un cliente nuevo es solo datos**: su registro en `tenant_edge`, sus `channel_binding`, sus credenciales y su plan. Esos datos se cargan en diccionarios en memoria que se reemplazan de forma atómica, sin tocar la configuración de YARP.
- **La salida tampoco usa clusters de YARP por cliente** (ver D6): el destino se resuelve por conexión en cada llamada.
- Resultado: dar de alta, suspender o cambiar de plan a un cliente se refleja en todas las réplicas en ≤ 5 s, sin reinicio ni despliegue, aunque la recarga de rutas de YARP fallara.

### D10. Compatible con cualquier cliente al conectarse

FCC no puede pedirle a cada cliente que cambie cómo autentica sus sistemas. El gateway trae **estrategias configurables por conexión**, elegidas desde el portal, sin código:

**Entrada (sistemas del cliente → FCC)**

| Estrategia | Uso típico |
|---|---|
| OAuth2 *client credentials* (JWT de la identidad de FCC) | Opción recomendada para la API pública. |
| API key en encabezado (hash en la base, nunca en claro) | Sistemas que no soportan OAuth2. |
| Firma HMAC configurable: encabezado, algoritmo (SHA-256 / SHA-1), codificación (hex / base64), qué se firma (cuerpo, o marca de tiempo + cuerpo) y tolerancia de tiempo | Webhooks de Shopify, Odoo, pasarelas de pago, etc. |
| Token en encabezado o *query* + lista de IP permitidas | Sistemas antiguos sin firma. |
| mTLS con certificado del cliente | Clientes con requisitos de seguridad altos (plan Empresa). |

Los webhooks entrantes de sistemas de clientes llegan a `/hooks/{connectionId}`; el `connectionId` resuelve el tenant y la estrategia de verificación.

**Salida (FCC → sistemas del cliente)**

| Estrategia | Uso típico |
|---|---|
| API key en encabezado o *query* | ERPs y tiendas comunes. |
| Basic | Sistemas antiguos. |
| Bearer estático | Tokens de larga vida. |
| OAuth2 *client credentials* con obtención y caché del token y renovación antes de vencer | APIs modernas. |
| Firma HMAC de la llamada | Sistemas que exigen firma. |
| mTLS con certificado de FCC por cliente | Bancos, pasarelas, plan Empresa. |
| CA propia del cliente (certificados internos) | Sistemas con certificados no públicos; **nunca** se desactiva la validación TLS. |

Además:
- **IP de salida fija**: la salida sale por NAT Gateway con IP elásticas fijas y publicadas, para que el cliente las agregue a su firewall.
- **El gateway no transforma el negocio**: el mapeo de campos, JSON / XML / SOAP y la traducción a los contratos estándar son del conector (SPEC-018, SPEC-034). El gateway transporta, autentica, limita y registra.
- Agregar una estrategia nueva es código del producto (una clase que implementa `IInboundVerifier` o `IOutboundAuthenticator`), nunca código de un cliente específico.
- **Excepción a RLS**: el gateway necesita resolver el tenant *antes* de conocerlo. Las tablas del esquema `edge` se leen con un rol de solo lectura con acceso transversal, auditado. Ninguna tabla de datos de negocio es accesible para ese rol. Requiere visto bueno del DBA (ADR-016).

### D6. Modo de salida

- Mismo código base (`Fcc.Gateway`), **despliegue separado** con rol `egress`, para que entrada y salida escalen y fallen de forma independiente.
- **Tercer rol, `delivery` (2026-12-22, AV-25):** mismo binario en su propio contenedor. Toma los webhooks de Meta de la cola (D2) y los entrega a FCC. No publica rutas, solo salud y estado.
- La salida **no usa el ruteo estático de YARP**: los destinos son dinámicos por tenant y conector. Se usa `HttpClient` con `Microsoft.Extensions.Http.Resilience` (o `IHttpForwarder` de YARP para el reenvío) con:
  - Credenciales del cliente inyectadas desde **AWS Secrets Manager** (caché con TTL corto), nunca visibles para el conector.
  - **Reintentos solo** en GET y HEAD, o cuando la llamada lleva `Idempotency-Key` **y el sistema del negocio la reconoce** (`reconoce_idempotencia` en su conexión, apagado por defecto). Lo demás solo se reintenta si no se pudo abrir la conexión, porque no llegó nada: un sistema que ignora la clave crearía dos pedidos (2026-12-23, AV-27).
  - *Circuit breaker* por `(tenant, destino)`.
  - *Bulkhead*: límite de concurrencia y pool de conexiones por tenant, para que un ERP lento no agote el gateway para los demás.
  - Tiempos máximos por contrato y operación.
- **Protección SSRF** (obligatoria por el conector REST sin código, SPEC-034):
  - Bloqueo de rangos privados, loopback, link-local y `169.254.169.254` / `fd00:ec2::254` (metadatos de AWS).
  - Validación **después de resolver DNS** y fijando la IP resuelta para la conexión (contra *DNS rebinding*).
  - Lista de hosts permitidos por tenant, configurada en su conector.
  - Solo HTTPS hacia sistemas de clientes, salvo el sistema de prueba de FCC.
- Los webhooks salientes (SPEC-032) salen por este modo, firmados con HMAC por suscripción.

### D7. Registro de tráfico sin bloquear

- Cada llamada genera un registro: `tenant_id`, dirección, ruta o contrato, aplicación / credencial, `traceparent`, código, latencia, tamaños, reintentos, y cuerpo opcional según plan.
- Flujo: `Channel<T>` acotado en memoria → lote → **SQS** → consumidor → tabla `edge.traffic_log` particionada por día + cuerpos en **S3** cifrados (SSE-KMS) con retención por plan.
- **Enmascarado antes de encolar**: tarjetas (PAN), documentos de identidad y datos de salud. El cuerpo crudo sin enmascarar nunca sale del proceso del gateway.
- Si el canal se llena o SQS falla, **se descarta el registro, no la llamada**, con contador de descartes y alerta.
- **El registro de tráfico no es la fuente de facturación.** El consumo facturable sale de eventos durables del outbox (SPEC-012, SPEC-028). El registro solo sirve para soporte, salud y auditoría operativa.
- **Excepción**: el cuerpo de los webhooks salientes se guarda siempre (independiente del plan), porque el reenvío desde el portal (SPEC-041) lo necesita.

### D8. Correlación

- Estándar **W3C Trace Context** (`traceparent`, `tracestate`) con OpenTelemetry.
- Si la llamada entrante trae `traceparent`, se conserva como enlace (*span link*) y el gateway inicia su propia traza; no se confía en trazas externas como padre.
- Se propaga por HTTP interno, por el broker (extensión `traceparent` de CloudEvents) y hacia el servicio de IA.
- Toda traza y métrica lleva la etiqueta `tenant_id` (SPEC-007).

## 3. Alternativas consideradas

| Alternativa | Por qué se descarta como pieza principal |
|---|---|
| **AWS API Gateway** | Trae claves y límites por cliente, pero no cubre la salida, cobra por millón de llamadas y no guarda cuerpos de forma útil para soporte. |
| **Kong / APISIX** | Muchas funciones, pero el equipo no los conoce y suman operación (plugins en Lua, base propia). |
| **Envoy** | Muy capaz, pero configuración y extensiones fuera del stack .NET del equipo. |
| **Reutilizar el gateway corporativo de Farsiman** | Viola ADR-015: FCC es independiente y no toca sistemas internos. |
| **Que cada servicio haga su propia autenticación, límites y registro** | Duplica lógica, rompe la vista unificada de tráfico y la correlación de punta a punta. |

**AWS WAF sí se usa**, delante del gateway.

## 4. Consecuencias

**Positivas**
- Una sola puerta, con la misma identidad de tenant, límites, correlación y registro para todo el tráfico.
- El gateway es parte del producto: el registro alimenta el portal de plataforma y el admin de cada cliente.
- Stack conocido (.NET, YARP), sin licencias.

**Negativas / costos**
- El equipo opera y mantiene un componente crítico propio: hay que probar caídas de réplica en carga (SPEC-029).
- La lectura del cuerpo para validar la firma de Meta añade latencia y memoria en esa ruta.
- El rol transversal de lectura sobre `edge` es una excepción a RLS que hay que auditar.
- La protección SSRF y la idempotencia de salida añaden trabajo a SPEC-020 y SPEC-034 que no estaba explícito en el plan.
- Las estrategias de autenticación configurables (D10) suman trabajo a SPEC-008 (entrada) y SPEC-020 (salida), y cada una necesita pruebas propias.
- Las IP de salida fijas tienen costo de NAT Gateway por zona.

## 5. Preguntas abiertas

1. ¿Entrada y salida como dos despliegues del mismo binario (recomendado) o un solo despliegue con dos modos?
2. ¿EKS o ECS para el gateway? (depende de ADR-011).
3. Algoritmo de límites: *token bucket* o ventana deslizante; granularidad de las familias de ruta.
4. ¿El widget usa SignalR del núcleo pasando por YARP (WebSocket proxy) o un endpoint propio?
5. Retención de cuerpos en S3 por plan (Esencial / Profesional / Empresa).
6. ¿Qué estrategias de D10 entran en el MVP (iteraciones 1 a 3) y cuáles quedan para la iteración 4? Propuesta: JWT, API key y HMAC en el MVP; mTLS y token + IP en la iteración 4.
7. Presupuesto de latencia: se propone ≤ 10 ms p99 de sobrecosto del gateway (sin cuerpo) y ≤ 250 ms p99 para el ack completo a Meta (gateway + inbox).

## 6. Aprobación

| Rol | Nombre | Fecha | Decisión |
|---|---|---|---|
| Arquitectura | | | |
| Seguridad | | | |
| DBA (excepción RLS en `edge`) | | | |
