# Mide cuánto aguanta el gateway en el clúster local (CAMBIOS-GATEWAY-18, tarea 3). Antes: instalar.ps1 -Api -Proveedor.
#   .\k8s-local\carga\medir.ps1 capacidad      sube el ritmo contra una réplica hasta que falla o pasa de 10 ms
#   .\k8s-local\carga\medir.ps1 grande         muchos avisos de 3 MiB a la vez, con 50 normales por segundo: ¿el pod aguanta?
#   .\k8s-local\carga\medir.ps1 sostenida -Ritmo 200 -Dura 30m
#   .\k8s-local\carga\medir.ps1 caidas -Ritmo 100      quita una réplica, Redis, PostgreSQL y echo, de a uno
# -Ruta meta, proveedor o v1. Los límites de CPU y memoria del gateway son los de k8s/entrada.yaml.
# Solo toca el clúster local. Al terminar deja las réplicas y los límites por IP como estaban.
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('capacidad', 'grande', 'sostenida', 'caidas')][string]$Prueba,
    [ValidateSet('meta', 'proveedor', 'v1')][string]$Ruta = 'meta',
    [int]$Ritmo = 100, [string]$Dura = '20s',
    [int[]]$Ritmos = @(100, 200, 400, 600, 800, 1000, 1300, 1600, 2000),
    [int[]]$ALaVez = @(10, 50, 100, 200, 400)
)
$ErrorActionPreference = 'Stop'
$env:KUBECONFIG = Join-Path $HOME '.kube\fcc-gateway-local'
if (-not (Test-Path $env:KUBECONFIG)) { throw 'No hay clúster local: corre instalar.ps1 primero.' }
$ns = 'fcc-uat'
$k6 = 'grafana/k6:2.4.0'      # se carga antes con kind (ver README.md): el clúster no la descarga solo

function K { & kubectl -n $ns @args; if ($LASTEXITCODE -ne 0) { throw "Falló: kubectl $args" } }
function Ahora { [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() }
function Solo-Quedan([int]$n) { while (@(K get pods -l app=gateway-entrada -o name).Count -ne $n) { Start-Sleep 1 } }     # que terminen de salir los que sobran
function Replicas([int]$n) {
    K scale deployment/gateway-entrada --replicas=$n | Out-Null
    K rollout status deployment/gateway-entrada --timeout=120s | Out-Null
    Solo-Quedan $n
}
function Pods-Nuevos {
    K rollout restart deployment/gateway-entrada | Out-Null; K rollout status deployment/gateway-entrada --timeout=120s | Out-Null
    Solo-Quedan ([int](K get deployment/gateway-entrada -o 'jsonpath={.spec.replicas}'))
}
function Estado {
    # Memoria más alta de cada pod desde que arrancó, reinicios y por qué.
    foreach ($p in (K get pods -l app=gateway-entrada -o json | ConvertFrom-Json).items) {
        $c = @($p.status.containerStatuses)[0]
        $pico = if ($c.ready) { [math]::Round([double](K exec $p.metadata.name '--' cat /sys/fs/cgroup/memory.peak) / 1MB) } else { $null }
        $uso = if ($c.ready) { [math]::Round([double](K exec $p.metadata.name '--' cat /sys/fs/cgroup/memory.current) / 1MB) } else { $null }
        [pscustomobject]@{ Pod = $p.metadata.name; UsoMiB = $uso; PicoMiB = $pico; Reinicios = $c.restartCount; Motivo = $c.lastState.terminated.reason }
    }
}
function Iniciar-Carga([hashtable]$Valores) {
    K delete pod carga --ignore-not-found --now | Out-Null
    $env_ = @($Valores.Keys | ForEach-Object { @{ name = $_; value = [string]$Valores[$_] } })
    $env_ += @{ name = 'META_APP_SECRET'; valueFrom = @{ secretKeyRef = @{ name = 'gateway-secretos'; key = 'META_APP_SECRET' } } }
    $pod = @{
        apiVersion = 'v1'; kind = 'Pod'; metadata = @{ name = 'carga'; labels = @{ app = 'carga' } }
        spec = @{
            restartPolicy = 'Never'; automountServiceAccountToken = $false; enableServiceLinks = $false
            containers = @(@{
                name = 'k6'; image = $k6; imagePullPolicy = 'Never'; env = $env_
                args = @('run', '--quiet', '--no-usage-report', '--log-format', 'raw', '/guion/carga.js')
                volumeMounts = @(@{ name = 'guion'; mountPath = '/guion' })
            })
            volumes = @(@{ name = 'guion'; configMap = @{ name = 'carga' } })
        }
    }
    $pod | ConvertTo-Json -Depth 12 | kubectl -n $ns apply -f - | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo crear el pod de la carga' }
    K wait --for=condition=Ready pod/carga --timeout=60s | Out-Null
}
function Terminar-Carga {
    do { Start-Sleep 1; $f = K get pod carga -o 'jsonpath={.status.phase}' } while ($f -in 'Pending', 'Running')
    $lineas = @(K logs carga)
    $r = $lineas | Where-Object { $_ -like '@R *' } | Select-Object -Last 1
    if (-not $r) { $lineas | Select-Object -Last 15 | Write-Host; throw 'k6 no terminó bien' }
    [pscustomobject]@{ R = $r.Substring(3) | ConvertFrom-Json; Lineas = $lineas }
}
function Fila($r) {
    $extra = if ($r.gateway -and $r.directo) { [math]::Round($r.gateway.p99 - $r.directo.p99, 1) } else { $null }
    [pscustomobject]@{
        Ruta = $r.ruta; Ritmo = $r.ritmo; ALaVez = $r.aLaVez; Bien = $r.bien; Fallo = $r.fallo; SinMandar = $r.sinMandar; SinEntregar = $r.sinEntregar
        P50 = [math]::Round($r.gateway.p50, 1); P99 = [math]::Round($r.gateway.p99, 1); DirectoP99 = $(if ($r.directo) { [math]::Round($r.directo.p99, 1) }); AgregaP99 = $extra
    }
}

function Cpu {
    # Uso de CPU y cuántos turnos de 100 ms se quedó sin CPU por el límite del pod.
    $p = @(K get pods -l app=gateway-entrada -o name)[0]; $v = @{}
    foreach ($l in (K exec $p '--' cat /sys/fs/cgroup/cpu.stat)) { $k, $n = $l -split ' '; $v[$k] = [double]$n }
    $v
}
function Medir-Capacidad {
    Replicas 1; Pods-Nuevos
    Iniciar-Carga @{ RUTA = $Ruta; RITMO = 500; DURA = '300s' }; Terminar-Carga | Out-Null      # al principio .NET todavía compila y gasta el doble de CPU
    $malas = 0
    foreach ($n in $Ritmos) {
        $a = Cpu
        Iniciar-Carga @{ RUTA = $Ruta; RITMO = $n; DURA = $Dura }
        $f = Fila (Terminar-Carga).R
        $b = Cpu
        $f | Add-Member MsCpu ([math]::Round(($b.usage_usec - $a.usage_usec) / 1000 / [math]::Max(1, $f.Bien + $f.Fallo), 2))
        $f | Add-Member FrenadoPct ([math]::Round(100 * ($b.nr_throttled - $a.nr_throttled) / [math]::Max(1, $b.nr_periods - $a.nr_periods)))
        $f
        if ($f.Fallo -or $f.SinEntregar -or $f.SinMandar -gt $f.Bien * 0.01) { break }
        if ($f.AgregaP99 -gt 10) { $malas++ } else { $malas = 0 }
        if ($malas -eq 2) { break }      # una sola puede ser casualidad
    }
}
function Medir-Grande {
    Replicas 1
    foreach ($n in $ALaVez) {
        Pods-Nuevos
        Iniciar-Carga @{ RUTA = $Ruta; PESO = $(if ($Ruta -eq 'meta') { 3MB - 1KB } else { 1MB - 1KB }); A_LA_VEZ = $n; DURA = $Dura }
        $t = Terminar-Carga; $e = @(Estado)[0]
        $codigos = @($t.Lineas | Where-Object { $_ -match '^@F \d+ (\d+)' } | ForEach-Object { $x = $_ -split ' '; if ($x[2] -eq '0') { "k6 $($x[4])" } else { $x[2] } } | Group-Object | ForEach-Object { "$($_.Name): $($_.Count)" }) -join ', '
        Fila $t.R | Select-Object ALaVez, Bien, Fallo, @{ n = 'Codigos'; e = { $codigos } }, SinEntregar, P50, P99,
            @{ n = 'NormalBien'; e = { $t.R.normalBien } }, @{ n = 'NormalFallo'; e = { $t.R.normalFallo } }, @{ n = 'NormalP99'; e = { [math]::Round($t.R.normales.p99) } }, @{ n = 'PicoMiB'; e = { $e.PicoMiB } }, @{ n = 'Reinicios'; e = { $e.Reinicios } }, @{ n = 'Motivo'; e = { $e.Motivo } }
        if ($e.Reinicios) { break }
    }
}
function Medir-Sostenida {
    Replicas 1; Pods-Nuevos
    Iniciar-Carga @{ RUTA = $Ruta; RITMO = $Ritmo; DURA = $Dura }
    $t0 = Get-Date; $a = Cpu
    while ((K get pod carga -o 'jsonpath={.status.phase}') -eq 'Running') {
        $e = @(Estado)[0]; $b = Cpu
        $fr = 100 * ($b.nr_throttled - $a.nr_throttled) / [math]::Max(1, $b.nr_periods - $a.nr_periods); $a = $b
        Write-Host ('  min {0,4:n1}   uso {1} MiB   pico {2} MiB   reinicios {3}   frenado {4:n0} %' -f ((Get-Date) - $t0).TotalMinutes, $e.UsoMiB, $e.PicoMiB, $e.Reinicios, $fr)
        Start-Sleep 60
    }
    $t = Terminar-Carga
    # Cuántas llamadas de más de 100 ms hubo en cada minuto: dice si las lentas son del arranque o de todo el rato.
    $l = @($t.Lineas | Where-Object { $_ -match '^@L (\d+)' } | ForEach-Object { [long]($_ -split ' ')[1] })
    if ($l) { $i0 = ([DateTimeOffset]$t0).ToUnixTimeMilliseconds(); Write-Host ('  de más de 100 ms, por minuto: ' + (@($l | Group-Object { [math]::Max(0, [math]::Floor(($_ - $i0) / 60000)) } | Sort-Object { [int]$_.Name } | ForEach-Object { "min $($_.Name): $($_.Count)" }) -join ', ')) }
    Fila $t.R
}
function Medir-Caidas {
    Replicas 2
    $casos = [ordered]@{
        'una réplica'  = @({ $p = @(K get pods -l app=gateway-entrada -o name)[0]; K delete $p --force --grace-period=0 | Out-Null }, { })
        'Redis'        = @({ K scale deployment/gateway-redis --replicas=0 | Out-Null }, { K scale deployment/gateway-redis --replicas=1 | Out-Null })
        'PostgreSQL'   = @({ K scale statefulset/gateway-postgres --replicas=0 | Out-Null }, { K scale statefulset/gateway-postgres --replicas=1 | Out-Null })
        'echo'         = @({ K scale deployment/fcc-api --replicas=0 | Out-Null }, { K scale deployment/fcc-api --replicas=1 | Out-Null })
    }
    foreach ($caso in $casos.Keys) {
        Iniciar-Carga @{ RUTA = $Ruta; RITMO = $Ritmo; DURA = '75s' }
        Start-Sleep 15; $cae = Ahora; & $casos[$caso][0]
        Start-Sleep 20; $vuelve = Ahora; & $casos[$caso][1]
        $t = Terminar-Carga
        # Línea: @F|@L <momento> <código> <ms>. Cuenta desde la caída; "normal" es la última llamada fallida o de más de 100 ms.
        $ev = @($t.Lineas | Where-Object { $_ -match '^@[FL] (\d+) (\d+) (\d+)' } | ForEach-Object {
            $x = $_ -split ' '; [pscustomobject]@{ Tipo = $x[0]; T = [long]$x[1]; Codigo = $x[2]; Ms = [int]$x[3] } } | Where-Object { $_.T -ge $cae - 500 })
        $f = @($ev | Where-Object Tipo -EQ '@F')
        $fin = ($ev | Measure-Object T -Maximum).Maximum
        [pscustomobject]@{
            Caso = $caso; Enviados = $t.R.bien + $t.R.fallo; Fallidos = $f.Count
            Codigos = (@($f | Group-Object Codigo | ForEach-Object { "$($_.Name): $($_.Count)" }) -join ', ')
            SinEntregar = $t.R.sinEntregar; PeorMs = [math]::Round($t.R.gateway.max)
            VolvioA = [math]::Round(($vuelve - $cae) / 1000, 1); NormalA = $(if ($fin) { [math]::Round(($fin - $cae) / 1000, 1) } else { 0 })
        }
        K rollout status deployment/gateway-entrada --timeout=120s | Out-Null; K rollout status deployment/gateway-redis --timeout=120s | Out-Null
        K rollout status statefulset/gateway-postgres --timeout=120s | Out-Null; K rollout status deployment/fcc-api --timeout=120s | Out-Null
        Start-Sleep 5
    }
}

function Reponer($Que, $Campo, $Valor) {
    # Igual que antes, byte por byte: así instalar.ps1 puede volver a aplicar los archivos sin choques.
    $f = [IO.Path]::GetTempFileName()
    [IO.File]::WriteAllText($f, '[{"op":"replace","path":"/spec/template/spec/containers/0/' + $Campo + '","value":' + $Valor + '}]')
    kubectl -n $ns patch $Que --type=json "--patch-file=$f" | Out-Null
    Remove-Item $f
}
$envAntes = K get deployment/gateway-entrada -o 'jsonpath={.spec.template.spec.containers[0].env}'
$echoAntes = K get deployment/fcc-api -o 'jsonpath={.spec.template.spec.containers[0].resources}'
if ("$envAntes" -match 'Edge__MetaPerIpPerMinute') { throw 'Quedó a medias una medición anterior: corre instalar.ps1 y repite.' }

$canal = @'
insert into edge.tenant_edge (tenant_id, name, plan_code) values ('33333333-3333-3333-3333-333333333333', 'Negocio de carga', 'profesional') on conflict do nothing;
insert into edge.channel_binding (channel, id_type, external_id, tenant_id) values ('whatsapp', 'phone_number', '110000000000001', '33333333-3333-3333-3333-333333333333') on conflict do nothing;
'@
try {
    # Todo sale de un solo pod, o sea de una IP: sin esto se mediría el límite por IP y no el gateway.
    K set env deployment/gateway-entrada Edge__MetaPerIpPerMinute=100000000 Edge__ApiPerIpPerMinute=100000000 | Out-Null
    # echo no puede ser el freno.
    K set resources deployment/fcc-api "--limits=cpu=6,memory=4Gi" | Out-Null
    K rollout status deployment/fcc-api --timeout=120s | Out-Null
    K apply -f (Join-Path $PSScriptRoot 'red.yaml') | Out-Null
    K create configmap carga "--from-file=$(Join-Path $PSScriptRoot 'carga.js')" --dry-run=client -o json | kubectl -n $ns apply -f - | Out-Null
    K exec gateway-postgres-0 '--' psql -v ON_ERROR_STOP=1 -q -U postgres -d fcc -c $canal

    & "Medir-$Prueba" | Format-Table -AutoSize -Property * | Out-String -Width 220 | Write-Host
} finally {
    $ErrorActionPreference = 'Continue'
    kubectl -n $ns delete pod/carga configmap/carga networkpolicy/carga --ignore-not-found --now | Out-Null
    kubectl -n $ns scale deployment/gateway-redis deployment/fcc-api --replicas=1 | Out-Null
    kubectl -n $ns scale statefulset/gateway-postgres --replicas=1 | Out-Null
    kubectl -n $ns scale deployment/gateway-entrada --replicas=2 | Out-Null
    Reponer deployment/gateway-entrada env $envAntes
    Reponer deployment/fcc-api resources $echoAntes
}
