# Probar los archivos de Kubernetes en tu máquina

Instala el gateway en un clúster local con los mismos archivos y el mismo orden de la [guía de UAT](../k8s/README.md). No necesita FCC, nube ni registro de imágenes: `echo` hace de FCC. Solo lleva datos y claves de prueba, y solo se ve desde tu máquina.

## Qué hace falta

- Docker Desktop encendido, con unos 4 GB de memoria libres, y Git para Windows (trae `openssl`).
- [`kind` v0.33.0](https://github.com/kubernetes-sigs/kind/releases/tag/v0.33.0): baja `kind-windows-amd64` y renómbralo a `kind.exe`. La primera vez se descargan unos 530 MB de imágenes.
- El puerto 8443 libre. No choca con el stack de `docker compose`.

## Usarlo

Desde la carpeta `poc`:

```powershell
.\k8s-local\instalar.ps1 -Kind C:\ruta\kind.exe
powershell -File .\k8s-local\probar.ps1
```

Tiene que terminar en `0 con falla`. Con `-Api` y `-Proveedor` en los dos, se prueban esas rutas encendidas; sin ellos, vuelven a quedar apagadas. Repetir `instalar.ps1` actualiza el gateway sin borrar los datos.

Para usar `kubectl` con este clúster, en esa misma ventana:

```powershell
$env:KUBECONFIG = "$HOME\.kube\fcc-gateway-local"
kubectl -n fcc-uat get pods
```

**Si `probar.ps1` da 8 fallas, todas en la parte de afuera,** es que Windows no resuelve `gateway.localhost`; depende de la red. Compruébalo con `Resolve-DnsName gateway.localhost`. `curl.exe` sí llega siempre: `curl.exe -k https://gateway.localhost:8443/healthz` tiene que dar `404`.

**Medir carga y caídas:** [carga/README.md](carga/README.md).

**Los encabezados con guion bajo o punto** se pierden con el controlador como viene. Para probar con las dos opciones de la guía:

```powershell
kubectl -n ingress-nginx patch configmap ingress-nginx-controller --patch-file k8s-local\ingress-nginx\encabezados.yaml
```

**Borrarlo todo,** también sus datos:

```powershell
C:\ruta\kind.exe delete cluster --name fcc-gateway-local
```

## Lo que esto no prueba

La red, el dominio, el certificado, el registro de imágenes y el controlador de entrada reales. `ingress-nginx` está archivado desde el 24 de marzo de 2026 y no recibe arreglos de seguridad: aquí sirve porque nada sale de la máquina.
