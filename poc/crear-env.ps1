# Crea el archivo .env con secretos aleatorios a partir de .env.example.
# El .env NO se sube a git (está en .gitignore). Cada persona genera el suyo.
# Uso (desde la carpeta poc):   .\crear-env.ps1

$ErrorActionPreference = 'Stop'
$plantilla = Join-Path $PSScriptRoot '.env.example'
$destino = Join-Path $PSScriptRoot '.env'

if (Test-Path $destino) {
    Write-Host 'Ya existe un .env; no lo toco. Si quieres uno nuevo, bórralo y vuelve a ejecutar este script.' -ForegroundColor Yellow
    Write-Host 'Ojo: si cambias los secretos, recrea la base con: docker compose down -v; docker compose up -d --build' -ForegroundColor Yellow
    return
}

$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
function New-Secreto {
    $bytes = New-Object byte[] 24
    $rng.GetBytes($bytes)
    return (($bytes | ForEach-Object { $_.ToString('x2') }) -join '')
}

$lineas = foreach ($l in Get-Content $plantilla -Encoding UTF8) {
    if ($l -match '^([A-Z0-9_]+)=cambia-esto$') { "$($Matches[1])=$(New-Secreto)" } else { $l }
}
# Sin BOM: docker compose lee el archivo tal cual.
[IO.File]::WriteAllText($destino, (($lineas -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))
Write-Host '.env creado con secretos aleatorios. No lo subas a git ni lo compartas.' -ForegroundColor Green
