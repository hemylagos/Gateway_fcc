# Informe: carga y caídas del gateway

`CAMBIOS-GATEWAY-18.md`, tarea 3. Medido el 2026-12-29 con el código de `0a5294b`, y repetidas la capacidad y los avisos grandes con el arreglo (AV-38). La media hora y las caídas se midieron **antes** del arreglo. Se repite con [`poc/k8s-local/carga`](../../poc/k8s-local/carga/README.md).

## Resumen

- **Una réplica atiende 500 avisos por segundo** y agrega entre 4 y 6 ms en el p99 (meta: 10 ms o menos). Entre 700 y 900 depende de la corrida. A 1 200 ya no cumple la meta, pero tampoco falló ninguno.
- **La memoria no crece:** media hora a 500 por segundo, 899 277 avisos, 0 fallos, unos 94 MiB.
- **Solo se rechazan avisos si se cae FCC,** y con `503`, para que quien envía reintente. Quitar una réplica, Redis o PostgreSQL no hizo fallar ninguno.
- **Ningún `200` fue de un aviso que no llegó,** en más de un millón de avisos.
- **Problema encontrado y corregido:** 200 avisos de 3 MiB a la vez tumbaban el pod. Con el arreglo no se cae ni con 400: los que sobran reciben `503`. La capacidad con avisos normales no empeoró.
- **Un pod recién arrancado es lento** durante sus primeros minutos.

## Cómo se midió

- **Una sola máquina:** portátil con Intel i7-12700H y 32 GB; Docker Desktop 29.7.2 con 15,5 GB; clúster `kind` con Kubernetes 1.35.8. La carga, el gateway y `echo` comparten esa máquina. **Sirve para comparar versiones y orientar; no reemplaza la medición en UAT.**
- Gateway con los límites de `k8s/entrada.yaml`: 1 CPU y 750 MiB por réplica. Carga con k6 2.4.0, desde dentro del clúster, sin pasar por el controlador de entrada.
- `echo` hace de FCC y contesta enseguida. Los tiempos no incluyen lo que tarde FCC.
- Los límites por IP se subieron solo durante la medición, porque toda la carga sale de una IP.
- «Agrega» es el p99 por el gateway menos el p99 directo a `echo`, medidos a la vez.
- Cada `200` se comprobó con la respuesta de `echo` a esa misma llamada: su traza y el tamaño que recibió.

## 1. Capacidad de una réplica (RNF-01 y RNF-03)

Avisos de Meta firmados de 1 KB, 30 s por escalón, después de 5 minutos de calentamiento:

| Avisos por segundo | p50 | p99 | Agrega (p99) | CPU por aviso | Fallos |
|---|---|---|---|---|---|
| 300 | 1,6 ms | 4,7 ms | **2,9 ms** | 1,29 ms | 0 |
| 500 | 1,3 ms | 7,9 ms | **5,9 ms** | 1,04 ms | 0 |
| 500, otra vez | 1,3 ms | 5,7 ms | **3,8 ms** | 1,03 ms | 0 |
| 700 | 1,1 ms | 41,3 ms | 39,6 ms | 0,90 ms | 0 |
| 700, otra vez | 1,1 ms | 9,2 ms | **7,1 ms** | 0,85 ms | 0 |
| 900 | 1,0 ms | 7,3 ms | **5,5 ms** | 0,77 ms | 0 |
| 1 200 | 1,0 ms | 215,9 ms | 213,6 ms | 0,67 ms | 0 |

No se buscó el ritmo en que empieza a fallar: a 1 200 por segundo todavía no falló ninguno.

**Las otras rutas,** en corridas de 10 s y con solo 30 s de calentamiento, así que son menos firmes:

| Ruta | 300/s | 500/s | 700/s | 900/s | Fallos |
|---|---|---|---|---|---|
| `/webhooks/proveedor` | 25,8 ms | 9,2 ms | 9,0 ms | 307 ms | 0 |
| `/v1` | 29,6 ms | 8,7 ms | 29,4 ms | 8,0 ms | 0 |

El valor de 300 es alto por el arranque: fue siempre el primer escalón, con el doble de CPU por aviso.

**Arranque en frío.** En la media hora sostenida, 4 878 avisos pasaron de 100 ms en el primer minuto y 311 en el minuto 4; en los otros, ninguno. Es .NET, que optimiza el código mientras atiende, con el tope de 1 CPU. Con menos calentamiento, 500 por segundo dio entre 6 y 14 ms. En la práctica, al actualizar o al reponer una réplica con mucho tráfico habrá unos minutos más lentos, sin pérdidas.

## 2. Media hora sostenida

Una réplica, 500 avisos por segundo. Es la mitad, o algo más, del ritmo más alto que cumplió la meta (900).

| Avisos | Fallos | p50 | p99 | Memoria | Reinicios |
|---|---|---|---|---|---|
| 899 277 | 0 | 1,5 ms | 23 ms, con el arranque incluido | 90 a 94 MiB desde el minuto 4; máximo 116 MiB | 0 |

k6 no alcanzó a mandar 724 avisos (0,08 %); no llegaron al gateway.

## 3. Muchos avisos de 3 MiB a la vez (pendiente de AV-21)

### Antes del arreglo

Una réplica recién arrancada, de 10 a 15 s por fila. «Tope» son los 750 MiB del pod.

| A la vez | Atendidos | Fallidos | p50 | Memoria máxima | Qué pasó |
|---|---|---|---|---|---|
| 10 | 197 | 0 | 0,5 s | 308 MiB | Bien |
| 25 | 236 | 0 | 0,9 s | 425 MiB | Bien |
| 50 | 276 | 0 | 1,7 s | 657 MiB | Bien, con poco margen |
| 100 | 205 | 0 | 5,4 s | Tope | Sin margen |
| 150 | 95 | 74 | 15,4 s | Tope | Falla casi la mitad |
| 200 | 0 | 506 | 3,3 s | Tope | **El pod se cae** (`OOMKilled`) y luego Kubernetes lo saca |

Son **dos límites distintos**:
1. **Memoria.** `ReadBodyAsync` junta el cuerpo en un búfer que va creciendo y después lo copia a un arreglo: por momentos, un aviso ocupa hasta el triple.
2. **Disco temporal.** Además guarda otra copia en `/tmp` para reenviarla. `/tmp` tiene un tope de 64 MiB en `entrada.yaml`, unos 21 avisos de 3 MiB. Al pasarlo, Kubernetes saca el pod: `Usage of EmptyDir volume "tmp" exceeds the limit "64Mi"`. Lo revisa cada cierto tiempo, por eso en las filas cortas de 25 a 150 no llegó a pasar. **Con una ráfaga más larga puede pasar desde unos 25 a la vez.**

Un aviso normal pesa pocos KB, así que es un caso raro. Pero el cuerpo se lee **antes** de comprobar la firma: cualquiera que conozca la dirección puede provocarlo sin tener claves.

### El arreglo (AV-38)

1. **Una sola copia del cuerpo,** en memoria. Ya no se usa `/tmp`.
2. **Un tope de 100 MiB por réplica** (`Edge__LargeBodiesMiB`) para los cuerpos de más de 64 KiB: unos 33 de 3 MiB a la vez. Lo que pasa del tope recibe `503 large_bodies_busy` con `Retry-After: 5`. Los de hasta 64 KiB no cuentan para el tope, así que los grandes no lo agotan para los normales.
3. **128 KiB de espera por conexión.** Con solo los dos puntos anteriores, el pod se seguía cayendo: Linux guardaba hasta 385 MiB de datos que el gateway aún no había leído, y los contaba en la memoria del pod.
4. **Soltar el cuerpo al terminar.** Cada conexión abierta conservaba el último que había atendido.

### Después del arreglo

Una réplica recién arrancada, 15 s por fila, con 50 avisos normales por segundo a la vez:

| Grandes a la vez | Atendidos | `503` | Conexión cortada | Normales: bien / fallidos | Normales: p99 | Memoria máxima | Reinicios |
|---|---|---|---|---|---|---|---|
| 10 | 503 | 0 | 0 | 750 / 0 | 0,3 s | 241 MiB | 0 |
| 50 | 427 | 148 | 0 | 751 / 0 | 1,5 s | 576 MiB | 0 |
| 100 | 169 | 566 | 0 | 513 / 0 | 4,2 s | 461 MiB | 0 |
| 200 | 45 | 961 | 65 | 138 / **62** | 11,6 s | 423 MiB | **0** (antes se caía) |
| 400 | 120 | 712 | 177 | 102 / **67** | 17,2 s | 579 MiB | **0** |

Ningún `200` sin entregar. La capacidad con avisos normales de 1 KB, medida como en la sección 1, quedó igual dentro de lo que varía entre corridas:

| Avisos por segundo | Agrega (p99), antes | Agrega (p99), con el arreglo | Fallos |
|---|---|---|---|
| 300 | 2,9 ms | 1,9 ms | 0 |
| 500 | 5,9 y 3,8 ms | 3,5 y 5,5 ms | 0 |
| 700 | 39,6 y 7,1 ms | 5,6 ms | 0 |
| 900 | 5,5 ms | 18,8 ms | 0 |

**Lo que hay que saber:**
- **Con más de unos 33 grandes a la vez hay `503`,** donde antes, hasta 100, se atendían todos aunque sin margen de memoria. Es el precio de que el pod no se caiga. Meta reintenta.
- **Con 200 o más, también fallan avisos normales,** cerca de un tercio, y los demás tardan segundos: el pod agota su CPU. No se dan por recibidos, así que quien envía puede reintentar. Protege del reinicio, no de un ataque sostenido: para eso está el control de tráfico de la entrada del clúster.
- Un cliente lento podría ocupar el tope mandando los cuerpos a medias. Un controlador de entrada que junte el cuerpo antes de pasarlo, como hace `nginx` de fábrica, lo evita. Hay que comprobarlo en UAT.

## 4. Caídas con carga

Dos réplicas, 100 avisos por segundo durante 75 s, una corrida por caso. Cada pieza se quitó a los 15 s y volvió 20 s después; la réplica la repone Kubernetes.

| Qué se quitó | Avisos | Fallidos | Código | Peor demora en toda la corrida | Vuelta a la normalidad |
|---|---|---|---|---|---|
| Una réplica, sin aviso previo | 7 501 | **0** | — | 118 ms | No se notó |
| Redis | 7 501 | **0** | — | 168 ms | No se notó |
| PostgreSQL | 7 500 | **0** | — | 40 ms | No se notó |
| `echo` (hace de FCC) | 6 211 | 816 | `503` | 5 s | 3 s después de volver |

- «No se notó»: después de quitar la pieza no hubo ningún fallo ni ningún aviso de más de 100 ms.
- Sin FCC, cada aviso espera hasta 5 s antes del `503`. k6 mandó menos avisos en ese caso porque tenía muchos esperando.
- Sin PostgreSQL no se guarda el registro de tráfico de esos segundos; es lo previsto. Un pod que arranque en ese momento no recibe tráfico hasta que vuelva.
- Borrar un pod no es lo mismo que perder un nodo entero: eso queda para UAT.

## Recomendación para empezar

- **2 réplicas de 1 CPU y 750 MiB,** como ya está en `entrada.yaml`. Contar con **500 avisos por segundo en total**, no 1 000: si se cae una réplica, la otra tiene que poder con todo.
- **Pasar a 3 réplicas** si la hora pico esperada supera los 500 por segundo. Falta el dato: cuántos mensajes llegan en la hora pico.
- **Subir la CPU reservada de 100m a 500m** (`requests`). A 500 por segundo una réplica usa cerca de media CPU; con 100m reservados, un nodo ocupado puede no dársela. Queda a decisión de quien administra el clúster.
- Repetir `capacidad` en UAT con FCC real detrás: ahí el tiempo lo pondrá FCC.
