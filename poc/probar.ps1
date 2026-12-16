# Pruebas manuales del gateway FCC, una por una.
# Uso (desde la carpeta poc, con los contenedores corriendo):
#   . .\probar.ps1        <- fíjate en el punto y el espacio al inicio: carga las funciones
#   Ayuda                 <- lista lo que puedes probar
# Compatible con Windows PowerShell 5.1 y PowerShell 7.

Add-Type -AssemblyName System.Net.Http
$script:Http = New-Object System.Net.Http.HttpClient
$script:Http.Timeout = [TimeSpan]::FromSeconds(10)
$script:Root = $PSScriptRoot
$script:LB = 'http://localhost:8080'
# Secretos: se leen del archivo .env (no se sube a git). Ver crear-env.ps1.
. (Join-Path $PSScriptRoot 'env.ps1')
$script:Secrets = Read-DotEnv
$script:KeyA = $script:Secrets.DEMO_KEY_A
$script:KeyB = $script:Secrets.DEMO_KEY_B
$script:Tenants = @{ A = '11111111-1111-1111-1111-111111111111'; B = '22222222-2222-2222-2222-222222222222' }

function script:Enviar([string]$Method, [string]$Url, [string]$Body = $null, [hashtable]$Headers = @{}) {
    $req = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::new($Method)), $Url
    if ($Body) { $req.Content = New-Object System.Net.Http.StringContent $Body, ([Text.Encoding]::UTF8), 'application/json' }
    foreach ($k in $Headers.Keys) { [void]$req.Headers.TryAddWithoutValidation($k, [string]$Headers[$k]) }
    Write-Host ''
    Write-Host "-> $Method $Url" -ForegroundColor DarkGray
    foreach ($k in $Headers.Keys) { Write-Host "   $k`: $($Headers[$k])" -ForegroundColor DarkGray }
    if ($Body) { Write-Host "   cuerpo: $Body" -ForegroundColor DarkGray }
    try {
        $res = $script:Http.SendAsync($req).GetAwaiter().GetResult()
        $text = $res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    } catch {
        Write-Host "<- sin respuesta: $($_.Exception.Message)" -ForegroundColor Red
        Write-Host '   ¿Están encendidos los contenedores? Prueba: docker compose ps' -ForegroundColor Yellow
        return
    }
    $code = [int]$res.StatusCode
    $color = if ($code -lt 300) { 'Green' } elseif ($code -lt 500) { 'Yellow' } else { 'Red' }
    Write-Host "<- HTTP $code $($res.ReasonPhrase)" -ForegroundColor $color
    $json = $null
    try { $json = $text | ConvertFrom-Json } catch { }
    if ($json -and $json.backend) {
        Write-Host '   Llegó al backend. Cabeceras que puso el gateway:' -ForegroundColor Green
        $json.fcc.PSObject.Properties | ForEach-Object { Write-Host "     $($_.Name): $($_.Value)" }
        Write-Host "     traceparent: $($json.traceparent)"
    } elseif ($text) {
        Write-Host "   $text"
    }
    foreach ($h in 'Retry-After', 'RateLimit-Remaining') {
        $v = $null
        if ($res.Headers.TryGetValues($h, [ref]$v)) { Write-Host "   $h`: $($v -join ',')" -ForegroundColor Yellow }
    }
}

function script:Hmac([string]$Secret, [string]$Data) {
    $h = New-Object System.Security.Cryptography.HMACSHA256 (, [Text.Encoding]::UTF8.GetBytes($Secret))
    return $h.ComputeHash([Text.Encoding]::UTF8.GetBytes($Data))
}
function script:Hex([byte[]]$b) { return (($b | ForEach-Object { $_.ToString('x2') }) -join '') }

function script:Invoke-Sql([string]$Query) {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $Query | docker.exe compose -f "$script:Root\docker-compose.yml" exec -T postgres psql -v ON_ERROR_STOP=1 -q -U postgres -d fcc
    $ErrorActionPreference = $old
}

function script:Invoke-Compose([string[]]$Arguments) {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & docker.exe compose -f "$script:Root\docker-compose.yml" @Arguments 2>&1 | ForEach-Object { "$_" }
    $ErrorActionPreference = $old
}

# ---------------------------------------------------------------------------- pruebas

function Ver-Salud {
    <# Liveness y readiness de las dos réplicas. #>
    foreach ($p in 8081, 8082) {
        Enviar GET "http://localhost:$p/healthz"
        Enviar GET "http://localhost:$p/readyz"
    }
}

function Ver-Estado {
    <# Estado de la réplica que responda: versión de configuración, rutas, clientes, Redis, etc. #>
    Enviar GET "$script:LB/edge/status"
}

function Probar-Api {
    <# Llama a la API pública. Ejemplos: Probar-Api ; Probar-Api -Llave $KeyB ; Probar-Api -Llave '' #>
    param([string]$Llave = $script:KeyA, [string]$Ruta = '/v1/pedidos', [string]$TenantFalso = '')
    $h = @{}
    if ($Llave) { $h['X-Api-Key'] = $Llave }
    if ($TenantFalso) { $h['X-Fcc-Tenant-Id'] = $TenantFalso }
    Enviar GET "$script:LB$Ruta" $null $h
}

function Probar-Meta {
    <# Simula un mensaje de WhatsApp firmado por Meta. Ejemplos: Probar-Meta ; Probar-Meta -FirmaMala ; Probar-Meta -Waba 999 #>
    param([string]$Waba = '100000000000001', [string]$Texto = 'hola, quiero panadol', [switch]$FirmaMala)
    $body = '{"object":"whatsapp_business_account","entry":[{"id":"' + $Waba + '","changes":[{"field":"messages","value":{"metadata":{"phone_number_id":"1"},"messages":[{"id":"wamid.' + [guid]::NewGuid() + '","type":"text","text":{"body":"' + $Texto + '"}}]}}]}]}'
    $sig = if ($FirmaMala) { 'sha256=' + ('0' * 64) } else { 'sha256=' + (Hex (Hmac $script:Secrets.META_APP_SECRET $body)) }
    Enviar POST "$script:LB/webhooks/meta" $body @{ 'X-Hub-Signature-256' = $sig }
}

function Probar-Shopify {
    <# Simula un webhook de Shopify (HMAC base64). Ejemplo: Probar-Shopify ; Probar-Shopify -Alterar #>
    param([switch]$Alterar)
    $body = '{"id":1001,"total":"25.00"}'
    $sig = [Convert]::ToBase64String((Hmac $script:Secrets.SHOPIFY_SECRET_A $body))
    if ($Alterar) { $body = '{"id":1001,"total":"99999.00"}' }
    Enviar POST "$script:LB/hooks/conn_shopify_a" $body @{ 'X-Shopify-Hmac-Sha256' = $sig }
}

function Probar-Limite {
    <# El cliente B (plan esencial) tiene 5 llamadas por minuto a la API: la sexta debe dar 429. #>
    param([int]$Veces = 6)
    Write-Host "Enviando $Veces llamadas con la llave del cliente B (límite: 5 por minuto)..." -ForegroundColor Cyan
    1..$Veces | ForEach-Object { Enviar GET "$script:LB/v1/pedidos" $null @{ 'X-Api-Key' = $script:KeyB } }
}

function Crear-Llave {
    <# Crea una llave API nueva sin reiniciar nada. Ejemplo: Crear-Llave -Llave mi-llave -Cliente A #>
    param([Parameter(Mandatory)][string]$Llave, [ValidateSet('A', 'B')][string]$Cliente = 'A')
    $tid = $script:Tenants[$Cliente]
    Invoke-Sql "insert into edge.api_key values (encode(sha256('$Llave'), 'hex'), '$tid', 'cred-$Llave', true) on conflict do nothing;"
    Start-Sleep -Milliseconds 1500   # el gateway recarga en menos de 1 s; esperamos un poco más
    Write-Host "Llave '$Llave' creada para el cliente $Cliente. Pruébala con: Probar-Api -Llave $Llave" -ForegroundColor Green
}

function Desactivar-Llave {
    <# Desactiva una llave. Ejemplo: Desactivar-Llave -Llave mi-llave #>
    param([Parameter(Mandatory)][string]$Llave)
    Invoke-Sql "update edge.api_key set active = false where key_hash = encode(sha256('$Llave'), 'hex');"
    Start-Sleep -Milliseconds 1500   # el gateway recarga en menos de 1 s; esperamos un poco más
    Write-Host "Llave '$Llave' desactivada. Pruébala con: Probar-Api -Llave $Llave (debe dar 401)" -ForegroundColor Green
}

function Suspender-Cliente {
    <# Suspende o reactiva un cliente. Ejemplo: Suspender-Cliente -Cliente A ; Suspender-Cliente -Cliente A -Reactivar #>
    param([ValidateSet('A', 'B')][string]$Cliente = 'A', [switch]$Reactivar)
    $estado = if ($Reactivar) { 'active' } else { 'suspended' }
    Invoke-Sql "update edge.tenant_edge set status = '$estado' where tenant_id = '$($script:Tenants[$Cliente])';"
    Start-Sleep -Milliseconds 1500   # el gateway recarga en menos de 1 s; esperamos un poco más
    Write-Host "Cliente $Cliente $(if ($Reactivar) { 'reactivado' } else { 'suspendido' }). Prueba: Probar-Api ; Probar-Meta" -ForegroundColor Green
}

# ---------------------------------------------------------------------------- rutas

function Ver-Rutas {
    <# Rutas guardadas en Postgres y lo que cada réplica tiene publicado en YARP. #>
    Write-Host ''
    Write-Host 'Rutas en Postgres (tabla edge.route):' -ForegroundColor Cyan
    Invoke-Sql "select route_id, match_path, coalesce(array_to_string(match_methods, ','), 'todos') as metodos, auth_mode, cluster_id, enabled from edge.route order by route_id;"
    foreach ($p in 8081, 8082) {
        try {
            $s = $script:Http.GetStringAsync("http://localhost:$p/edge/status").GetAwaiter().GetResult() | ConvertFrom-Json
            Write-Host ("Réplica {0}: config v{1}, {2} rutas publicadas en YARP (republicadas en v{3})" -f $s.replica, $s.configVersion, $s.routes, $s.routesPublishedAtVersion) -ForegroundColor Green
            foreach ($e in @($s.excluded)) { if ($e) { Write-Host "   EXCLUIDA $($e.kind) '$($e.id)': $($e.error)" -ForegroundColor Yellow } }
        } catch { Write-Host "Réplica en puerto $p no responde" -ForegroundColor Red }
    }
}

function Crear-Ruta {
    <# Crea una ruta nueva SIN reiniciar y mide cuánto tarda en funcionar en las dos réplicas.
       Ejemplos: Crear-Ruta -Id api-v2 -Ruta '/v2/{**rest}'
                 Crear-Ruta -Id abierta -Ruta '/publico/{**rest}' -Auth none #>
    param([Parameter(Mandatory)][string]$Id, [Parameter(Mandatory)][string]$Ruta,
          [ValidateSet('api_key', 'none')][string]$Auth = 'api_key', [string]$Cluster = 'api')
    $t0 = Get-Date
    Invoke-Sql "insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values ('$Id', '$Cluster', '$Ruta', null, '$Auth', 'api');"
    $prueba = ($Ruta -replace '\{\*\*[^}]+\}', 'ping' -replace '\{[^}]+\}', 'x')
    $h = @{}; if ($Auth -eq 'api_key') { $h['X-Api-Key'] = $script:KeyA }
    $ok = @{ 8081 = $false; 8082 = $false }
    while (((Get-Date) - $t0).TotalSeconds -lt 15 -and -not ($ok[8081] -and $ok[8082])) {
        foreach ($p in 8081, 8082) {
            if ($ok[$p]) { continue }
            $req = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::Get), "http://localhost:$p$prueba"
            foreach ($k in $h.Keys) { [void]$req.Headers.TryAddWithoutValidation($k, $h[$k]) }
            try { $ok[$p] = [int]$script:Http.SendAsync($req).GetAwaiter().GetResult().StatusCode -eq 200 } catch { }
        }
        if (-not ($ok[8081] -and $ok[8082])) { Start-Sleep -Milliseconds 100 }
    }
    $ms = [int]((Get-Date) - $t0).TotalMilliseconds
    if ($ok[8081] -and $ok[8082]) {
        Write-Host "Ruta '$Id' ($Ruta) funcionando en gateway-a y gateway-b en $ms ms, sin reiniciar." -ForegroundColor Green
        Write-Host "Pruébala: Probar-Ruta $prueba" -ForegroundColor Green
    } else {
        Write-Host "La ruta no respondió 200 en 15 s (gateway-a: $($ok[8081]), gateway-b: $($ok[8082])). Revisa: Ver-Rutas" -ForegroundColor Yellow
    }
}

function Crear-RutaRota {
    <# Crea una ruta con un patrón inválido para YARP: debe quedar excluida sin afectar a las demás. #>
    Invoke-Sql "insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values ('ruta-rota', 'api', '/rota/{**todo}/{x}', null, 'none', 'api') on conflict do nothing;"
    Start-Sleep -Milliseconds 1500
    Write-Host "Ruta 'ruta-rota' creada con el patrón inválido '/rota/{**todo}/{x}' (el comodín ** solo puede ir al final)." -ForegroundColor Yellow
    Write-Host 'Mira cómo quedó excluida:  Ver-Rutas' -ForegroundColor Yellow
    Write-Host 'Comprueba que las demás siguen bien:  Probar-Api' -ForegroundColor Yellow
}

function Probar-Ruta {
    <# Llama a una ruta en cada réplica por separado. Ejemplo: Probar-Ruta /v2/ping ; Probar-Ruta /v2/ping -Llave '' #>
    param([Parameter(Mandatory)][string]$Ruta, [string]$Llave = $script:KeyA)
    $h = @{}; if ($Llave) { $h['X-Api-Key'] = $Llave }
    foreach ($p in 8081, 8082) { Enviar GET "http://localhost:$p$Ruta" $null $h }
}

function Desactivar-Ruta {
    <# Apaga una ruta sin borrarla (enabled = false). Ejemplo: Desactivar-Ruta api-v2 ; Desactivar-Ruta api-v2 -Activar #>
    param([Parameter(Mandatory)][string]$Id, [switch]$Activar)
    $v = if ($Activar) { 'true' } else { 'false' }
    Invoke-Sql "update edge.route set enabled = $v where route_id = '$Id';"
    Start-Sleep -Milliseconds 1500
    Write-Host "Ruta '$Id' $(if ($Activar) { 'activada' } else { 'desactivada: ahora debe responder 404' })." -ForegroundColor Green
}

function Borrar-Ruta {
    <# Borra una ruta de prueba. Ejemplo: Borrar-Ruta api-v2 ; Borrar-Ruta ruta-rota #>
    param([Parameter(Mandatory)][string]$Id)
    if ($Id -in 'meta-webhook', 'client-hooks', 'api-v1') {
        Write-Host "'$Id' es una ruta base de la prueba; no la borro. Usa Desactivar-Ruta si quieres apagarla." -ForegroundColor Yellow
        return
    }
    Invoke-Sql "delete from edge.route where route_id = '$Id';"
    Start-Sleep -Milliseconds 1500
    Write-Host "Ruta '$Id' borrada." -ForegroundColor Green
}

function Apagar {
    <# Apaga una pieza para simular una caída. Ejemplo: Apagar redis ; Apagar postgres ; Apagar gateway-a #>
    param([ValidateSet('redis', 'postgres', 'gateway-a', 'gateway-b', 'echo')][string]$Pieza)
    Invoke-Compose @('stop', $Pieza) | Out-Null
    Write-Host "$Pieza apagado. Prueba ahora: Probar-Api ; Ver-Estado. Para encenderlo: Encender $Pieza" -ForegroundColor Yellow
}

function Encender {
    <# Enciende una pieza apagada. Ejemplo: Encender redis #>
    param([ValidateSet('redis', 'postgres', 'gateway-a', 'gateway-b', 'echo')][string]$Pieza)
    Invoke-Compose @('start', $Pieza) | Out-Null
    Write-Host "$Pieza encendido." -ForegroundColor Green
}

function Ver-Logs {
    <# Últimas líneas del registro de una réplica. Ejemplo: Ver-Logs ; Ver-Logs gateway-b -Lineas 50 #>
    param([ValidateSet('gateway-a', 'gateway-b')][string]$Replica = 'gateway-a', [int]$Lineas = 20)
    Invoke-Compose @('logs', '--tail', "$Lineas", $Replica)
}

function Ayuda {
    Write-Host ''
    Write-Host 'Pruebas disponibles (escribe el nombre y pulsa Enter):' -ForegroundColor Cyan
    @(
        @('Ver-Salud',                         'liveness y readiness de las dos réplicas'),
        @('Ver-Estado',                        'versión de configuración, rutas, clientes, estado de Redis'),
        @('Probar-Api',                        'API pública con la llave del cliente A -> 200'),
        @("Probar-Api -Llave ''",              'sin llave -> 401'),
        @('Probar-Api -Llave inventada',       'llave que no existe -> 401'),
        @("Probar-Api -TenantFalso $($script:Tenants.B)", 'intenta hacerse pasar por B -> el gateway lo ignora'),
        @('Probar-Meta',                       'mensaje de WhatsApp bien firmado -> 200'),
        @('Probar-Meta -FirmaMala',            'firma falsa -> 401'),
        @('Probar-Meta -Waba 999',             'número de WhatsApp sin cliente -> 200 ignorado'),
        @('Probar-Shopify',                    'webhook de Shopify con HMAC -> 200'),
        @('Probar-Shopify -Alterar',           'alguien cambió el cuerpo -> 401'),
        @('Probar-Limite',                     '6 llamadas del cliente B -> la sexta da 429'),
        @('Crear-Llave -Llave mia -Cliente A', 'nueva llave sin reiniciar'),
        @('Desactivar-Llave -Llave mia',       'la llave deja de funcionar'),
        @('Suspender-Cliente -Cliente A',      'cliente suspendido (-Reactivar para volver)'),
        @('Ver-Rutas',                         'rutas en Postgres y lo que tiene publicado cada réplica'),
        @("Crear-Ruta -Id api-v2 -Ruta '/v2/{**rest}'", 'ruta nueva SIN reiniciar, mide el tiempo'),
        @('Probar-Ruta /v2/ping',              'llama a la ruta en cada réplica'),
        @('Crear-RutaRota',                    'ruta inválida: queda excluida, las demás siguen'),
        @('Desactivar-Ruta api-v2',            'apaga la ruta sin borrarla (-Activar para volver)'),
        @('Borrar-Ruta api-v2',                'borra una ruta de prueba'),
        @('Apagar redis',                     'simula caída (también postgres, gateway-a, gateway-b)'),
        @('Encender redis',                    'vuelve a encender la pieza'),
        @('Ver-Logs',                          'registro del gateway-a (o Ver-Logs gateway-b)')
    ) | ForEach-Object { Write-Host ('  {0,-58} {1}' -f $_[0], $_[1]) }
    Write-Host ''
}

Ayuda
