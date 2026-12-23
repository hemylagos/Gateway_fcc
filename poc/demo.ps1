# Demo de la prueba de concepto del gateway FCC.
# Requisito: docker compose up -d --build (desde la carpeta poc).
# Compatible con Windows PowerShell 5.1 y PowerShell 7.

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$client = New-Object System.Net.Http.HttpClient
$client.Timeout = [TimeSpan]::FromSeconds(10)

$LB = 'http://localhost:8080'
$A  = 'http://localhost:8081'
$B  = 'http://localhost:8082'
$ECO = 'http://localhost:8090'
# Secretos: se leen del archivo .env (no se sube a git). Ver crear-env.ps1.
. (Join-Path $PSScriptRoot 'env.ps1')
$Secrets = Read-DotEnv
# Sin estas claves docker compose no puede leer la configuración y la demo se cortaría a la mitad.
$faltan = @('FCC_SERVICE_KEY', 'ERP_SIM_KEY', 'FCC_EDGE_ADMIN_PASSWORD') | Where-Object { -not $Secrets[$_] }
if ($faltan) {
    Write-Host "Faltan en el .env: $($faltan -join ', ')." -ForegroundColor Red
    Write-Host 'Ejecuta .\crear-env.ps1 (agrega las que falten sin cambiar las demás). Luego sigue "Base creada antes del..." en el README, o recrea la base (borra sus datos):' -ForegroundColor Yellow
    Write-Host '  docker compose down -v; docker compose up -d --build' -ForegroundColor Yellow
    exit 1
}
$MetaSecret = $Secrets.META_APP_SECRET
$KeyA = $Secrets.DEMO_KEY_A
$KeyB = $Secrets.DEMO_KEY_B
$HookKey1 = $Secrets.HOOK_KEY_1
$HookKey2 = $Secrets.HOOK_KEY_2
$script:Pass = 0
$script:Fail = 0

function Send-Edge {
    param([string]$Method, [string]$Url, [string]$Body = $null, [hashtable]$Headers = @{})
    $req = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::new($Method)), $Url
    if ($Body) { $req.Content = New-Object System.Net.Http.StringContent $Body, ([Text.Encoding]::UTF8), 'application/json' }
    foreach ($k in $Headers.Keys) { [void]$req.Headers.TryAddWithoutValidation($k, [string]$Headers[$k]) }
    try {
        $res = $client.SendAsync($req).GetAwaiter().GetResult()
        $text = $res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $json = $null
        try { $json = $text | ConvertFrom-Json } catch { }
        if ($json.status -eq 'queued') { $json = Recibido-EnFcc $json }
        return [pscustomobject]@{ Status = [int]$res.StatusCode; Text = $text; Json = $json; Headers = $res.Headers }
    } catch {
        return [pscustomobject]@{ Status = 0; Text = $_.Exception.Message; Json = $null; Headers = $null }
    }
}

# Con la cola de entrada encendida, Meta recibe "queued" y el worker entrega después: se le pregunta a echo qué recibió.
function Recibido-EnFcc($Json) {
    $limite = (Get-Date).AddSeconds(5)
    do {
        try {
            $lista = $client.GetStringAsync("$ECO/_prueba/recibidos?traza=$($Json.traceId)").GetAwaiter().GetResult() | ConvertFrom-Json
            if ($lista) { return @($lista)[-1] }
        } catch { return $Json }     # echo está apagado
        Start-Sleep -Milliseconds 50
    } while ((Get-Date) -lt $limite)
    return $Json
}

function Hmac([string]$Secret, [string]$Data, [string]$Algo = 'sha256') {
    $key = [Text.Encoding]::UTF8.GetBytes($Secret)
    if ($Algo -eq 'sha1') { $h = New-Object System.Security.Cryptography.HMACSHA1 (, $key) }
    else { $h = New-Object System.Security.Cryptography.HMACSHA256 (, $key) }
    return $h.ComputeHash([Text.Encoding]::UTF8.GetBytes($Data))
}
function Hex([byte[]]$b) { return (($b | ForEach-Object { $_.ToString('x2') }) -join '') }

# Mensaje de WhatsApp: el tenant se resuelve por el número (phone_number_id); el WABA va en entry[].id.
function Meta-Body([string]$WabaId, [string]$PhoneId = '110000000000001', [string]$Text = 'hola, quiero panadol') {
    return '{"object":"whatsapp_business_account","entry":[{"id":"' + $WabaId + '","changes":[{"field":"messages","value":{"metadata":{"phone_number_id":"' + $PhoneId + '"},"messages":[{"id":"wamid.' + [guid]::NewGuid() + '","type":"text","text":{"body":"' + $Text + '"}}]}}]}]}'
}
function Meta-Headers([string]$Body) { return @{ 'X-Hub-Signature-256' = 'sha256=' + (Hex (Hmac $MetaSecret $Body)) } }

function B64Url([byte[]]$b) { return [Convert]::ToBase64String($b).TrimEnd('=').Replace('+', '-').Replace('/', '_') }
function New-Jwt([hashtable]$Claims, [string]$Alg = 'HS256', [string]$Key = $Secrets.JWT_DEV_SIGNING_KEY) {
    $h = B64Url ([Text.Encoding]::UTF8.GetBytes((@{ alg = $Alg; typ = 'JWT' } | ConvertTo-Json -Compress)))
    $p = B64Url ([Text.Encoding]::UTF8.GetBytes(($Claims | ConvertTo-Json -Compress)))
    if ($Alg -eq 'none') { return "$h.$p." }
    $mac = New-Object System.Security.Cryptography.HMACSHA256 (, [Text.Encoding]::UTF8.GetBytes($Key))
    return "$h.$p." + (B64Url ($mac.ComputeHash([Text.Encoding]::UTF8.GetBytes("$h.$p"))))
}
function Jwt-Claims([string]$Tenant = '11111111-1111-1111-1111-111111111111', [string]$Iss = 'fcc-dev', [int]$ExpIn = 600) {
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $from = [Math]::Min($now, $now + $ExpIn - 600)   # un token vencido también se emitió antes
    $c = @{ iss = $Iss; aud = 'fcc-api'; iat = $from; nbf = $from; exp = $now + $ExpIn; client_id = 'consola-demo' }
    if ($Tenant) { $c.tenant_id = $Tenant }
    return $c
}

function Psql([string]$Sql) {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $Sql | docker compose exec -T postgres psql -v ON_ERROR_STOP=1 -q -U postgres -d fcc | Out-Null
    $code = $LASTEXITCODE; $ErrorActionPreference = $old
    if ($code -ne 0) { throw "psql falló: $Sql" }
}

function Compose {
    # Windows PowerShell 5.1 trata el stderr de docker como error; aquí se ignora a propósito.
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & docker compose @args 2>&1 | Out-Null
    $ErrorActionPreference = $old
}

function Check([string]$Name, [bool]$Ok, [string]$Detail = '') {
    if ($Ok) { $script:Pass++; Write-Host "  [OK]   $Name" -ForegroundColor Green }
    else { $script:Fail++; Write-Host "  [FALLA] $Name  $Detail" -ForegroundColor Red }
}

function Section([string]$Title) { Write-Host ''; Write-Host "== $Title" -ForegroundColor Cyan }

# Espera a que ambas réplicas tengan configuración.
Section 'Arranque'
$deadline = (Get-Date).AddSeconds(60)
do {
    $ra = Send-Edge GET "$A/readyz"; $rb = Send-Edge GET "$B/readyz"
    if ($ra.Status -eq 200 -and $rb.Status -eq 200) { break }
    Start-Sleep -Milliseconds 500
} while ((Get-Date) -lt $deadline)
# El balanceador también: tras recrear los gateways tarda unos segundos en saber sus IP nuevas, y mientras tanto puede
# mandar a gateway-out, que responde 404 aquí. La entrada responde 403 a un verify_token incorrecto. Cinco seguidas: hay dos réplicas.
$seguidas = 0
while ($seguidas -lt 5 -and (Get-Date) -lt $deadline) {
    if ((Send-Edge GET "$LB/webhooks/meta?hub.mode=subscribe&hub.verify_token=malo").Status -eq 403) { $seguidas++ }
    else { $seguidas = 0; Start-Sleep -Milliseconds 500 }
}
Check 'Las dos réplicas están listas' ($ra.Status -eq 200 -and $rb.Status -eq 200) "$($ra.Status) / $($rb.Status)"

# ---------------------------------------------------------------------------
Section 'Meta: verificación y firma (CA-01 a CA-04)'
$r = Send-Edge GET "$LB/webhooks/meta?hub.mode=subscribe&hub.verify_token=$([uri]::EscapeDataString($Secrets.META_VERIFY_TOKEN))&hub.challenge=12345"
Check 'GET de verificación devuelve el challenge' ($r.Status -eq 200 -and $r.Text -eq '12345') $r.Text
$r = Send-Edge GET "$LB/webhooks/meta?hub.mode=subscribe&hub.verify_token=malo&hub.challenge=12345"
Check 'GET con verify_token incorrecto -> 403' ($r.Status -eq 403)

$body = Meta-Body '100000000000001'
$r = Send-Edge POST "$LB/webhooks/meta" $body (Meta-Headers $body)
Check 'Webhook firmado llega al backend con su tenant' ($r.Status -eq 200 -and $r.Json.fcc.'X-Fcc-Tenant-Id' -eq '11111111-1111-1111-1111-111111111111') $r.Text
Check 'El backend recibe traceparent y coincide con X-Correlation-Id' ($r.Json.traceparent -like "*$($r.Headers.GetValues('X-Correlation-Id') | Select-Object -First 1)*") $r.Json.traceparent

$r = Send-Edge POST "$LB/webhooks/meta" $body @{ 'X-Hub-Signature-256' = 'sha256=' + ('0' * 64) }
Check 'Firma inválida -> 401 y no se reenvía' ($r.Status -eq 401 -and $r.Json.error -eq 'invalid_signature') $r.Text

$orphan = Meta-Body '999999999999999' '999999999999999'
$r = Send-Edge POST "$LB/webhooks/meta" $orphan (Meta-Headers $orphan)
Check 'Canal sin vínculo -> 200 ignorado, no se reenvía' ($r.Status -eq 200 -and $r.Json.status -eq 'ignored' -and -not $r.Json.backend) $r.Text

# ---------------------------------------------------------------------------
Section 'WhatsApp por número, WABA solo sin número (acuerdo parte 3)'
# Dos empresas en el mismo WABA: el número decide. Se vincula un número de B dentro del WABA de A.
$sharedPhone = '4' + (Get-Random -Minimum 10000000000000 -Maximum 99999999999999)
Psql "insert into edge.channel_binding (channel, id_type, external_id, tenant_id) values ('whatsapp', 'phone_number', '$sharedPhone', '22222222-2222-2222-2222-222222222222');"
Start-Sleep -Seconds 2
$bs = Meta-Body '100000000000001' $sharedPhone
$r = Send-Edge POST "$LB/webhooks/meta" $bs (Meta-Headers $bs)
Check 'Mismo WABA de A, número de B -> llega como tenant B' ($r.Status -eq 200 -and $r.Json.fcc.'X-Fcc-Tenant-Id' -eq '22222222-2222-2222-2222-222222222222') $r.Text
Psql "delete from edge.channel_binding where external_id = '$sharedPhone';"
$acct = '{"object":"whatsapp_business_account","entry":[{"id":"100000000000001","changes":[{"field":"account_update","value":{"event":"VERIFIED_ACCOUNT"}}]}]}'
$r = Send-Edge POST "$LB/webhooks/meta" $acct (Meta-Headers $acct)
Check 'Evento sin número -> se resuelve por el WABA (tenant A)' ($r.Status -eq 200 -and $r.Json.fcc.'X-Fcc-Tenant-Id' -eq '11111111-1111-1111-1111-111111111111') $r.Text

# ---------------------------------------------------------------------------
Section 'Encabezados internos y API key (CA-05, CA-06)'
$r = Send-Edge GET "$LB/v1/contacts" $null @{ 'X-Api-Key' = $KeyA; 'X-Fcc-Tenant-Id' = '22222222-2222-2222-2222-222222222222' }
Check 'Un X-Fcc-Tenant-Id falso se descarta; manda la credencial' ($r.Json.fcc.'X-Fcc-Tenant-Id' -eq '11111111-1111-1111-1111-111111111111') $r.Text
$r = Send-Edge GET "$LB/v1/contacts" $null @{ 'X-Api-Key' = 'no-existe' }
Check 'API key inválida -> 401' ($r.Status -eq 401)

# ---------------------------------------------------------------------------
Section 'JWT en la API (RF-02, CA-05, CA-06)'
if (-not $Secrets.JWT_DEV_SIGNING_KEY) {
    Check 'JWT_DEV_SIGNING_KEY en el .env' $false 'agrega JWT_DEV_SIGNING_KEY al .env y recrea los gateways'
} else {
    $r = Send-Edge GET "$LB/v1/contacts" $null @{ 'Authorization' = 'Bearer ' + (New-Jwt (Jwt-Claims)); 'X-Fcc-Tenant-Id' = '22222222-2222-2222-2222-222222222222' }
    Check 'JWT válido -> 200 con el tenant del token; el X-Fcc-Tenant-Id falso se descarta' ($r.Status -eq 200 -and $r.Json.fcc.'X-Fcc-Tenant-Id' -eq '11111111-1111-1111-1111-111111111111' -and $r.Json.fcc.'X-Fcc-Credential-Id' -eq 'jwt:consola-demo') $r.Text
    $r = Send-Edge GET "$LB/v1/contacts" $null @{ 'Authorization' = 'Bearer ' + (New-Jwt (Jwt-Claims -ExpIn -600)) }
    Check 'JWT vencido -> 401 token_expired' ($r.Status -eq 401 -and $r.Json.error -eq 'token_expired') $r.Text
    $r = Send-Edge GET "$LB/v1/contacts" $null @{ 'Authorization' = 'Bearer ' + (New-Jwt (Jwt-Claims -Iss 'otro-emisor')) }
    Check 'JWT de otro emisor -> 401' ($r.Status -eq 401 -and $r.Json.error -eq 'invalid_token') $r.Text
    $r = Send-Edge GET "$LB/v1/contacts" $null @{ 'Authorization' = 'Bearer ' + (New-Jwt (Jwt-Claims -Tenant '')) }
    Check 'JWT sin tenant_id -> 401 missing_tenant' ($r.Status -eq 401 -and $r.Json.error -eq 'missing_tenant') $r.Text
    $r = Send-Edge GET "$LB/v1/contacts" $null @{ 'Authorization' = 'Bearer ' + (New-Jwt (Jwt-Claims) 'none') }
    Check 'JWT con alg=none -> 401' ($r.Status -eq 401) $r.Text
    $r = Send-Edge GET "$LB/v1/contacts" $null @{ 'Authorization' = 'Bearer ' + (New-Jwt (Jwt-Claims) 'HS256' 'clave-ajena-que-no-es-la-del-gateway-0123456789') }
    Check 'JWT firmado con otra clave -> 401' ($r.Status -eq 401) $r.Text
}

# ---------------------------------------------------------------------------
Section 'Cliente suspendido (CA-06 y acuerdo parte 3)'
Psql "update edge.tenant_edge set status = 'suspended' where tenant_id = '11111111-1111-1111-1111-111111111111';"
Start-Sleep -Seconds 2
$r = Send-Edge GET "$LB/v1/contacts" $null @{ 'X-Api-Key' = $KeyA }
Check 'API de un cliente suspendido -> 403 tenant_suspended' ($r.Status -eq 403 -and $r.Json.error -eq 'tenant_suspended') $r.Text
$bsus = Meta-Body '100000000000001'
$r = Send-Edge POST "$LB/webhooks/meta" $bsus (Meta-Headers $bsus)
Check 'WhatsApp de un suspendido -> se reenvía marcado suspended (no se pierde)' ($r.Status -eq 200 -and $r.Json.fcc.'X-Fcc-Tenant-Status' -eq 'suspended') $r.Text
Psql "update edge.tenant_edge set status = 'active' where tenant_id = '11111111-1111-1111-1111-111111111111';"
Start-Sleep -Seconds 2

# ---------------------------------------------------------------------------
Section 'Correcciones del documento de cambios (parte 1)'
$r = Send-Edge GET "$LB/edge/status"
Check '/edge/status cerrado en el balanceador -> 404' ($r.Status -eq 404) "$($r.Status)"
$r = Send-Edge GET "$LB/Edge/status"
Check '/Edge/status con mayúsculas también cerrado -> 404' ($r.Status -eq 404) "$($r.Status)"
$r = Send-Edge GET "$A/edge/status"
Check '/edge/status sigue disponible en la réplica' ($r.Status -eq 200) "$($r.Status)"
$foreignTrace = '0af7651916cd43dd8448eb211c80319c'
$bt = Meta-Body '100000000000001'
$h = Meta-Headers $bt; $h['traceparent'] = "00-$foreignTrace-b7ad6b7169203331-01"
$r = Send-Edge POST "$LB/webhooks/meta" $bt $h
$corr = $r.Headers.GetValues('X-Correlation-Id') | Select-Object -First 1
Check 'Un traceparent de afuera no se usa como padre: la traza es propia' ($r.Status -eq 200 -and $corr -and $corr -ne $foreignTrace -and $r.Json.traceparent -notlike "*$foreignTrace*") "correlación: $corr"
Start-Sleep -Seconds 2   # el registro se guarda por lotes, cada segundo
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
$filas = docker compose exec -T postgres psql -At -U postgres -d fcc -c "select count(*) from edge.traffic_log where trace_id = '$corr'" 2>$null
$ErrorActionPreference = $old
Check 'La llamada quedó en edge.traffic_log con su trace_id' ("$filas".Trim() -eq '1') "filas: $filas"

# ---------------------------------------------------------------------------
Section 'Webhooks de sistemas de clientes: HMAC y API key (CA-20, CA-21)'
$hook = '{"id":1001,"total":"25.00"}'
$sig = [Convert]::ToBase64String((Hmac $Secrets.SHOPIFY_SECRET_A $hook))
$r = Send-Edge POST "$LB/hooks/conn_shopify_a" $hook @{ 'X-Shopify-Hmac-Sha256' = $sig }
Check 'HMAC estilo Shopify (base64) aceptado' ($r.Status -eq 200 -and $r.Json.fcc.'X-Fcc-Tenant-Id' -eq '11111111-1111-1111-1111-111111111111') $r.Text
$r = Send-Edge POST "$LB/hooks/conn_shopify_a" ($hook + ' ') @{ 'X-Shopify-Hmac-Sha256' = $sig }
Check 'Cuerpo alterado -> 401' ($r.Status -eq 401)

$ts = [string][DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$sig = 'sha256=' + (Hex (Hmac $Secrets.GENERIC_SECRET_B "$ts.$hook"))
$r = Send-Edge POST "$LB/hooks/conn_generic_b" $hook @{ 'X-Signature' = $sig; 'X-Timestamp' = $ts }
Check 'HMAC genérico (hex, prefijo y marca de tiempo) aceptado' ($r.Status -eq 200) $r.Text
$old = [string]([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() - 900)
$sig = 'sha256=' + (Hex (Hmac $Secrets.GENERIC_SECRET_B "$old.$hook"))
$r = Send-Edge POST "$LB/hooks/conn_generic_b" $hook @{ 'X-Signature' = $sig; 'X-Timestamp' = $old }
Check 'Marca de tiempo vencida -> 401 stale_timestamp' ($r.Status -eq 401 -and $r.Json.error -eq 'stale_timestamp') $r.Text

$r1 = Send-Edge POST "$LB/hooks/conn_apikey_a" $hook @{ 'X-Api-Key' = $HookKey1 }
$r2 = Send-Edge POST "$LB/hooks/conn_apikey_a" $hook @{ 'X-Api-Key' = $HookKey2 }
Check 'Dos API keys activas aceptadas (rotación)' ($r1.Status -eq 200 -and $r2.Status -eq 200)
Psql "update edge.inbound_connection set key_hashes = array[encode(sha256(convert_to('$HookKey2','UTF8')),'hex')] where connection_id = 'conn_apikey_a';"
Start-Sleep -Seconds 2
$r1a = Send-Edge POST "$A/hooks/conn_apikey_a" $hook @{ 'X-Api-Key' = $HookKey1 }
$r1b = Send-Edge POST "$B/hooks/conn_apikey_a" $hook @{ 'X-Api-Key' = $HookKey1 }
$r2 = Send-Edge POST "$LB/hooks/conn_apikey_a" $hook @{ 'X-Api-Key' = $HookKey2 }
Check 'Clave retirada rechazada en ambas réplicas, la otra sigue' ($r1a.Status -eq 401 -and $r1b.Status -eq 401 -and $r2.Status -eq 200)
$r = Send-Edge POST "$LB/hooks/conn_no_existe" $hook
Check 'Conexión desconocida -> 404' ($r.Status -eq 404)

# ---------------------------------------------------------------------------
Section 'Alta de un cliente nuevo SIN reinicio, bajo tráfico (CA-17)'
$newTenant = [guid]::NewGuid().ToString()
$newWaba = '3' + (Get-Random -Minimum 10000000000000 -Maximum 99999999999999)
$newPhone = '5' + (Get-Random -Minimum 10000000000000 -Maximum 99999999999999)
$newBody = Meta-Body $newWaba $newPhone
$before = Send-Edge POST "$A/webhooks/meta" $newBody (Meta-Headers $newBody)
Check 'Antes del alta, su WABA es huérfano' ($before.Json.status -eq 'ignored')

# Tráfico de fondo de otro tenant durante el alta
$bgJob = Start-Job -ScriptBlock {
    param($Url, $Secret)
    Add-Type -AssemblyName System.Net.Http
    $c = New-Object System.Net.Http.HttpClient
    $errors = 0; $n = 0
    $end = (Get-Date).AddSeconds(8)
    while ((Get-Date) -lt $end) {
        $b = '{"object":"whatsapp_business_account","entry":[{"id":"100000000000001"}]}'
        $h = New-Object System.Security.Cryptography.HMACSHA256 (, [Text.Encoding]::UTF8.GetBytes($Secret))
        $sig = 'sha256=' + (($h.ComputeHash([Text.Encoding]::UTF8.GetBytes($b)) | ForEach-Object { $_.ToString('x2') }) -join '')
        $req = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::Post), $Url
        $req.Content = New-Object System.Net.Http.StringContent $b, ([Text.Encoding]::UTF8), 'application/json'
        [void]$req.Headers.TryAddWithoutValidation('X-Hub-Signature-256', $sig)
        try { $res = $c.SendAsync($req).GetAwaiter().GetResult(); if ([int]$res.StatusCode -ne 200) { $errors++ } } catch { $errors++ }
        $n++
    }
    return "$n,$errors"
} -ArgumentList "$LB/webhooks/meta", $MetaSecret

Start-Sleep -Seconds 1
$t0 = Get-Date
Psql @"
begin;
insert into edge.tenant_edge (tenant_id, name, plan_code) values ('$newTenant', 'Cliente nuevo', 'profesional');
insert into edge.channel_binding (channel, id_type, external_id, tenant_id) values ('whatsapp', 'account', '$newWaba', '$newTenant');
insert into edge.channel_binding (channel, id_type, external_id, tenant_id) values ('whatsapp', 'phone_number', '$newPhone', '$newTenant');
insert into edge.api_key values (encode(sha256('key-$newTenant'),'hex'), '$newTenant', 'cred-new', true);
commit;
"@
$okA = $false; $okB = $false
while (((Get-Date) - $t0).TotalSeconds -lt 10 -and -not ($okA -and $okB)) {
    if (-not $okA) { $x = Send-Edge POST "$A/webhooks/meta" $newBody (Meta-Headers $newBody); $okA = ($x.Json.fcc.'X-Fcc-Tenant-Id' -eq $newTenant) }
    if (-not $okB) { $x = Send-Edge POST "$B/webhooks/meta" $newBody (Meta-Headers $newBody); $okB = ($x.Json.fcc.'X-Fcc-Tenant-Id' -eq $newTenant) }
    if (-not ($okA -and $okB)) { Start-Sleep -Milliseconds 100 }
}
$ms = [int]((Get-Date) - $t0).TotalMilliseconds
Check "Las dos réplicas atienden al cliente nuevo en $ms ms (meta <= 5000)" ($okA -and $okB -and $ms -le 5000)
$api = Send-Edge GET "$LB/v1/orders" $null @{ 'X-Api-Key' = "key-$newTenant" }
Check 'Su API key funciona de inmediato' ($api.Status -eq 200)
$bg = (Receive-Job $bgJob -Wait -AutoRemoveJob) -split ','
Check "El tráfico de los demás no tuvo errores durante el alta ($($bg[0]) llamadas)" ([int]$bg[1] -eq 0) "errores: $($bg[1])"

$sa = (Send-Edge GET "$A/edge/status").Json; $sb = (Send-Edge GET "$B/edge/status").Json
Check 'El alta no republicó rutas de YARP (solo datos)' ($sa.routesPublishedAtVersion -lt $sa.configVersion) "rutas v$($sa.routesPublishedAtVersion) / config v$($sa.configVersion)"
Check 'Ambas réplicas en la misma versión de configuración' ($sa.configVersion -eq $sb.configVersion) "$($sa.configVersion) / $($sb.configVersion)"

# ---------------------------------------------------------------------------
Section 'Ruta nueva válida + ruta inválida en el mismo cambio (CA-18)'
$t0 = Get-Date
Psql @"
begin;
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family)
  values ('api-v2-preview', 'api', '/v2/{**rest}', null, 'api_key', 'api');
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family)
  values ('ruta-rota', 'api', '/rota/{**todo}/{x}', null, 'none', 'api');
commit;
"@
$okA = $false; $okB = $false
while (((Get-Date) - $t0).TotalSeconds -lt 10 -and -not ($okA -and $okB)) {
    $okA = (Send-Edge GET "$A/v2/ping" $null @{ 'X-Api-Key' = $KeyA }).Status -eq 200
    $okB = (Send-Edge GET "$B/v2/ping" $null @{ 'X-Api-Key' = $KeyA }).Status -eq 200
    if (-not ($okA -and $okB)) { Start-Sleep -Milliseconds 100 }
}
$ms = [int]((Get-Date) - $t0).TotalMilliseconds
Check "Ruta nueva activa en las dos réplicas en $ms ms, sin reinicio" ($okA -and $okB -and $ms -le 5000)
$sa = (Send-Edge GET "$A/edge/status").Json
Check 'La ruta inválida quedó excluida y reportada' (@($sa.excluded | Where-Object { $_.id -eq 'ruta-rota' }).Count -eq 1) ($sa.excluded | ConvertTo-Json -Compress)
Check 'Las rutas anteriores siguen funcionando' ((Send-Edge GET "$LB/v1/x" $null @{ 'X-Api-Key' = $KeyA }).Status -eq 200)
# Otra recarga con la ruta todavía rota: lastReload la cuenta y el aviso no se repite (CAMBIOS-GATEWAY-8, 3.1).
$v0 = $sa.configVersion
Psql "update edge.route set order_num = order_num where route_id = 'api-v2-preview';"
$t1 = Get-Date
do { Start-Sleep -Milliseconds 100; $sa = (Send-Edge GET "$A/edge/status").Json } while ($sa.configVersion -le $v0 -and ((Get-Date) - $t1).TotalSeconds -lt 5)
$lr = $sa.lastReload
Check 'lastReload: ok, con la versión nueva y los excluidos contados' ($lr.ok -eq $true -and $lr.version -gt $v0 -and $lr.version -eq $sa.configVersion -and $lr.excludedCount -eq @($sa.excluded).Count) ($lr | ConvertTo-Json -Compress)
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
$since = $t0.AddSeconds(-5).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$avisos = @(docker compose logs --no-log-prefix --since $since gateway-a 2>$null | Select-String -SimpleMatch -CaseSensitive 'Excluido route/ruta-rota').Count
$ErrorActionPreference = $old
Check "La ruta inválida avisó una sola vez en dos recargas (avisos: $avisos)" ($avisos -eq 1)
Psql "delete from edge.route where route_id in ('api-v2-preview','ruta-rota');"

# ---------------------------------------------------------------------------
Section 'Límites del plan entre réplicas (CA-07, CA-08)'
Start-Sleep -Seconds 1
# El límite se cuenta por minuto de reloj: si está por cambiar, las llamadas caerían en dos minutos y no lo pasarían.
$seg = [DateTimeOffset]::UtcNow.Second
if ($seg -ge 50) { Start-Sleep -Seconds (61 - $seg) }
$codes = @()
for ($i = 1; $i -le 6; $i++) {
    $target = if ($i % 2) { $A } else { $B }
    $codes += (Send-Edge GET "$target/v1/ping" $null @{ 'X-Api-Key' = $KeyB }).Status
}
Check "Plan esencial (5/min) repartido entre a y b: $($codes -join ',')" (($codes[0..4] | Where-Object { $_ -ne 200 }).Count -eq 0 -and $codes[5] -eq 429)
$ra = Send-Edge GET "$LB/v1/ping" $null @{ 'X-Api-Key' = $KeyA }
Check 'El tenant A no se ve afectado' ($ra.Status -eq 200)
$mb = $null
for ($i = 1; $i -le 5; $i++) { $b5 = Meta-Body '200000000000002' '220000000000002'; $mb = Send-Edge POST "$LB/webhooks/meta" $b5 (Meta-Headers $b5) }
Check 'Meta sobre el límite NO se rechaza: pasa marcado over' ($mb.Status -eq 200 -and $mb.Json.fcc.'X-Fcc-Limit-State' -eq 'over') $mb.Text

# ---------------------------------------------------------------------------
Section 'Salida hacia el ERP (SPEC-020, CAMBIOS-GATEWAY-6)'
# En la demo el "ERP" es el backend echo, dentro de Docker: no depende de FCC.
$OUT = 'http://localhost:8083'
$ServiceKey = $Secrets.FCC_SERVICE_KEY
if (-not $ServiceKey -or -not $Secrets.ERP_SIM_KEY) {
    Check 'FCC_SERVICE_KEY y ERP_SIM_KEY en el .env' $false 'ejecuta .\crear-env.ps1 y recrea la base: docker compose down -v; docker compose up -d --build'
} else {
    $TenantA = '11111111-1111-1111-1111-111111111111'
    function Salida-Headers([string]$Key = $ServiceKey) { return @{ 'X-Fcc-Service-Key' = $Key; 'X-Fcc-Tenant-Id' = $TenantA; 'X-Fcc-Contrato' = 'clientes' } }
    function Header-Value($r, [string]$Name) { $v = $null; if ($r.Headers -and $r.Headers.TryGetValues($Name, [ref]$v)) { return ($v -join ',') }; return $null }
    $deadline = (Get-Date).AddSeconds(60)
    do { $ro = Send-Edge GET "$OUT/readyz"; if ($ro.Status -eq 200) { break }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $deadline)
    Check 'gateway-out (rol egress) está listo en 127.0.0.1:8083' ($ro.Status -eq 200) "$($ro.Status) $($ro.Text)"

    $erpHash = Hex ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($Secrets.ERP_SIM_KEY)))
    $fccTrace = [guid]::NewGuid().ToString('N')   # al azar: con una fija, la segunda corrida encuentra 2 filas
    $h = Salida-Headers; $h['traceparent'] = "00-$fccTrace-00f067aa0ba902b7-01"
    $r = Send-Edge GET "$OUT/salida/erp-echo/api/farmacia/clientes?documento=0801199012345" $null $h
    $sinFcc = @($r.Json.headers | Where-Object { $_ -like 'X-Fcc-*' }).Count -eq 0
    Check 'GET por la salida -> 200; el ERP recibe la credencial y ningún X-Fcc-*' ($r.Status -eq 200 -and (Header-Value $r 'X-Fcc-Upstream-Status') -eq '200' -and $r.Json.apiKeySha256 -eq $erpHash -and $sinFcc -and $r.Json.query -eq '?documento=0801199012345') $r.Text
    $corrOut = Header-Value $r 'X-Correlation-Id'
    Check 'La salida continúa la traza de FCC, y el ERP recibe una traza propia' ($corrOut -eq $fccTrace -and $r.Json.traceparent -and $r.Json.traceparent -notlike "*$fccTrace*") "correlación: $corrOut, ERP: $($r.Json.traceparent)"

    $r = Send-Edge GET "$OUT/salida/no-existe/api/clientes" $null (Salida-Headers)
    Check 'Conexión que no existe -> 404 unknown_connection, sin X-Fcc-Upstream-Status' ($r.Status -eq 404 -and $r.Json.error -eq 'unknown_connection' -and -not (Header-Value $r 'X-Fcc-Upstream-Status')) $r.Text
    $r = Send-Edge GET "$OUT/salida/erp-echo/api/clientes" $null (Salida-Headers 'clave-inventada')
    Check 'Clave de servicio incorrecta -> 401 invalid_service_key' ($r.Status -eq 401 -and $r.Json.error -eq 'invalid_service_key') $r.Text
    $r = Send-Edge GET "$OUT/salida/erp-echo/api/clientes" $null @{ 'X-Fcc-Service-Key' = $KeyA; 'X-Fcc-Tenant-Id' = $TenantA }
    Check 'La API key de un negocio no sirve como clave de servicio -> 401' ($r.Status -eq 401) $r.Text
    $r = Send-Edge GET "$LB/salida/erp-echo/api/clientes" $null (Salida-Headers)
    Check 'La entrada (balanceador) no atiende /salida -> 404' ($r.Status -eq 404) "$($r.Status)"

    # Destino a los metadatos de AWS: bloqueado aunque sea un sistema de prueba y esté en allowed_hosts.
    Psql @"
delete from edge.outbound_connection where conexion in ('metadatos', 'erp-nueva');
insert into edge.outbound_connection (tenant_id, conexion, base_url, auth_strategy, allowed_hosts, es_sistema_prueba)
  values ('$TenantA', 'metadatos', 'http://169.254.169.254', 'none', '{169.254.169.254}', true);
"@
    $deadline = (Get-Date).AddSeconds(10)
    do { $r = Send-Edge GET "$OUT/salida/metadatos/latest/meta-data" $null (Salida-Headers); if ($r.Json.error -ne 'unknown_connection') { break }; Start-Sleep -Milliseconds 100 } while ((Get-Date) -lt $deadline)
    Check 'Destino 169.254.169.254 -> 403 destination_blocked' ($r.Status -eq 403 -and $r.Json.error -eq 'destination_blocked') $r.Text
    $r = Send-Edge GET "$OUT/salida/erp-echo/api/..%5Cadmin" $null (Salida-Headers)
    Check 'Ruta que sube de carpeta (..%5C) -> 403 destination_blocked' ($r.Status -eq 403 -and $r.Json.error -eq 'destination_blocked') $r.Text

    Start-Sleep -Seconds 2   # el registro se guarda por lotes, cada segundo
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $filas = docker compose exec -T postgres psql -At -U postgres -d fcc -c "select count(*) from edge.traffic_log where trace_id = '$corrOut' and direction = 'out' and contrato = 'clientes' and path = '/salida/erp-echo'" 2>$null
    $ErrorActionPreference = $old
    Check "La llamada quedó en edge.traffic_log con direction = 'out', solo /salida/{conexion}" ("$filas".Trim() -eq '1') "filas: $filas"

    # Conexión nueva sin reinicio.
    $t0 = Get-Date
    Psql @"
insert into edge.outbound_connection (tenant_id, conexion, base_url, auth_strategy, auth_settings, secret_ref, allowed_hosts, es_sistema_prueba)
  values ('$TenantA', 'erp-nueva', 'http://echo:8080', 'api_key', '{"header":"X-Api-Key"}', 'dev/erp-sim', '{echo}', true);
"@
    $ok = $false
    while (((Get-Date) - $t0).TotalSeconds -lt 10 -and -not $ok) {
        $ok = (Send-Edge GET "$OUT/salida/erp-nueva/api/productos" $null (Salida-Headers)).Status -eq 200
        if (-not $ok) { Start-Sleep -Milliseconds 100 }
    }
    $ms = [int]((Get-Date) - $t0).TotalMilliseconds
    Check "Conexión nueva activa en $ms ms, sin reinicio (meta <= 5000)" ($ok -and $ms -le 5000)
    Psql "delete from edge.outbound_connection where conexion in ('metadatos', 'erp-nueva');"

    # -----------------------------------------------------------------------
    Section 'Credenciales que guarda FCC (rol fcc_edge_admin, CAMBIOS-GATEWAY-10)'
    # Se conecta por la red de Docker (-h postgres): desde dentro del contenedor PostgreSQL no pide la contraseña.
    function Psql-Fcc([string]$Sql) {
        $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        $salida = $Sql | docker compose exec -T postgres sh -c 'PGPASSWORD=$FCC_EDGE_ADMIN_PASSWORD psql -v ON_ERROR_STOP=1 -At -q -h postgres -U fcc_edge_admin -d fcc 2>&1'
        $script:PsqlFccOk = $LASTEXITCODE -eq 0; $ErrorActionPreference = $old
        return (@($salida) -join "`n")
    }
    # La clave va como parámetro (\bind), igual que debe hacerlo FCC.
    function Guardar-Clave([string]$Clave) { return Psql-Fcc "select edge.guardar_credencial_salida(`$1, `$2, `$3) \bind $TenantA fcc-demo '$Clave' \g" }
    function Hash-Bearer([string]$Clave) { return Hex ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("Bearer $Clave"))) }
    # Llama hasta que se cumpla la condición: la recarga tarda menos de un segundo.
    function Esperar-Salida([scriptblock]$Listo) {
        $limite = (Get-Date).AddSeconds(10)
        do { $r = Send-Edge GET "$OUT/salida/fcc-demo/api/x" $null (Salida-Headers); if (& $Listo $r) { break }; Start-Sleep -Milliseconds 100 } while ((Get-Date) -lt $limite)
        return $r
    }

    # es_sistema_prueba solo lo pone el operador: el echo está en http:// y en una IP interna.
    Psql @"
select edge.borrar_conexion_salida('$TenantA', 'fcc-demo');
insert into edge.outbound_connection (tenant_id, conexion, base_url, auth_strategy, allowed_hosts, es_sistema_prueba)
  values ('$TenantA', 'fcc-demo', 'http://echo:8080', 'bearer', '{echo}', true);
"@
    $r = Esperar-Salida { param($x) $x.Status -eq 409 }
    Check 'Conexión sin credencial -> 409 invalid_connection' ($r.Status -eq 409 -and (Header-Value $r 'X-Fcc-Error') -eq 'invalid_connection') "$($r.Status) $($r.Text)"

    $clave1 = [guid]::NewGuid().ToString('N'); $clave2 = [guid]::NewGuid().ToString('N')
    $err = Guardar-Clave $clave1
    $r = Esperar-Salida { param($x) $x.Status -eq 200 }
    Check 'FCC guarda la credencial y el ERP la recibe, sin reiniciar' ($r.Status -eq 200 -and $r.Json.authorizationSha256 -eq (Hash-Bearer $clave1)) "$($r.Status) $err"
    $err = Guardar-Clave $clave2
    $h2 = Hash-Bearer $clave2
    $r = Esperar-Salida { param($x) $x.Json.authorizationSha256 -eq $h2 }
    Check 'FCC cambia la credencial y el ERP recibe la nueva' ($r.Status -eq 200 -and $r.Json.authorizationSha256 -eq $h2) "$($r.Status) $err"

    # CAMBIOS-GATEWAY-13: marcar que el sistema reconoce Idempotency-Key no desconecta la credencial.
    function Dato-Conexion([string]$Columnas) { return Psql-Fcc "select $Columnas from edge.outbound_connection where tenant_id = '$TenantA' and conexion = 'fcc-demo';" }
    $antes = Dato-Conexion 'secret_ref, es_sistema_prueba'
    $err = Psql-Fcc "update edge.outbound_connection set reconoce_idempotencia = true where tenant_id = '$TenantA' and conexion = 'fcc-demo';"
    $ahora = Dato-Conexion 'secret_ref, es_sistema_prueba, reconoce_idempotencia'
    $r = Send-Edge GET "$OUT/salida/fcc-demo/api/x" $null (Salida-Headers)
    Check 'FCC marca reconoce_idempotencia y la credencial se conserva' ($ahora -eq "$antes|t" -and $r.Status -eq 200) "$ahora $($r.Status) $err"

    $err = Psql-Fcc 'select value from edge.dev_secret;'
    Check 'FCC no puede leer las credenciales guardadas' (-not $script:PsqlFccOk -and $err -like '*permission denied for table dev_secret*') $(if ($script:PsqlFccOk) { 'pudo leerlas' } else { $err })

    $err = Psql-Fcc "update edge.outbound_connection set base_url = 'http://echo:8080/otro' where tenant_id = '$TenantA' and conexion = 'fcc-demo';"
    $r = Esperar-Salida { param($x) $x.Status -eq 409 }
    Check 'Si FCC cambia el destino, la credencial se desconecta -> 409' ($r.Status -eq 409 -and $r.Json.error -eq 'invalid_connection') "$($r.Status) $err"
    $ahora = Dato-Conexion 'reconoce_idempotencia'
    Check 'Si FCC cambia el destino, reconoce_idempotencia vuelve a false' ($ahora -eq 'f') $ahora
    $err = Psql-Fcc "update edge.outbound_connection set active = false where tenant_id = '$TenantA' and conexion = 'fcc-demo';"
    $r = Esperar-Salida { param($x) $x.Status -eq 404 }
    Check 'Conexión desactivada -> 404 unknown_connection' ($r.Status -eq 404 -and $r.Json.error -eq 'unknown_connection') "$($r.Status) $err"

    [void](Psql-Fcc "update edge.outbound_connection set active = true where tenant_id = '$TenantA' and conexion = 'fcc-demo';")
    $err = Guardar-Clave $clave1
    $r = Esperar-Salida { param($x) $x.Json.error -eq 'destination_blocked' }   # ya no es de prueba: http:// no se permite
    $antes = $r.Json.error
    $borrada = Psql-Fcc "select edge.borrar_conexion_salida('$TenantA', 'fcc-demo');"
    $r = Esperar-Salida { param($x) $x.Status -eq 404 }
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $quedan = docker compose exec -T postgres psql -At -U postgres -d fcc -c "select count(*) from edge.dev_secret where secret_ref = 'fcc/$TenantA/fcc-demo'" 2>$null
    $ErrorActionPreference = $old
    Check 'FCC borra la conexión y su credencial -> 404 unknown_connection' ($antes -eq 'destination_blocked' -and $borrada -eq 't' -and $r.Status -eq 404 -and "$quedan".Trim() -eq '0') "antes: $antes, borrada: $borrada, $($r.Status), secretos: $quedan"
}

# ---------------------------------------------------------------------------
Section 'Caídas de dependencias (CA-09, CA-19, CA-14 simplificado)'
Compose stop redis
$r = Send-Edge GET "$LB/v1/ping" $null @{ 'X-Api-Key' = $KeyA }
$sa = (Send-Edge GET "$A/edge/status").Json
Check 'Sin Redis el tráfico sigue (límite local degradado)' ($r.Status -eq 200) $r.Text
Compose start redis

Compose stop postgres
$b1 = Meta-Body '100000000000001'
$r = Send-Edge POST "$LB/webhooks/meta" $b1 (Meta-Headers $b1)
Check 'Sin PostgreSQL el gateway sigue con la última configuración buena' ($r.Status -eq 200 -and $r.Json.backend) $r.Text
Compose start postgres
$deadline = (Get-Date).AddSeconds(40)
do { Start-Sleep -Seconds 1; $sa = (Send-Edge GET "$A/edge/status").Json } while (-not $sa.listenConnected -and (Get-Date) -lt $deadline)
Check 'Al volver PostgreSQL, LISTEN se reconecta solo' ($sa.listenConnected)
Psql "update edge.tenant_edge set name = name where tenant_id = '11111111-1111-1111-1111-111111111111';"
Start-Sleep -Seconds 2
$sa = (Send-Edge GET "$A/edge/status").Json; $sb = (Send-Edge GET "$B/edge/status").Json
Check 'Tras la reconexión, ambas réplicas vuelven a la misma versión' ($sa.configVersion -eq $sb.configVersion) "$($sa.configVersion) / $($sb.configVersion)"

Compose stop echo
$b503 = Meta-Body '100000000000001'
$r = Send-Edge POST "$LB/webhooks/meta" $b503 (Meta-Headers $b503)
$conCola = $r.Json.status -eq 'queued'
if (-not $conCola) { Check 'Con la ingesta caída, Meta recibe 503 para que reintente' ($r.Status -eq 503) "$($r.Status) $($r.Text)" }
Compose start echo
if ($conCola) {
    $llego = $null; $deadline = (Get-Date).AddSeconds(60)
    do { Start-Sleep -Milliseconds 500; $llego = Recibido-EnFcc $r.Json } while (-not $llego.backend -and (Get-Date) -lt $deadline)
    Check 'Con la ingesta caída, Meta recibe 200 y el mensaje llega cuando FCC vuelve' ($r.Status -eq 200 -and $llego.backend) "$($r.Status) $($r.Text)"
}
$deadline = (Get-Date).AddSeconds(30)
do { Start-Sleep -Milliseconds 500; $bx = Meta-Body '100000000000001'; $r = Send-Edge POST "$LB/webhooks/meta" $bx (Meta-Headers $bx) } while ($r.Status -ne 200 -and (Get-Date) -lt $deadline)

Compose stop gateway-a
$errors = 0
for ($i = 1; $i -le 20; $i++) {
    $bx = Meta-Body '100000000000001'
    $r = Send-Edge POST "$LB/webhooks/meta" $bx (Meta-Headers $bx)
    if ($r.Status -ne 200 -or -not $r.Json.backend) { $errors++ }
}
Check 'Con una réplica apagada, 20 de 20 webhooks llegan por la otra' ($errors -eq 0) "errores: $errors"
Compose start gateway-a

# ---------------------------------------------------------------------------
Section 'Arranque sin PostgreSQL (CA-12, CAMBIOS-GATEWAY-8)'
# gateway-b arranca sin base: no tiene configuración y falla de forma ordenada, sin caché en disco.
# gateway-a ya tenía configuración y sigue atendiendo con ella (CA-19).
Compose stop postgres
Compose restart gateway-b
$deadline = (Get-Date).AddSeconds(30)
do { Start-Sleep -Milliseconds 500; $h = Send-Edge GET "$B/healthz" } while ($h.Status -ne 200 -and (Get-Date) -lt $deadline)
Check 'gateway-b sin PostgreSQL: /healthz 200, el proceso está vivo' ($h.Status -eq 200) "$($h.Status) $($h.Text)"
$rz = Send-Edge GET "$B/readyz"
Check 'gateway-b sin configuración: /readyz 503 no_config' ($rz.Status -eq 503 -and $rz.Json.status -eq 'no_config') "$($rz.Status) $($rz.Text)"
$rv = Send-Edge GET "$B/v1/ping" $null @{ 'X-Api-Key' = $KeyA }
$vals = $null; $errB = if ($rv.Headers -and $rv.Headers.TryGetValues('X-Fcc-Error', [ref]$vals)) { @($vals)[0] } else { '' }
Check 'gateway-b: cualquier otra llamada da 503 con X-Fcc-Error: no_config, sin reenviar' ($rv.Status -eq 503 -and $errB -eq 'no_config' -and -not $rv.Json.backend) "$($rv.Status) $errB $($rv.Text)"
Compose start postgres
$deadline = (Get-Date).AddSeconds(60)
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
do { Start-Sleep -Milliseconds 250; docker compose exec -T postgres pg_isready -U postgres -d fcc 2>&1 | Out-Null; $listo = $LASTEXITCODE -eq 0 } while (-not $listo -and (Get-Date) -lt $deadline)
$ErrorActionPreference = $old
$t0 = Get-Date
do { Start-Sleep -Milliseconds 250; $rz = Send-Edge GET "$B/readyz" } while ($rz.Status -ne 200 -and ((Get-Date) - $t0).TotalSeconds -lt 20)
$ms = [int]((Get-Date) - $t0).TotalMilliseconds
$rv = Send-Edge GET "$B/v1/ping" $null @{ 'X-Api-Key' = $KeyA }
Check "Al volver PostgreSQL, gateway-b carga la configuración sola en $ms ms, sin reiniciar (meta <= 10000)" ($rz.Status -eq 200 -and $ms -le 10000 -and $rv.Status -eq 200) "$($rz.Status) $($rv.Status)"

# Limpieza de los cambios de la demo
Psql "update edge.inbound_connection set key_hashes = array[encode(sha256(convert_to('$HookKey1','UTF8')),'hex'), encode(sha256(convert_to('$HookKey2','UTF8')),'hex')] where connection_id = 'conn_apikey_a';"

Write-Host ''
$color = if ($script:Fail -eq 0) { 'Green' } else { 'Red' }
Write-Host "Resultado: $script:Pass OK, $script:Fail con falla" -ForegroundColor $color
