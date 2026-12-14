# Format3DS - release pipeline: build + self-tests -> (sign) -> Microsoft Defender scan -> zip + SHA-256.
# Usage:
#   powershell -ExecutionPolicy Bypass -File release.ps1                      # unsigned release
#   powershell -ExecutionPolicy Bypass -File release.ps1 -Thumbprint <sha1>  # signed with a certificate in the store
#   powershell -ExecutionPolicy Bypass -File release.ps1 -PfxPath cert.pfx   # signed with a .pfx file
param([string]$Thumbprint, [string]$PfxPath)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$exe = Join-Path $root 'bin\Format3DS.exe'

# 1. Build and run every self-test (aborts on any failure)
& (Join-Path $root 'build.ps1') -Test

# 2. Optional Authenticode signature
if ($Thumbprint -or $PfxPath) {
    $signArgs = @{}
    if ($Thumbprint) { $signArgs.Thumbprint = $Thumbprint }
    if ($PfxPath) { $signArgs.PfxPath = $PfxPath }
    & (Join-Path $root 'tools\sign.ps1') @signArgs
} else {
    Write-Host 'NOTE: unsigned release (pass -Thumbprint or -PfxPath to sign it).' -ForegroundColor Yellow
}

# 3. Scan the exact file that will be distributed with Microsoft Defender (current signatures)
$mp = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
if (Test-Path $mp) {
    & $mp -SignatureUpdate | Out-Null
    $scan = & $mp -Scan -ScanType 3 -File $exe -DisableRemediation
    $scan | ForEach-Object { Write-Host "  $_" }
    if ($LASTEXITCODE -ne 0) { throw "Microsoft Defender reported a problem with $exe (exit $LASTEXITCODE). Release aborted." }
    Write-Host 'Microsoft Defender: no threats found.' -ForegroundColor Green
} else {
    Write-Host 'WARNING: Microsoft Defender not available, file not scanned.' -ForegroundColor Yellow
}

# 4. Package: exe + user guide + SHA-256 checksums
$version = (Get-Item $exe).VersionInfo.ProductVersion
$name = "Format3DS-$version"
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist $name
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $exe $stage
Copy-Item (Join-Path $root 'docs\LEEME.txt') $stage
$hash = (Get-FileHash (Join-Path $stage 'Format3DS.exe') -Algorithm SHA256).Hash.ToLower()
[System.IO.File]::WriteAllText((Join-Path $stage 'SHA256SUMS.txt'), "$hash  Format3DS.exe`r`n", (New-Object System.Text.UTF8Encoding $false))
$zip = Join-Path $dist "$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
$sig = (Get-AuthenticodeSignature $exe).Status

Write-Host ''
Write-Host "RELEASE READY  $zip" -ForegroundColor Green
Write-Host "  Version   : $version"
Write-Host "  Signature : $sig"
Write-Host "  SHA-256   : $hash"
