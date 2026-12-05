# Generates client/NoveraScanner/Assets/novera.ico from Assets/novera-logo.png with System.Drawing. Run once; the .ico is checked in.
param(
    [string]$Src = (Join-Path $PSScriptRoot '..\client\NoveraScanner\Assets\novera-logo.png'),
    [string]$Out = (Join-Path $PSScriptRoot '..\client\NoveraScanner\Assets\novera.ico')
)
Add-Type -AssemblyName System.Drawing

$logo = [System.Drawing.Bitmap]::FromFile((Resolve-Path $Src))

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [Math]::Max(1.0, $size * 0.04)
    $w = $size - 2 * $pad
    $r = [Math]::Max(2.0, $size * 0.22)
    $d = $r * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, $d, $d, 180, 90)
    $path.AddArc($pad + $w - $d, $pad, $d, $d, 270, 90)
    $path.AddArc($pad + $w - $d, $pad + $w - $d, $d, $d, 0, 90)
    $path.AddArc($pad, $pad + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (
        [System.Drawing.PointF]::new(0, 0),
        [System.Drawing.PointF]::new($size, $size),
        [System.Drawing.Color]::FromArgb(255, 24, 24, 29),
        [System.Drawing.Color]::FromArgb(255, 13, 14, 18)
    )
    $g.FillPath($bgBrush, $path)
    $bgBrush.Dispose()

    $penW = [Math]::Max(1.0, $size * 0.025)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 52, 53, 62)), $penW
    $g.DrawPath($pen, $path)
    $pen.Dispose()
    $path.Dispose()

    $inner = [float]($size * 0.88)
    $offset = [float](($size - $inner) / 2.0)
    $g.DrawImage($logo, [System.Drawing.RectangleF]::new($offset, $offset, $inner, $inner))
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$images = foreach ($sz in $sizes) { ,(New-IconPng $sz) }
$logo.Dispose()

New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $len = $images[$i].Length
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz }))); $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Close()
"Icon written: $Out"
