# Format3DS - build script. Uses the C# compiler that ships with Windows (.NET Framework 4.x).
# No Visual Studio or .NET SDK required.
# Usage:  powershell -ExecutionPolicy Bypass -File build.ps1 [-Test]
param([switch]$Test)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe (.NET Framework 4.x) not found' }

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
$src = @(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName })
$refs = @('/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll')
$common = @('/nologo', '/optimize+', '/platform:anycpu', '/warn:4', '/codepage:65001', '/utf8output') + $refs

# Application (requires administrator through app.manifest)
$icon = Join-Path $root 'assets\Format3DS.ico'
$appArgs = $common + @('/target:winexe', "/out:$bin\Format3DS.exe", "/win32manifest:$root\app.manifest")
if (Test-Path $icon) { $appArgs += "/win32icon:$icon" }
& $csc @appArgs @src
if ($LASTEXITCODE -ne 0) { throw 'Format3DS.exe failed to compile' }
Write-Host "OK  $bin\Format3DS.exe"

# Self-test runner (works on disk images only, no administrator needed)
$tests = @(Get-ChildItem (Join-Path $root 'tests') -Filter *.cs | ForEach-Object { $_.FullName })
& $csc @common '/target:exe' "/out:$bin\Format3DS.Tests.exe" '/main:Format3DS.SelfTest' @src @tests
if ($LASTEXITCODE -ne 0) { throw 'Format3DS.Tests.exe failed to compile' }
Write-Host "OK  $bin\Format3DS.Tests.exe"

if ($Test) {
    $tmp = Join-Path $env:TEMP 'Format3DS_tests'
    & "$bin\Format3DS.Tests.exe" $tmp
    if ($LASTEXITCODE -ne 0) { throw 'Self-tests FAILED' }
}
