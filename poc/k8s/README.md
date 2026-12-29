# Desplegar el gateway en el clúster de UAT

Guía para quien despliega. No hace falta conocer el código. Los comandos son para PowerShell y se corren desde la carpeta `poc`.

## Qué se instala

| Parte | Pods | Qué hace | Quién la llama |
|---|---|---|---|
| `gateway-entrada` | 2 | Recibe los mensajes de Meta y los pasa a FCC | Internet o la red interna, por el Ingress |
| `gateway-salida` | 1 | Lleva las llamadas de FCC al sistema de cada negocio | Solo FCC, en `http://gateway-salida:8083` |
| `gateway-postgres` y `gateway-redis` | 1 y 1 | Configuración y límites. Opcionales: puede darlos la empresa | Solo el gateway; en PostgreSQL, también FCC |
| `gateway-base` | Termina solo | Crea o actualiza la base | Nadie |

**Reglas que no se cambian:** `gateway-salida` nunca lleva Ingress ni `LoadBalancer`. La cola de entrada va apagada. En UAT van solo datos y credenciales de prueba: las credenciales de los negocios se guardan en la base.

## 1. Antes de empezar

- **Pregunta primero qué controlador de entrada usa el clúster.** Estos archivos están hechos para `ingress-nginx`, que [se retiró](https://www.kubernetes.io/blog/2025/11/11/ingress-nginx-retirement/) y está archivado desde el 24 de marzo de 2026: ya no recibe arreglos de seguridad. Con otro controlador cambian las anotaciones `nginx.ingress.kubernetes.io/...` de los `ingress*.yaml` (tamaño máximo, tiempos y registro) y las opciones de encabezados del paso 2.
- **De Infraestructura:** el espacio (*namespace*), el registro de imágenes, el dominio y su certificado, el nombre del Ingress y su espacio, la red de los pods del Ingress, y si la red del clúster aplica `NetworkPolicy`.
- **De FCC:** la dirección interna de su backend, su `WhatsApp:AppSecret` de UAT y si la consola entrará por el gateway.
- **El Ingress tiene que conservar la IP del cliente.** Con un balanceador de Azure suele hacer falta `externalTrafficPolicy: Local` en el controlador. Sin eso, todos los clientes comparten el mismo límite por IP.

## 2. Cambiar los valores

Busca `CAMBIAR` en `k8s/kustomization.yaml`, `k8s/uat.env`, `k8s/red.yaml` y `k8s/ingress.yaml` (y en `ingress-consola.yaml` e `ingress-api.yaml`, si los activas):

```powershell
Select-String -Path k8s\*.yaml, k8s\uat.env -Pattern 'CAMBIAR'
```

FCC tiene que poner en los pods de su backend las dos etiquetas que explica `red.yaml`. Sin ellas no llega a la salida ni a PostgreSQL.

**La API pública de FCC (`/v1`) va apagada.** Se enciende solo cuando FCC confirme que la tiene lista en su backend de UAT, porque queda abierta hacia afuera y quien valida todo es FCC:

1. En `k8s/uat.env`, `RUTAS_API=true`.
2. En `k8s/kustomization.yaml`, quita el `#` de `ingress-api.yaml`.
3. Repite el paso 5 completo, empezando por la base, y el paso 6 con `-Api`.

Para apagarla, deja los dos archivos como estaban, repite el paso 5 y borra su Ingress, porque quitarlo de la lista no lo borra: `kubectl -n $ns delete ingress gateway-api`.

`LIMITE_API_POR_IP` es el máximo de llamadas por minuto a `/v1` desde una IP **en cada pod** de la entrada: 600, o sea hasta 1 200 con dos. Para una prueba de carga desde una sola máquina, súbelo antes y regrésalo después.

**Los avisos de proveedores de WhatsApp (`/webhooks/proveedor`) van apagados.** Se encienden cuando FCC confirme que los recibe en su backend de UAT:

1. **Infraestructura tiene que permitir todos los encabezados** en el controlador de entrada. El proveedor puede mandar su token en uno con guion bajo o punto, y nginx los borra sin avisar. En `ingress-nginx` son `enable-underscores-in-headers: "true"` e `ignore-invalid-headers: "false"`, en su ConfigMap. **Afecta a todo lo que pase por ese controlador,** así que lo decide Infraestructura. Si los proveedores que se usen no mandan encabezados así, no hace falta.
2. En `k8s/uat.env`, `RUTAS_PROVEEDOR=true`.
3. Repite el paso 5 completo, empezando por la base, y el paso 6 con `-Proveedor`. El Ingress no cambia: `/webhooks` ya la incluye.

Para apagarlos, vuelve a `false` y repite el paso 5.

## 3. Construir y subir las imágenes

Usa el commit como etiqueta, la misma que pones en `kustomization.yaml`:

```powershell
$reg = 'registro.ejemplo.invalid'
$tag = git rev-parse --short HEAD
docker build --build-arg PROJECT=Fcc.Gateway -t "$reg/fcc-gateway:$tag" .
docker build -t "$reg/fcc-gateway-base:$tag" db
docker push "$reg/fcc-gateway:$tag"
docker push "$reg/fcc-gateway-base:$tag"
```

## 4. Crear las contraseñas en el clúster

Copia la plantilla, reemplaza cada `cambia-esto` y crea el secreto. `secretos.env` no se sube a git; bórralo al terminar y guarda los valores en el gestor de contraseñas de la empresa.

```powershell
$ns = 'fcc-uat'
Copy-Item k8s\secretos.env.example k8s\secretos.env
notepad k8s\secretos.env
kubectl -n $ns create secret generic gateway-secretos --from-env-file=k8s\secretos.env
```

El certificado del dominio va en otro secreto, con el nombre que dice `secretName` en `k8s/ingress.yaml`. Si Infraestructura no lo crea por su cuenta:

```powershell
kubectl -n $ns create secret tls gateway-uat-tls --cert=ruta\certificado.crt --key=ruta\clave.key
```

## 5. Desplegar, en este orden

**Reglas de red, PostgreSQL y Redis:**

```powershell
kubectl apply -k k8s -l 'etapa in (config,datos)'
kubectl -n $ns rollout status statefulset/gateway-postgres --timeout=180s
```

**No te saltes el segundo comando al actualizar:** cambiar cualquier valor de `uat.env` reinicia también el PostgreSQL del clúster, y la base tiene que esperarlo. Los datos no se borran. Si PostgreSQL lo da la empresa, ese comando no hace falta. La base `PGDATABASE` ya tiene que existir y estar vacía.

**La base. Va siempre antes del gateway, también al actualizar:**

```powershell
kubectl -n $ns delete job gateway-base --ignore-not-found
kubectl apply -k k8s -l 'etapa in (config,base)'
kubectl -n $ns wait --for=condition=complete job/gateway-base --timeout=180s
kubectl -n $ns logs job/gateway-base
```

Tiene que terminar en `Base lista`. **Si no, no sigas.** Un `WARNING: sin superusuario...` es normal en un PostgreSQL administrado.

**El gateway:**

```powershell
kubectl apply -k k8s -l 'etapa in (config,gateway)'
kubectl -n $ns rollout status deployment/gateway-entrada --timeout=180s
kubectl -n $ns rollout status deployment/gateway-salida --timeout=180s
```

## 6. Probar

```powershell
.\k8s\probar-uat.ps1 -Espacio $ns -Url https://gateway-uat.ejemplo.invalid
```

Tu máquina tiene que confiar en el certificado del dominio. Con la API pública encendida, agrega `-Api`; con los proveedores, `-Proveedor`. Tiene que terminar en `0 con falla`. Después, a mano:

| ✓ | Prueba | Resultado esperado |
|---|---|---|
| ☐ | FCC carga un negocio y un canal con el rol `fcc_edge_admin` ([contrato](../../docs/contrato-edge-fcc.md)) y se envía un mensaje a ese canal | Llega a FCC |
| ☐ | `kubectl -n $ns delete pod <una de las gateway-entrada>` mientras se envían mensajes | Ninguno se pierde y el pod vuelve solo |
| ☐ | Desde un pod sin las etiquetas de FCC, llamar a `http://gateway-salida:8083/healthz` | No conecta. Si conecta, el clúster no aplica `NetworkPolicy`: avisa a Infraestructura |
| ☐ | FCC busca un cliente por la salida | Encuentra el dato en el sistema de prueba |

## Actualizar a otra versión

Repite los pasos 3, 5 y 6 con la etiqueta nueva. Para volver a la anterior, pon su etiqueta y aplica solo el gateway: las migraciones no borran datos ni columnas.

Para cambiar una contraseña, actualiza el secreto, repite el paso 5 y reinicia los pods, porque no se enteran solos. La de `PGPASSWORD`, con el PostgreSQL del clúster, se cambia además dentro de PostgreSQL:

```powershell
kubectl -n $ns rollout restart deployment/gateway-entrada deployment/gateway-salida
```

## Si algo falla

| Qué se ve | Qué revisar |
|---|---|
| `ImagePullBackOff` | La etiqueta, el registro y el permiso del clúster para leerlo |
| `CreateContainerConfigError` | Falta el secreto `gateway-secretos` o una de sus claves |
| Pod en `Running` pero `0/1` | `/readyz` da `no_config`: no llega a PostgreSQL, la contraseña no coincide o no se corrió `gateway-base` |
| `401 invalid_signature` en todos los mensajes | `META_APP_SECRET` no es igual al de FCC |
| `200`, pero el mensaje no llega a FCC | El canal no está registrado: queda como `orphan_channel` en `edge.traffic_log` |
| `503` a Meta | FCC no responde en 5 segundos: revisa `FCC_URL` |
| Desde afuera falla todo, y por dentro todo está bien | El dominio no llega al controlador, o tu máquina no confía en el certificado |
| `404` en `/v1` | Falta `RUTAS_API=true` y repetir la base, o falta activar `ingress-api.yaml` |
| `413 body_too_large` en `/v1` | El cuerpo pasa de 128 KiB. FCC acepta hasta 64 KiB |
| `503 large_bodies_busy` | Hay más de 100 MiB en cuerpos grandes a la vez en esa réplica. Si pasa con tráfico normal, agrega réplicas |
| `404` en `/webhooks/proveedor` | Falta `RUTAS_PROVEEDOR=true` y repetir la base, o la clave no es `prov-` y 32 caracteres hexadecimales. Si está bien, es la respuesta de FCC |
| `401` en `/webhooks/proveedor` | Lo responde FCC. Revisa que el Ingress no borre el encabezado del token |
| `429` en `/v1` en una prueba de carga | Una IP pasó de `LIMITE_API_POR_IP`, o es el límite de FCC. El del gateway responde sin cuerpo |
| `429` con poco tráfico | Todos cuentan como una IP: revisa `PROXIES_DE_CONFIANZA` y la IP del cliente en el Ingress |
| FCC no llega a la salida | Le faltan las etiquetas de `red.yaml`, o está en otro espacio |

```powershell
kubectl -n $ns get pods
kubectl -n $ns logs deployment/gateway-entrada --tail=50
kubectl -n $ns describe pod <nombre>
```
