# Generates client/NoveraScanner/Assets/novera.ico (the Novera shield) with System.Drawing. Run once; the .ico is checked in.
param([string]$Out = (Join-Path $PSScriptRoot '..\client\NoveraScanner\Assets\novera.ico'))
Add-Type -AssemblyName System.Drawing

function New-ShieldPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 64.0
    function P($pts) { $arr = @(); for ($i = 0; $i -lt $pts.Count; $i += 2) { $arr += New-Object System.Drawing.PointF ($pts[$i] * $s), ($pts[$i + 1] * $s) }; ,$arr }

    $outer = New-Object System.Drawing.Drawing2D.GraphicsPath
    $outer.AddLines((P @(32,4, 54,12, 54,30)))
    $outer.AddBezier((32*0+54)*$s, 30*$s, 54*$s, 44*$s, 44.5*$s, 54.5*$s, 32*$s, 60*$s)
    $outer.AddBezier(32*$s, 60*$s, 19.5*$s, 54.5*$s, 10*$s, 44*$s, 10*$s, 30*$s)
    $outer.AddLines((P @(10,30, 10,12, 32,4)))
    $outer.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(244,244,244))), $outer)

    $inner = New-Object System.Drawing.Drawing2D.GraphicsPath
    $inner.AddLines((P @(32,9.5, 49,15.6, 49,30)))
    $inner.AddBezier(49*$s, 30*$s, 49*$s, 41.2*$s, 41.6*$s, 49.8*$s, 32*$s, 54.4*$s)
    $inner.AddBezier(32*$s, 54.4*$s, 22.4*$s, 49.8*$s, 15*$s, 41.2*$s, 15*$s, 30*$s)
    $inner.AddLines((P @(15,30, 15,15.6, 32,9.5)))
    $inner.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(20,20,20))), $inner)

    $n = New-Object System.Drawing.Drawing2D.GraphicsPath
    $n.AddPolygon((P @(22.5,42, 22.5,20, 26.6,20, 37.4,34.8, 37.4,20, 41.5,20, 41.5,42, 37.4,42, 26.6,27.2, 26.6,42)))
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(244,244,244))), $n)
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$images = foreach ($sz in $sizes) { ,(New-ShieldPng $sz) }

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
