# Draws assets/icon.png (the NuGet package icon, 128x128) from the same geometry as assets/icon.svg.
# Windows only (System.Drawing). Run from anywhere: pwsh assets/make-icon.ps1
Add-Type -AssemblyName System.Drawing

$size = 128
$scale = $size / 32.0
$out = Join-Path $PSScriptRoot 'icon.png'

function New-Colour([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
$background = New-Colour '#0b0b0d'
$warp = New-Colour '#5d5d68'
$weft = New-Colour '#6ee7b7'

$bitmap = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)
$g.ScaleTransform($scale, $scale)

# Rounded square, radius 8.
$r = 8; $d = $r * 2
$path = [System.Drawing.Drawing2D.GraphicsPath]::new()
$path.AddArc(0, 0, $d, $d, 180, 90)
$path.AddArc(32 - $d, 0, $d, $d, 270, 90)
$path.AddArc(32 - $d, 32 - $d, $d, $d, 0, 90)
$path.AddArc(0, 32 - $d, $d, $d, 90, 90)
$path.CloseFigure()
$g.FillPath([System.Drawing.SolidBrush]::new($background), $path)

function New-Pen($colour, [float]$width, [bool]$round) {
    $pen = [System.Drawing.Pen]::new($colour, $width)
    if ($round) {
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    }
    $pen
}

$warpPen = New-Pen $warp 2.5 $true
foreach ($x in 9, 16, 23) { $g.DrawLine($warpPen, $x, 5, $x, 27) }

$weftPen = New-Pen $weft 3.5 $true
foreach ($y in 12, 20) { $g.DrawLine($weftPen, 5, $y, 27, $y) }

# Where a warp thread crosses over a weft thread.
$gapPen = New-Pen $background 4.5 $false
$overPen = New-Pen $warp 2.5 $false
foreach ($c in @(@(16, 9.5, 14.5), @(9, 17.5, 22.5), @(23, 17.5, 22.5))) {
    $g.DrawLine($gapPen, $c[0], $c[1], $c[0], $c[2])
    $g.DrawLine($overPen, $c[0], $c[1], $c[0], $c[2])
}

$g.Dispose()
$bitmap.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$bitmap.Dispose()
"Wrote $out"
