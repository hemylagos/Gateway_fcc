# Lee el archivo .env (secretos locales que NO se suben a git) para demo.ps1 y probar.ps1.
function Read-DotEnv {
    $path = Join-Path $PSScriptRoot '.env'
    if (-not (Test-Path $path)) {
        throw "No existe $path. Créalo con: .\crear-env.ps1   (y luego: docker compose down -v; docker compose up -d --build)"
    }
    $vars = @{}
    foreach ($l in Get-Content $path -Encoding UTF8) {
        if ($l -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$') { $vars[$Matches[1]] = $Matches[2].Trim().Trim('"') }
    }
    return $vars
}
