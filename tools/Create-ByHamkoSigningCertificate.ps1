[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "..\\signing"),
    [string]$Subject = "CN=By Hamko",
    [int]$ValidityYears = 5
)

$ErrorActionPreference = "Stop"

if (-not $IsWindows) {
    throw "This script must be run on Windows PowerShell 7 or Windows PowerShell."
}

$resolvedOutput = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $resolvedOutput -Force | Out-Null

$pfxPath = Join-Path $resolvedOutput "By-Hamko-CodeSigning.pfx"
$cerPath = Join-Path $resolvedOutput "By-Hamko-CodeSigning.cer"

if ((Test-Path $pfxPath) -or (Test-Path $cerPath)) {
    throw "Signing certificate files already exist. Move or back them up before creating a new certificate."
}

$passwordSecure = Read-Host "Set a strong password for the private PFX key" -AsSecureString
if ($passwordSecure.Length -lt 12) {
    throw "Use a PFX password of at least 12 characters."
}

$cert = New-SelfSignedCertificate `
    -Subject $Subject `
    -Type CodeSigningCert `
    -CertStoreLocation "Cert:\\CurrentUser\\My" `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -HashAlgorithm SHA256 `
    -KeyExportPolicy Exportable `
    -KeyUsage DigitalSignature `
    -NotAfter (Get-Date).AddYears($ValidityYears)

try {
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $passwordSecure -ChainOption EndEntityCert | Out-Null
    Export-Certificate -Cert $cert -FilePath $cerPath -Type CERT | Out-Null
}
catch {
    Remove-Item $pfxPath,$cerPath -Force -ErrorAction SilentlyContinue
    throw
}

Write-Host ""
Write-Host "Created code-signing certificate:"
Write-Host "  Publisher: $Subject"
Write-Host "  Expires:   $($cert.NotAfter)"
Write-Host "  PFX:       $pfxPath"
Write-Host "  CER:       $cerPath"
Write-Host ""
Write-Host "IMPORTANT: Keep the PFX and its password private. Never commit the PFX to Git."
Write-Host "The CER contains only the public certificate and can be distributed to verify the signature."
