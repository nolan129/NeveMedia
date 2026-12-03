#requires -Version 7
<#
  Regenerates the NeveMedia application icon: a rounded violet square with a white play button.
  Output: src/Desktop/Assets/NeveMedia.ico (16..256 px, PNG-compressed entries) and src/Desktop/Assets/NeveMedia-256.png.
  Run only when the design changes; the generated files are committed.
#>
param([string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src/Desktop/Assets'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RoundedRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90); $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure(); return $path
}

function New-IconBitmap([int]$size) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.InterpolationMode = 'HighQualityBicubic'
        $g.Clear([System.Drawing.Color]::Transparent)
        $margin = [single]($size * 0.03); $side = [single]($size - 2 * $margin); $radius = [single]($side * 0.24)
        $bg = New-RoundedRect $margin $margin $side $side $radius
        $gradient = [System.Drawing.Drawing2D.LinearGradientBrush]::new([System.Drawing.PointF]::new(0, 0), [System.Drawing.PointF]::new($size, $size),
            [System.Drawing.ColorTranslator]::FromHtml('#A68BFF'), [System.Drawing.ColorTranslator]::FromHtml('#5B3FD0'))
        $g.FillPath($gradient, $bg)
        # Play triangle, shifted right so it looks optically centred; rounded corners via a same-colour round-joined pen.
        $cx = $size * 0.54; $cy = $size * 0.5; $halfH = $size * 0.205; $halfW = $size * 0.17
        $points = [System.Drawing.PointF[]]@(
            [System.Drawing.PointF]::new($cx - $halfW, $cy - $halfH),
            [System.Drawing.PointF]::new($cx - $halfW, $cy + $halfH),
            [System.Drawing.PointF]::new($cx + $halfW * 1.25, $cy))
        $white = [System.Drawing.Brushes]::White
        $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::White, [single]([math]::Max(1, $size * 0.07)))
        $pen.LineJoin = 'Round'
        $g.FillPolygon($white, $points); $g.DrawPolygon($pen, $points)
        $pen.Dispose(); $gradient.Dispose(); $bg.Dispose()
    }
    finally { $g.Dispose() }
    return $bmp
}

function Get-PngBytes($bitmap) {
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    return , $stream.ToArray()
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$images = foreach ($size in $sizes) { $bmp = New-IconBitmap $size; try { [pscustomobject]@{ Size = $size; Png = (Get-PngBytes $bmp) } } finally { $bmp.Dispose() } }

$ico = [System.IO.MemoryStream]::new(); $w = [System.IO.BinaryWriter]::new($ico)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($image in $images) {
    $dimension = if ($image.Size -ge 256) { 0 } else { $image.Size }
    $w.Write([byte]$dimension); $w.Write([byte]$dimension); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$image.Png.Length); $w.Write([uint32]$offset)
    $offset += $image.Png.Length
}
foreach ($image in $images) { $w.Write($image.Png) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'NeveMedia.ico'), $ico.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'NeveMedia-256.png'), ($images | Where-Object Size -eq 256).Png)
Write-Host ("Wrote {0} ({1} sizes) and NeveMedia-256.png" -f (Join-Path $OutDir 'NeveMedia.ico'), $images.Count)
