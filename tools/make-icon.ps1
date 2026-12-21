# Draws app.ico: a large video thumbnail, a lightning bolt, a small thumbnail.
# Run with Windows PowerShell:  powershell -File tools\make-icon.ps1
param([string]$Out = (Join-Path $PSScriptRoot '..\app.ico'))

Add-Type -AssemblyName System.Drawing

function Draw-Thumb($g, [single]$x, [single]$y, [single]$w, [single]$h) {
    $fill = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 52, 120, 200))
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 20, 50, 95)), ([single]($w / 14))
    $g.FillRectangle($fill, $x, $y, $w, $h)
    $g.DrawRectangle($edge, $x, $y, $w, $h)
    $cx = $x + $w / 2; $cy = $y + $h / 2; $r = $h * 0.26
    $tri = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ([single]($cx - $r * 0.8)), ([single]($cy - $r))),
        (New-Object System.Drawing.PointF ([single]($cx - $r * 0.8)), ([single]($cy + $r))),
        (New-Object System.Drawing.PointF ([single]($cx + $r)), ([single]$cy)))
    $g.FillPolygon([System.Drawing.Brushes]::White, $tri)
    $fill.Dispose(); $edge.Dispose()
}

function Draw-Icon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $size / 256.0
    $g.ScaleTransform($k, $k)

    Draw-Thumb $g 8 76 124 104      # large original
    Draw-Thumb $g 190 104 58 48     # small copy

    $bolt = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF 178, 10),
        (New-Object System.Drawing.PointF 132, 138),
        (New-Object System.Drawing.PointF 158, 138),
        (New-Object System.Drawing.PointF 138, 246),
        (New-Object System.Drawing.PointF 190, 112),
        (New-Object System.Drawing.PointF 163, 112),
        (New-Object System.Drawing.PointF 190, 10))
    $yellow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 200, 20))
    $outline = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 150, 95, 0)), 6
    $outline.LineJoin = 'Round'
    $g.FillPolygon($yellow, $bolt)
    $g.DrawPolygon($outline, $bolt)

    $yellow.Dispose(); $outline.Dispose(); $g.Dispose()
    return $bmp
}

# 256 px is stored as PNG; smaller sizes as classic 32-bit bitmaps.
function Get-ImageBytes($bmp) {
    $s = $bmp.Width
    $ms = New-Object System.IO.MemoryStream
    if ($s -ge 256) {
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        return ,$ms.ToArray()
    }
    $w = New-Object System.IO.BinaryWriter $ms
    $maskRow = [int]([math]::Ceiling($s / 32.0) * 4)
    $w.Write([int]40); $w.Write([int]$s); $w.Write([int]($s * 2))
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]0)
    $w.Write([int]($s * $s * 4 + $maskRow * $s))
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    $w.Write((New-Object byte[] ($maskRow * $s)))
    $w.Flush()
    return ,$ms.ToArray()
}

$sizes = 16, 32, 48, 256
$images = foreach ($s in $sizes) { $b = Draw-Icon $s; , (Get-ImageBytes $b); $b.Dispose() }

$fs = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$images[$i].Length); $w.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write([byte[]]$img) }
$w.Flush(); $fs.Close()
"Wrote $Out"
