# Rebuilds WBFonts-icon.png (1024 px) and WBFonts.ico from the shapes in WBFonts-icon.svg.
# The drawing below mirrors the SVG element for element; change both together.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RoundedRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}
function New-Color([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function New-Pen([string]$hex, [single]$width) {
    $pen = New-Object System.Drawing.Pen (New-Color $hex), $width
    $pen.StartCap = $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $pen
}

$art = New-Object System.Drawing.Bitmap 1024, 1024
$g = [System.Drawing.Graphics]::FromImage($art)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)
$ink = New-Object System.Drawing.SolidBrush (New-Color '#0D0F13')
$butter = New-Object System.Drawing.SolidBrush (New-Color '#F5C451')

$g.FillPath($ink, (New-RoundedRect 32 32 960 960 224))
$g.DrawPath((New-Pen '#596170' 48), (New-RoundedRect 186 392 452 452 56))
$mid = New-RoundedRect 258 308 452 452 56
$g.FillPath($ink, $mid); $g.DrawPath((New-Pen '#A7AFBD' 48), $mid)
$front = New-RoundedRect 330 196 508 508 64
$g.FillPath($butter, $front); $g.DrawPath((New-Pen '#0D0F13' 24), $front)
$letter = New-Pen '#0D0F13' 64
$g.DrawLines($letter, [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF 452, 600), (New-Object System.Drawing.PointF 584, 300), (New-Object System.Drawing.PointF 716, 600)))
$g.DrawLine($letter, 502, 496, 666, 496)
$g.Dispose()
$art.Save((Join-Path $PSScriptRoot 'WBFonts-icon.png'), [System.Drawing.Imaging.ImageFormat]::Png)

$sizes = 16, 24, 32, 48, 64, 128, 256
$images = New-Object 'System.Collections.Generic.List[byte[]]'
foreach ($size in $sizes) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.DrawImage($art, (New-Object System.Drawing.Rectangle 0, 0, $size, $size), (New-Object System.Drawing.Rectangle 0, 0, 1024, 1024), [System.Drawing.GraphicsUnit]::Pixel)
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $images.Add($stream.ToArray())
    $stream.Dispose(); $g.Dispose(); $bitmap.Dispose()
}
$art.Dispose()
$file = [System.IO.File]::Create((Join-Path $PSScriptRoot 'WBFonts.ico'))
$writer = New-Object System.IO.BinaryWriter $file
$writer.Write([UInt16]0); $writer.Write([UInt16]1); $writer.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dim); $writer.Write([byte]$dim); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([UInt16]1); $writer.Write([UInt16]32)
    $writer.Write([UInt32]$images[$i].Length); $writer.Write([UInt32]$offset)
    $offset += $images[$i].Length
}
foreach ($png in $images) { $writer.Write($png) }
$writer.Dispose()
"Wrote WBFonts-icon.png and WBFonts.ico"
