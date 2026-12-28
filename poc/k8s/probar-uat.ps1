# Prueba rápida del gateway en el clúster, después de desplegarlo. No cambia nada y no muestra contraseñas.
#   .\probar-uat.ps1 -Espacio fcc-uat
#   .\probar-uat.ps1 -Espacio fcc-uat -Url https://gateway-uat.midominio.com     (también revisa lo que se ve desde afuera)
#   Agrega -Api si RUTAS_API=true: revisa la API pública de FCC (/v1). Sin -Api, revisa que esté cerrada.
#   Agrega -Proveedor si RUTAS_PROVEEDOR=true: lo mismo con los avisos de proveedores de WhatsApp (/webhooks/proveedor).
# Necesita kubectl conectado al clúster, con permiso para port-forward y para leer el secreto gateway-secretos.
# Usa los puertos 18080 y 18083 de esta máquina. Compatible con Windows PowerShell 5.1 y PowerShell 7.
param([Parameter(Mandatory)][string]$Espacio, [string]$Url, [switch]$Api, [switch]$Proveedor)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$http = New-Object System.Net.Http.HttpClient
$http.Timeout = [TimeSpan]::FromSeconds(10)
$script:Bien = 0; $script:Mal = 0

function Revisar($Que, $Ok, $Detalle) {
    if ($Ok) { $script:Bien++; Write-Host "  [OK]    $Que" -ForegroundColor Green }
    else { $script:Mal++; Write-Host "  [FALLA] $Que  $Detalle" -ForegroundColor Red }
}
function Llamar($Metodo, $Direccion, $Cuerpo, $Firma) {
    $m = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::new($Metodo)), $Direccion
    if ($Cuerpo) { $m.Content = New-Object System.Net.Http.StringContent $Cuerpo, ([Text.Encoding]::UTF8), 'application/json' }
    if ($Firma) { [void]$m.Headers.TryAddWithoutValidation('X-Hub-Signature-256', $Firma) }
    try {
        $r = $http.SendAsync($m).GetAwaiter().GetResult()
        $t = $r.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $j = $null; try { $j = $t | ConvertFrom-Json } catch { }
        return [pscustomobject]@{ Codigo = [int]$r.StatusCode; Json = $j }
    } catch { return [pscustomobject]@{ Codigo = 0; Json = $null } }
}

$ErrorActionPreference = 'Continue'   # kubectl escribe avisos en la salida de error
Write-Host "`nPods en $Espacio" -ForegroundColor Cyan
foreach ($d in @(@('gateway-entrada', 2), @('gateway-salida', 1))) {
    $listos = [int](kubectl -n $Espacio get deployment $d[0] -o 'jsonpath={.status.readyReplicas}')
    Revisar "$($d[0]): $($d[1]) listos" ($listos -ge $d[1]) "listos: $listos"
}
$tipo = kubectl -n $Espacio get service gateway-salida -o 'jsonpath={.spec.type}'
Revisar 'La salida es interna (ClusterIP)' ($tipo -eq 'ClusterIP') "es $tipo"

$tuneles = @()
try {
    foreach ($s in 'gateway-entrada 18080:8080', 'gateway-salida 18083:8083') {
        $n, $p = $s -split ' '
        $tuneles += Start-Process kubectl -ArgumentList "-n $Espacio port-forward service/$n $p" -PassThru -WindowStyle Hidden
    }
    $E = 'http://127.0.0.1:18080'; $S = 'http://127.0.0.1:18083'
    $limite = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $limite -and ((Llamar GET "$E/healthz").Codigo -ne 200 -or (Llamar GET "$S/healthz").Codigo -ne 200)) { Start-Sleep -Milliseconds 500 }
    # Si otro programa usa el puerto, port-forward termina y las respuestas serían de ese programa.
    if ($tuneles | Where-Object { $_.HasExited }) { throw 'No se pudo abrir el túnel: revisa los permisos y que los puertos 18080 y 18083 estén libres.' }

    Write-Host "`nConfiguración" -ForegroundColor Cyan
    foreach ($x in @(@('Entrada', $E, 'ingress'), @('Salida', $S, 'egress'))) {
        $r = Llamar GET "$($x[1])/readyz"
        Revisar "$($x[0]) lista" ($r.Codigo -eq 200) "$($r.Codigo) $($r.Json.status)"
        # No llamarla $e: PowerShell no distingue mayúsculas y borraría $E, la dirección de la entrada.
        $estado = (Llamar GET "$($x[1])/edge/status").Json
        Revisar "$($x[0]) con el rol correcto y sin elementos excluidos" ($estado.role -eq $x[2] -and $estado.lastReload.ok -and $estado.lastReload.excludedCount -eq 0) "rol $($estado.role), excluidos: $($estado.excluded | ConvertTo-Json -Compress)"
        Revisar "$($x[0]) recibe los avisos de PostgreSQL" ([bool]$estado.listenConnected) ''
        if ($x[2] -eq 'ingress') {
            Revisar 'Hay rutas cargadas' ($estado.routes -ge 2) "rutas: $($estado.routes)"
            Revisar 'Redis responde' (-not $estado.rateLimitDegraded) 'límites contados por réplica'
        } else { Revisar 'La salida tiene la clave de servicio de FCC' ($estado.serviceKeys -ge 1) '' }
    }

    Write-Host "`nSeguridad" -ForegroundColor Cyan
    $aviso = '{"object":"page","entry":[{"id":"prueba-sin-registrar"}]}'
    $r = Llamar POST "$E/webhooks/meta" $aviso ('sha256=' + ('0' * 64))
    Revisar 'Firma falsa de Meta: 401' ($r.Codigo -eq 401) $r.Codigo
    $b64 = kubectl -n $Espacio get secret gateway-secretos -o 'jsonpath={.data.META_APP_SECRET}'
    if ($b64) {
        $mac = New-Object System.Security.Cryptography.HMACSHA256 (, [Convert]::FromBase64String($b64))
        $firma = 'sha256=' + (($mac.ComputeHash([Text.Encoding]::UTF8.GetBytes($aviso)) | ForEach-Object { $_.ToString('x2') }) -join '')
        $r = Llamar POST "$E/webhooks/meta" $aviso $firma
        Revisar 'Firma correcta, página sin registrar: 200 y no llega a FCC' ($r.Codigo -eq 200) $r.Codigo
    } else { Revisar 'Leer META_APP_SECRET para firmar un aviso' $false 'falta el permiso o la clave' }
    Revisar 'Verificación de Meta con clave falsa: 403' ((Llamar GET "$E/webhooks/meta?hub.mode=subscribe&hub.verify_token=falsa").Codigo -eq 403) ''
    $r = Llamar POST "$E/v1/prueba" ('x' * 200KB)
    if ($Api) { Revisar '/v1 encendida, y un cuerpo de 200 KiB no pasa: 413' ($r.Codigo -eq 413 -and $r.Json.error -eq 'body_too_large') "$($r.Codigo) (404: falta RUTAS_API=true y repetir el Job de la base)" }
    else { Revisar '/v1 apagada: 404' ($r.Codigo -eq 404) "$($r.Codigo) (si RUTAS_API=true, repite con -Api)" }
    $r = Llamar POST "$E/webhooks/proveedor/prov-$('0' * 32)" ('x' * 2MB)
    if ($Proveedor) {
        Revisar '/webhooks/proveedor encendida, y un cuerpo de 2 MiB no pasa: 413' ($r.Codigo -eq 413 -and $r.Json.error -eq 'body_too_large') "$($r.Codigo) (404: falta RUTAS_PROVEEDOR=true y repetir el Job de la base)"
        Revisar '/webhooks/proveedor con una clave mal formada: 404' ((Llamar POST "$E/webhooks/proveedor/otra-cosa" '{}').Codigo -eq 404) ''
    } else { Revisar '/webhooks/proveedor apagada: 404' ($r.Codigo -eq 404) "$($r.Codigo) (si RUTAS_PROVEEDOR=true, repite con -Proveedor)" }
    Revisar 'La entrada no atiende /salida: 404' ((Llamar GET "$E/salida/erp/x").Codigo -eq 404) ''
    Revisar 'Salida sin clave de servicio: 401' ((Llamar GET "$S/salida/erp/x").Codigo -eq 401) ''

    if ($Url) {
        Write-Host "`nDesde afuera: $Url" -ForegroundColor Cyan
        $Url = $Url.TrimEnd('/')
        Revisar 'Llega al gateway (firma falsa: 401)' ((Llamar POST "$Url/webhooks/meta" $aviso ('sha256=' + ('0' * 64))).Codigo -eq 401) ''
        $grande = '{"object":"page","relleno":"' + ('x' * 2MB) + '"}'
        Revisar 'Acepta envíos de 2 MB (401 por la firma, no 413)' ((Llamar POST "$Url/webhooks/meta" $grande ('sha256=' + ('0' * 64))).Codigo -eq 401) ''
        $r = Llamar POST "$Url/v1/prueba" ('x' * 200KB)
        if ($Api) {
            Revisar '/v1 llega al gateway (cuerpo de 200 KiB: 413)' ($r.Codigo -eq 413 -and $r.Json.error -eq 'body_too_large') "$($r.Codigo) (404: falta ingress-api.yaml)"
            Revisar 'FCC atiende /v1/openapi.json: 200' ((Llamar GET "$Url/v1/openapi.json").Codigo -eq 200) ''
        } else { Revisar '/v1 cerrado: 404' ($r.Codigo -eq 404) $r.Codigo }
        foreach ($ruta in '/edge/status', '/Edge/status', '/salida/erp/x', '/healthz') {
            $c = (Llamar GET "$Url$ruta").Codigo
            Revisar "$ruta cerrado: 404" ($c -eq 404) $c
        }
    }
} finally { foreach ($t in $tuneles) { if (-not $t.HasExited) { Stop-Process -Id $t.Id -Force } } }

Write-Host "`nResultado: $($script:Bien) OK, $($script:Mal) con falla" -ForegroundColor $(if ($script:Mal) { 'Red' } else { 'Green' })
if (-not $Url) { Write-Host 'Falta revisar lo que se ve desde afuera: repite con -Url.' -ForegroundColor Yellow }
exit $(if ($script:Mal) { 1 } else { 0 })
