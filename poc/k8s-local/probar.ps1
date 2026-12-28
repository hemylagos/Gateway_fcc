# Corre k8s/probar-uat.ps1 contra el clúster local, por dentro y desde afuera (https://gateway.localhost:8443).
#   .\k8s-local\probar.ps1                     Agrega -Api o -Proveedor si están encendidos en local.env
# El certificado es autofirmado: aquí se acepta solo ese, por su huella, y solo mientras dura este proceso. Windows no
# cambia. Necesita Windows PowerShell 5.1 (powershell.exe): en PowerShell 7 este ajuste no tiene efecto.
param([switch]$Api, [switch]$Proveedor)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5) { throw 'Córrelo con powershell.exe (Windows PowerShell 5.1).' }
$env:KUBECONFIG = Join-Path $HOME '.kube\fcc-gateway-local'
if (-not (Test-Path $env:KUBECONFIG)) { throw "No existe ${env:KUBECONFIG}: crea el clúster primero (README.md)." }

$b64 = kubectl -n fcc-uat get secret gateway-uat-tls -o 'jsonpath={.data.tls\.crt}'
$pem = [Text.Encoding]::ASCII.GetString([Convert]::FromBase64String($b64))
$cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (, [Text.Encoding]::ASCII.GetBytes($pem))
if (-not ('SoloEsteCertificado' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Net; using System.Net.Security; using System.Security.Cryptography.X509Certificates;
public static class SoloEsteCertificado {
    static string huella;
    public static void Activar(string h) { huella = h; ServicePointManager.ServerCertificateValidationCallback = Comprobar; }
    static bool Comprobar(object o, X509Certificate c, X509Chain x, SslPolicyErrors e) {
        return e == SslPolicyErrors.None || (c != null && c.GetCertHashString() == huella);
    }
}
'@
}
[SoloEsteCertificado]::Activar($cert.GetCertHashString())
try { & (Join-Path $PSScriptRoot '..\k8s\probar-uat.ps1') -Espacio fcc-uat -Url 'https://gateway.localhost:8443' -Api:$Api -Proveedor:$Proveedor }
finally { [Net.ServicePointManager]::ServerCertificateValidationCallback = $null }
