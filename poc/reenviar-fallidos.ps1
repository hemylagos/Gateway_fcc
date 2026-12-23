# Muestra los mensajes de Meta que FCC no aceptó (sin su contenido) y, si confirmas, los devuelve a su cola.
# Requisito: la cola encendida (docker compose --profile cola up -d). Ver "Cola de entrada" en el README.
# Uso (desde la carpeta poc):   .\reenviar-fallidos.ps1

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Set-Location $PSScriptRoot

$salida = @(docker compose run --rm --build --quiet-build --no-deps -T reenvio)
$codigo = $LASTEXITCODE
$salida | ForEach-Object { Write-Host $_ }
if ($codigo -ne 0) { exit 1 }
if (-not ($salida -match '^Mensajes fallidos: \d+')) { exit 0 }

Write-Host ''
Write-Host 'Corrige primero la causa: si FCC los vuelve a rechazar, regresan a fallidos. Llegan después de los mensajes más nuevos.' -ForegroundColor Yellow
if ((Read-Host 'Escribe SI para reenviarlos todos') -cne 'SI') {
    Write-Host 'No se reenvió nada.'
    exit 0
}
docker compose run --rm --no-deps -T -e Reenvio__Confirmar=true reenvio
exit $LASTEXITCODE
