# Format3DS - Authenticode signing (SHA-256 + RFC 3161 timestamp).
#
# Only accepts a real code-signing certificate issued by a CA trusted by Windows (OV/EV, Certum Open Source,
# Azure Artifact Signing, ...). Self-signed certificates are rejected on purpose: they do not make any other
# computer trust the program.
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\sign.ps1 -Thumbprint <SHA1 thumbprint>   # cert in Windows store
#                                                                                           # (also smart cards /
#                                                                                           #  Certum SimplySign)
#   powershell -ExecutionPolicy Bypass -File tools\sign.ps1 -PfxPath C:\path\cert.pfx       # asks for the password
param(
    [string]$Thumbprint,
    [string]$PfxPath,
    [string]$File = (Join-Path (Split-Path $PSScriptRoot -Parent) 'bin\Format3DS.exe'),
    [string]$TimestampServer = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $File)) { throw "File not found: $File (run build.ps1 first)" }
if (-not $Thumbprint -and -not $PfxPath) { throw 'Give -Thumbprint or -PfxPath' }

# ---- 1. Load the certificate
if ($PfxPath) {
    $pfxPassword = Read-Host -AsSecureString "Password for $PfxPath"
    $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList $PfxPath, $pfxPassword, 'DefaultKeySet'
} else {
    $t = $Thumbprint -replace '[^0-9A-Fa-f]', ''
    $cert = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My | Where-Object { $_.Thumbprint -eq $t } | Select-Object -First 1
    if (-not $cert) { throw "No certificate with thumbprint $t in CurrentUser\My or LocalMachine\My" }
}

# ---- 2. Check it is a legitimate, publicly trusted code-signing certificate
$codeSigningOid = '1.3.6.1.5.5.7.3.3'
if (-not $cert.HasPrivateKey) { throw 'The certificate has no private key available.' }
$eku = $cert.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] }
if (-not $eku -or -not ($eku.EnhancedKeyUsages | Where-Object { $_.Value -eq $codeSigningOid })) {
    throw 'The certificate is not valid for code signing (missing Code Signing EKU).'
}
$now = Get-Date
if ($now -lt $cert.NotBefore -or $now -gt $cert.NotAfter) { throw "The certificate is not currently valid ($($cert.NotBefore) - $($cert.NotAfter))." }
if ($cert.Subject -eq $cert.Issuer) {
    throw 'Self-signed certificate rejected: it would only be trusted on this computer, not on others. Use a certificate from a public CA.'
}
$chain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
$chain.ChainPolicy.RevocationMode = 'Online'
if (-not $chain.Build($cert)) {
    $why = ($chain.ChainStatus | ForEach-Object { $_.StatusInformation.Trim() }) -join '; '
    throw "The certificate chain is not trusted by Windows: $why"
}
Write-Host "Certificate: $($cert.Subject)"
Write-Host "Issuer:      $($cert.Issuer)"
Write-Host "Valid until: $($cert.NotAfter)"

# ---- 3. Sign (signtool from the Windows SDK if present, otherwise PowerShell's Authenticode support)
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1
if ($signtool -and -not $PfxPath) {
    Write-Host "Signing with $($signtool.FullName)"
    & $signtool.FullName sign /fd SHA256 /tr $TimestampServer /td SHA256 /sha1 $cert.Thumbprint /d 'Format3DS' $File
    if ($LASTEXITCODE -ne 0) { throw "signtool failed ($LASTEXITCODE)" }
} else {
    Write-Host 'Signing with Set-AuthenticodeSignature'
    $r = Set-AuthenticodeSignature -FilePath $File -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampServer -IncludeChain NotRoot
    if ($r.Status -ne 'Valid') { throw "Signing failed: $($r.StatusMessage)" }
}

# ---- 4. Verify the result exactly as Windows will see it
$sig = Get-AuthenticodeSignature $File
if ($sig.Status -ne 'Valid') { throw "Signature verification failed: $($sig.Status) - $($sig.StatusMessage)" }
if (-not $sig.TimeStamperCertificate) { throw 'The signature has no timestamp (it would stop being valid when the certificate expires).' }
Write-Host ''
Write-Host "SIGNED OK  $File" -ForegroundColor Green
Write-Host "  Publisher : $($sig.SignerCertificate.Subject)"
Write-Host "  Timestamp : $($sig.TimeStamperCertificate.Subject)"
Write-Host "  SHA-256   : $((Get-FileHash $File -Algorithm SHA256).Hash)"
