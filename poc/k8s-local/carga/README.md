# Medir el gateway en el clúster local

Mide el gateway, no FCC: `echo` contesta enseguida. Usa los límites de CPU y memoria de `k8s/entrada.yaml`. Resultados: [informe de carga](../../../docs/pruebas/informe-carga-gateway.md).

**Antes,** desde la carpeta `poc`, con el [clúster local](../README.md) instalado:

```powershell
.\k8s-local\instalar.ps1 -Kind C:\ruta\kind.exe -Api -Proveedor
docker pull grafana/k6:2.4.0
docker save --platform linux/amd64 -o k6.tar grafana/k6:2.4.0
C:\ruta\kind.exe load image-archive k6.tar --name fcc-gateway-local
Remove-Item k6.tar
```

**Medir:**

| Comando | Qué responde | Dura |
|---|---|---|
| `.\k8s-local\carga\medir.ps1 capacidad` | Cuántos avisos por segundo aguanta una réplica. `-Ruta proveedor` o `-Ruta v1` para las otras | 9 min |
| `.\k8s-local\carga\medir.ps1 grande` | Qué pasa con muchos avisos de 3 MiB a la vez, y con los normales mientras tanto | 4 min |
| `.\k8s-local\carga\medir.ps1 sostenida -Ritmo 500 -Dura 30m` | Si la memoria crece sin parar | 31 min |
| `.\k8s-local\carga\medir.ps1 caidas` | Qué se pierde al quitar una réplica, Redis, PostgreSQL o `echo` | 7 min |

- No uses la máquina para nada pesado mientras mide.
- Una medición a la vez. Si se interrumpe a la fuerza, corre `instalar.ps1` otra vez: repone los límites por IP y los recursos.
- `AgregaP99` es el p99 por el gateway menos el p99 directo a `echo`. `FrenadoPct` es el porcentaje de turnos de 100 ms en que el pod se quedó sin CPU por su límite.
- `SinEntregar` cuenta los `200` que no llegaron a `echo`. Tiene que ser siempre 0.
