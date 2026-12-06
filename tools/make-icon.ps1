# Draws the app icon (a lightning bolt over a fader on a graphite tile) and writes BorderMix.ico
# with PNG frames from 16 to 256 px, plus icon.png (256 px) for the README.
# Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param([string]$OutDir = (Join-Path $PSScriptRoot '..\assets'))

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0
    $g.ScaleTransform($s, $s)

    # Graphite tile with a soft top light.
    $r = 56; $pad = 8; $w = 256 - 2 * $pad
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($pad, $pad, 2 * $r, 2 * $r, 180, 90)
    $tile.AddArc($pad + $w - 2 * $r, $pad, 2 * $r, 2 * $r, 270, 90)
    $tile.AddArc($pad + $w - 2 * $r, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $tile.AddArc($pad, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $tile.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 8), (New-Object System.Drawing.Point 0, 248), ([System.Drawing.Color]::FromArgb(0x2C, 0x2D, 0x33)), ([System.Drawing.Color]::FromArgb(0x16, 0x17, 0x19))
    $g.FillPath($bg, $tile)
    $rim = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(0x3A, 0x3B, 0x41)), 4
    $g.DrawPath($rim, $tile)

    # Fader: a track with a pill handle, like the sliders in the app.
    $track = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0x3A, 0x3B, 0x41))
    $fill = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0xC4, 0x5F, 0x26))
    $g.FillRectangle($track, 58, 194, 140, 12)
    $g.FillRectangle($fill, 58, 194, 92, 12)
    $pill = New-Object System.Drawing.Drawing2D.GraphicsPath
    $pill.AddArc(124, 182, 36, 36, 90, 180)
    $pill.AddArc(144, 182, 36, 36, 270, 180)
    $pill.CloseFigure()
    $accent = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0xFF, 0x7A, 0x2E))
    $g.FillPath($accent, $pill)
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(0x1C, 0x1D, 0x20)), 6
    $g.DrawPath($edge, $pill)

    # Lightning bolt.
    $pts = @(
        (New-Object System.Drawing.PointF 146, 34),
        (New-Object System.Drawing.PointF 84, 118),
        (New-Object System.Drawing.PointF 124, 118),
        (New-Object System.Drawing.PointF 106, 176),
        (New-Object System.Drawing.PointF 174, 92),
        (New-Object System.Drawing.PointF 134, 92),
        (New-Object System.Drawing.PointF 158, 34)
    )
    $bolt = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 34), (New-Object System.Drawing.Point 0, 176), ([System.Drawing.Color]::FromArgb(0xFF, 0xB0, 0x6A)), ([System.Drawing.Color]::FromArgb(0xFF, 0x6A, 0x1E))
    $g.FillPolygon($bolt, [System.Drawing.PointF[]]$pts)

    $g.Dispose()
    return $bmp
}

# Small frames as classic 32-bit DIBs (every reader understands them), 256 px as PNG (keeps the file small).
function Get-Dib([System.Drawing.Bitmap]$bmp) {
    $sz = $bmp.Width
    $rect = New-Object System.Drawing.Rectangle 0, 0, $sz, $sz
    $bits = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $raw = New-Object byte[] ($bits.Stride * $sz)
    [System.Runtime.InteropServices.Marshal]::Copy($bits.Scan0, $raw, 0, $raw.Length)
    $bmp.UnlockBits($bits)
    $maskRow = [int][Math]::Floor(($sz + 31) / 32) * 4
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    # BITMAPINFOHEADER: height counts the colour rows and the AND mask rows.
    $w.Write([UInt32]40); $w.Write([Int32]$sz); $w.Write([Int32]($sz * 2)); $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]0); $w.Write([UInt32]($sz * $sz * 4 + $maskRow * $sz)); $w.Write([Int32]0); $w.Write([Int32]0); $w.Write([UInt32]0); $w.Write([UInt32]0)
    for ($y = $sz - 1; $y -ge 0; $y--) { $w.Write($raw, $y * $bits.Stride, $sz * 4) } # bottom-up BGRA rows
    $w.Write((New-Object byte[] ($maskRow * $sz)))                                       # empty AND mask: alpha does the work
    $w.Flush()
    return $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = @()
foreach ($sz in $sizes) {
    $bmp = New-Frame $sz
    if ($sz -ge 256) {
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Save((Join-Path $OutDir 'icon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
        $data = $ms.ToArray()
    }
    else { $data = Get-Dib $bmp }
    $bmp.Dispose()
    $frames += , @($sz, $data)
}

# ICO container: header, one directory entry per frame, then the PNG data.
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $sz = $f[0]; $data = $f[1]
    $b = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($f in $frames) { $bw.Write([byte[]]$f[1]) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'BorderMix.ico'), $out.ToArray())
Write-Output "Wrote $(Join-Path $OutDir 'BorderMix.ico') with $($frames.Count) frames"
