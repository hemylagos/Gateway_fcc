# Instala o actualiza el gateway en un clúster local de kind, con los mismos pasos de k8s/README.md.
#   .\k8s-local\instalar.ps1 -Kind C:\ruta\kind.exe      la primera vez crea el clúster; si ya existe, solo actualiza
#   -Api y -Proveedor encienden esas rutas; sin ellos quedan apagadas, como en UAT.
#   -SinConstruir usa las imágenes ":local" que ya existan.
# Trabaja sobre una copia temporal: los archivos de UAT no se tocan. Todas las claves son de prueba, se generan aquí y solo
# quedan dentro del clúster. Compatible con Windows PowerShell 5.1 y PowerShell 7.
param([string]$Kind = 'kind', [switch]$Api, [switch]$Proveedor, [switch]$SinConstruir)

$ErrorActionPreference = 'Stop'
$poc = Split-Path $PSScriptRoot
$ns = 'fcc-uat'; $cluster = 'fcc-gateway-local'
$env:KUBECONFIG = Join-Path $HOME ".kube\$cluster"      # aparte: no toca otro clúster que tengas configurado
$tmp = Join-Path ([IO.Path]::GetTempPath()) "fcc-local-$([guid]::NewGuid().ToString('N'))"
$sinBom = New-Object Text.UTF8Encoding $false

function Correr($Que, [scriptblock]$Comando) {
    Write-Host "`n> $Que" -ForegroundColor Cyan
    & $Comando
    if ($LASTEXITCODE -ne 0) { throw "Falló: $Que" }
}
function Cambiar($Archivo, $Busca, $Pone) {
    $t = [IO.File]::ReadAllText($Archivo)
    if (-not $t.Contains($Busca)) { throw "No encontré '$Busca' en $Archivo" }
    [IO.File]::WriteAllText($Archivo, $t.Replace($Busca, $Pone), $sinBom)
}

New-Item -ItemType Directory $tmp | Out-Null
try {
    if (-not $SinConstruir) {
        Correr 'Construir las imágenes' { docker build -q --build-arg PROJECT=Fcc.Gateway -t fcc-gateway:local $poc }
        Correr 'Construir la imagen de la base' { docker build -q -t fcc-gateway-base:local (Join-Path $poc 'db') }
        Correr 'Construir echo, que hace de FCC' { docker build -q --build-arg PROJECT=Fcc.EchoBackend -t fcc-echo:local $poc }
    }

    $nuevo = @(& $Kind get clusters) -notcontains $cluster
    if ($nuevo) { Correr 'Crear el clúster' { & $Kind create cluster --config (Join-Path $PSScriptRoot 'kind.yaml') --wait 120s } }
    # En un solo archivo y solo para esta plataforma: "kind load docker-image" falla con imágenes de varias.
    Correr 'Guardar las imágenes' { docker save --platform linux/amd64 -o "$tmp\imagenes.tar" fcc-gateway:local fcc-gateway-base:local fcc-echo:local postgres:17-alpine redis:7-alpine }
    Correr 'Cargarlas en el clúster' { & $Kind load image-archive "$tmp\imagenes.tar" --name $cluster }

    if ($nuevo) {
        Correr 'Controlador de entrada' { kubectl apply -k (Join-Path $PSScriptRoot 'ingress-nginx') }
        Correr 'Espacio' { kubectl create namespace $ns }

        $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
        $lineas = foreach ($l in [IO.File]::ReadAllLines((Join-Path $poc 'k8s\secretos.env.example'))) {
            $b = New-Object byte[] 24; $rng.GetBytes($b)
            $l -replace '=cambia-esto$', ('=' + (($b | ForEach-Object { $_.ToString('x2') }) -join ''))
        }
        [IO.File]::WriteAllText("$tmp\secretos.env", ($lineas -join "`n"), $sinBom)
        Correr 'Claves de prueba' { kubectl -n $ns create secret generic gateway-secretos "--from-env-file=$tmp\secretos.env" }

        $openssl = (Get-Command openssl -ErrorAction SilentlyContinue).Source
        if (-not $openssl) { $openssl = Join-Path $env:ProgramFiles 'Git\usr\bin\openssl.exe' }
        [IO.File]::WriteAllText("$tmp\cert.cnf", "[req]`ndistinguished_name=dn`nx509_extensions=v3`nprompt=no`n[dn]`nCN=gateway.localhost`n[v3]`nsubjectAltName=DNS:gateway.localhost`nbasicConstraints=critical,CA:FALSE`nextendedKeyUsage=serverAuth`n", $sinBom)
        # Con cmd: openssl escribe su avance en la salida de error y PowerShell 5.1 lo tomaría como falla.
        Correr 'Certificado autofirmado, por 30 días' { cmd /c "`"$openssl`" req -x509 -newkey rsa:2048 -nodes -days 30 -config `"$tmp\cert.cnf`" -keyout `"$tmp\tls.key`" -out `"$tmp\tls.crt`" 2>nul" }
        Correr 'Guardarlo en el clúster' { kubectl -n $ns create secret tls gateway-uat-tls "--cert=$tmp\tls.crt" "--key=$tmp\tls.key" }
        Correr 'Esperar al controlador de entrada' { kubectl -n ingress-nginx rollout status deployment/ingress-nginx-controller --timeout=300s }
    }

    Copy-Item (Join-Path $poc 'k8s') $tmp -Recurse
    Copy-Item $PSScriptRoot $tmp -Recurse
    $k = "$tmp\k8s-local"
    if ($Api) {
        Cambiar "$k\local.env" 'RUTAS_API=false' 'RUTAS_API=true'
        Cambiar "$tmp\k8s\kustomization.yaml" '# - ingress-api.yaml' '- ingress-api.yaml'
    }
    if ($Proveedor) { Cambiar "$k\local.env" 'RUTAS_PROVEEDOR=false' 'RUTAS_PROVEEDOR=true' }

    # Paso 5 de k8s/README.md, en el mismo orden.
    Correr 'Red, PostgreSQL, Redis y echo' { kubectl apply -k $k -l 'etapa in (config,datos,fcc)' }
    Correr 'Esperar a PostgreSQL' { kubectl -n $ns rollout status statefulset/gateway-postgres --timeout=180s }
    Correr 'Quitar el Job anterior' { kubectl -n $ns delete job gateway-base --ignore-not-found }
    Correr 'La base' { kubectl apply -k $k -l 'etapa in (config,base)' }
    Correr 'Esperar a la base' { kubectl -n $ns wait --for=condition=complete job/gateway-base --timeout=180s }
    Correr 'Resultado de la base' { kubectl -n $ns logs job/gateway-base --tail=1 }
    Correr 'El gateway' { kubectl apply -k $k -l 'etapa in (config,gateway)' }
    if (-not $Api) { Correr 'Quitar el Ingress de /v1, si estaba' { kubectl -n $ns delete ingress gateway-api --ignore-not-found } }
    Correr 'Esperar a la entrada' { kubectl -n $ns rollout status deployment/gateway-entrada --timeout=180s }
    Correr 'Esperar a la salida' { kubectl -n $ns rollout status deployment/gateway-salida --timeout=180s }
    Write-Host "`nListo. Ahora: powershell -File .\k8s-local\probar.ps1$(if ($Api) { ' -Api' })$(if ($Proveedor) { ' -Proveedor' })" -ForegroundColor Green
} finally { Remove-Item $tmp -Recurse -Force }
