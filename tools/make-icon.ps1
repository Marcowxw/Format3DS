# Format3DS - generates assets\Format3DS.ico (microSD drawing) with System.Drawing.
# Multi-size ICO with PNG frames (16..256 px). Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'assets\Format3DS.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 32.0

    # Card body with the microSD notch (top-right cut and side step)
    $pts = @(
        (New-Object System.Drawing.PointF (5*$s), (2*$s)),
        (New-Object System.Drawing.PointF (22*$s), (2*$s)),
        (New-Object System.Drawing.PointF (27*$s), (7*$s)),
        (New-Object System.Drawing.PointF (27*$s), (14*$s)),
        (New-Object System.Drawing.PointF (25.5*$s), (16*$s)),
        (New-Object System.Drawing.PointF (27*$s), (18*$s)),
        (New-Object System.Drawing.PointF (27*$s), (30*$s)),
        (New-Object System.Drawing.PointF (5*$s), (30*$s))
    )
    $body = New-Object System.Drawing.Drawing2D.GraphicsPath
    $body.AddPolygon([System.Drawing.PointF[]]$pts)
    $bodyBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, $size), ([System.Drawing.Color]::FromArgb(255, 58, 64, 76)), ([System.Drawing.Color]::FromArgb(255, 30, 34, 42))
    $g.FillPath($bodyBrush, $body)
    if ($size -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 18, 20, 26)), ([single][Math]::Max(1, $s * 0.8))
        $g.DrawPath($pen, $body)
    }

    # Gold contacts
    $gold = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 232, 186, 74))
    for ($i = 0; $i -lt 4; $i++) {
        $g.FillRectangle($gold, [single]((7.5 + $i * 3.6) * $s), [single](4 * $s), [single](2.2 * $s), [single](6 * $s))
    }

    # Red label band with "3DS"
    $red = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 206, 17, 38))
    $g.FillRectangle($red, [single](5 * $s), [single](17 * $s), [single](22 * $s), [single](10 * $s))
    if ($size -ge 24) {
        $font = New-Object System.Drawing.Font 'Segoe UI', ([single](7.2 * $s)), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
        $fmt = New-Object System.Drawing.StringFormat
        $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
        $g.TextRenderingHint = 'AntiAliasGridFit'
        $rect = New-Object System.Drawing.RectangleF ([single](5 * $s)), ([single](17 * $s)), ([single](22 * $s)), ([single](10 * $s))
        $g.DrawString('3DS', $font, [System.Drawing.Brushes]::White, $rect, $fmt)
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$frames = @(); foreach ($sz in $sizes) { $frames += ,(New-Frame $sz) }

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$frames[$i].Length); $w.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f) }
$w.Close()

$ico = New-Object System.Drawing.Icon $out
Write-Host "OK  $out ($((Get-Item $out).Length) bytes, $($ico.Width)x$($ico.Height) default frame)"
$ico.Dispose()
