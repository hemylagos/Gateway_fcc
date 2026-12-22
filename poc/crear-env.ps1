# Crea el archivo .env con secretos aleatorios a partir de .env.example.
# El .env NO se sube a git (está en .gitignore). Cada persona genera el suyo.
# Uso (desde la carpeta poc):   .\crear-env.ps1

$ErrorActionPreference = 'Stop'
$plantilla = Join-Path $PSScriptRoot '.env.example'
$destino = Join-Path $PSScriptRoot '.env'

$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
function New-Secreto {
    $bytes = New-Object byte[] 24
    $rng.GetBytes($bytes)
    return (($bytes | ForEach-Object { $_.ToString('x2') }) -join '')
}

if (Test-Path $destino) {
    # No cambia ningún valor que ya exista: solo agrega las variables nuevas de la plantilla que falten.
    $existentes = @{}
    foreach ($l in Get-Content $destino -Encoding UTF8) { if ($l -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=') { $existentes[$Matches[1]] = $true } }
    $nuevas = @(foreach ($l in Get-Content $plantilla -Encoding UTF8) {
        if ($l -match '^([A-Z0-9_]+)=cambia-esto$' -and -not $existentes.ContainsKey($Matches[1])) { $Matches[1] }
    })
    if ($nuevas.Count -eq 0) {
        Write-Host 'Ya existe un .env con todas las variables; no lo toco. Si quieres uno nuevo, bórralo y vuelve a ejecutar este script.' -ForegroundColor Yellow
        Write-Host 'Ojo: si cambias los secretos, recrea la base con: docker compose down -v; docker compose up -d --build' -ForegroundColor Yellow
        return
    }
    $texto = [IO.File]::ReadAllText($destino)
    if ($texto.Length -gt 0 -and -not $texto.EndsWith("`n")) { $texto += "`n" }
    foreach ($n in $nuevas) { $texto += "$n=$(New-Secreto)`n" }
    [IO.File]::WriteAllText($destino, $texto, (New-Object Text.UTF8Encoding $false))
    Write-Host "Agregadas al .env, con valores aleatorios: $($nuevas -join ', ')" -ForegroundColor Green
    Write-Host 'Los valores que ya tenías no cambiaron. Para que una base ya creada las use, ver "Base creada antes del..." en el README. O recréala, y se borran sus datos: docker compose down -v; docker compose up -d --build' -ForegroundColor Yellow
    return
}

$lineas = foreach ($l in Get-Content $plantilla -Encoding UTF8) {
    if ($l -match '^([A-Z0-9_]+)=cambia-esto$') { "$($Matches[1])=$(New-Secreto)" } else { $l }
}
# Sin BOM: docker compose lee el archivo tal cual.
[IO.File]::WriteAllText($destino, (($lineas -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))
Write-Host '.env creado con secretos aleatorios. No lo subas a git ni lo compartas.' -ForegroundColor Green
