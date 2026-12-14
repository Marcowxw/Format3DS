# Format3DS - end-to-end test on a virtual disk (VHD). Touches no real card.
# Run in an ELEVATED PowerShell:  powershell -ExecutionPolicy Bypass -File tests\vhd-e2e.ps1 [-SizeMB 4096]
#  1. Creates and attaches a VHD.
#  2. You format it with Format3DS (tick "Mostrar tambien discos fijos", pick "Msft Virtual Disk").
#  3. The script checks the result with Windows itself (partition table, FAT32, cluster size, chkdsk)
#     and then detaches and deletes the VHD.
param([int]$SizeMB = 4096)
$ErrorActionPreference = 'Stop'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Run this script from an elevated (administrator) PowerShell.' }

$vhd = Join-Path $env:TEMP ("Format3DS_e2e_{0}.vhd" -f (Get-Date -Format 'yyyyMMdd_HHmmss'))
$dp = Join-Path $env:TEMP 'Format3DS_e2e_diskpart.txt'

function Invoke-DiskPart([string[]]$lines) {
    Set-Content -Path $dp -Value $lines -Encoding ASCII
    $out = & diskpart.exe /s $dp
    if ($LASTEXITCODE -ne 0) { $out | Write-Host; throw "diskpart failed ($LASTEXITCODE)" }
}

Write-Host "Creating $SizeMB MB VHD: $vhd"
Invoke-DiskPart @("create vdisk file=`"$vhd`" maximum=$SizeMB type=expandable", "select vdisk file=`"$vhd`"", 'attach vdisk')
try {
    Start-Sleep -Seconds 2
    $disk = Get-Disk | Where-Object { $_.Location -eq $vhd }
    if (-not $disk) { throw 'Could not find the attached VHD disk.' }
    $n = $disk.Number
    Write-Host ''
    Write-Host "VHD attached as DISK $n ($($disk.FriendlyName), $([math]::Round($disk.Size/1MB)) MB)." -ForegroundColor Cyan
    Write-Host 'Now in Format3DS:' -ForegroundColor Cyan
    Write-Host "  - tick 'Mostrar tambien discos fijos'"
    Write-Host "  - select 'Disco $n ... Msft Virtual Disk'"
    Write-Host "  - press 'Formatear' and wait until it finishes"
    Read-Host 'Press ENTER here when Format3DS has finished'

    $fail = 0
    function Check([bool]$ok, [string]$what) {
        if ($ok) { Write-Host "  [OK]    $what" -ForegroundColor Green }
        else { Write-Host "  [FAIL]  $what" -ForegroundColor Red; $script:fail++ }
    }

    Update-HostStorageCache
    $disk = Get-Disk -Number $n
    $parts = @(Get-Partition -DiskNumber $n)
    Check ($disk.PartitionStyle -eq 'MBR') "partition style MBR (got $($disk.PartitionStyle))"
    Check ($parts.Count -eq 1) "exactly one partition (got $($parts.Count))"
    $p = $parts[0]
    Check ($p.MbrType -eq 12) "partition type 0x0C FAT32 LBA (got $($p.MbrType))"
    Check ($p.Offset -eq 4MB) "partition starts at 4 MiB (got $($p.Offset))"
    $v = $p | Get-Volume
    Check ($v.FileSystem -eq 'FAT32') "file system FAT32 (got $($v.FileSystem))"
    Check ($v.AllocationUnitSize -eq 32768) "cluster size 32 KB (got $($v.AllocationUnitSize))"
    Check ($v.FileSystemLabel -eq '3DS') "label '3DS' (got '$($v.FileSystemLabel)')"
    if ($p.DriveLetter) {
        $root = "$($p.DriveLetter):"
        Set-Content -Path "$root\test.txt" -Value 'Format3DS e2e write test'
        Check ((Get-Content "$root\test.txt") -eq 'Format3DS e2e write test') 'write and read back a file'
        Remove-Item "$root\test.txt"
        $chk = & chkdsk.exe $root 2>&1
        $chk | Select-Object -Last 12 | ForEach-Object { Write-Host "      $_" }
        Check ($LASTEXITCODE -eq 0) "chkdsk (read-only) found no errors (exit $LASTEXITCODE)"
    } else { Check $false 'volume has a drive letter' }
    Write-Host ''
    if ($fail -eq 0) { Write-Host 'END-TO-END TEST PASSED' -ForegroundColor Green } else { Write-Host "END-TO-END TEST FAILED ($fail)" -ForegroundColor Red }
}
finally {
    Write-Host 'Detaching and deleting the VHD...'
    try { Invoke-DiskPart @("select vdisk file=`"$vhd`"", 'detach vdisk') } catch { Write-Host $_ }
    Remove-Item $vhd, $dp -ErrorAction SilentlyContinue
}
