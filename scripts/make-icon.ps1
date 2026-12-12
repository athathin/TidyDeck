# Draws TidyDeck's icon (a teal-to-blue rounded square holding three see-through white "boxes" of icons) as icon-256.png
# + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\TidyDeck\Assets'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function Add-Round($p, [float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
  $p.AddArc($x, $y, $r * 2, $r * 2, 180, 90)
  $p.AddArc($x + $w - $r * 2, $y, $r * 2, $r * 2, 270, 90)
  $p.AddArc($x + $w - $r * 2, $y + $h - $r * 2, $r * 2, $r * 2, 0, 90)
  $p.AddArc($x, $y + $h - $r * 2, $r * 2, $r * 2, 90, 90)
  $p.CloseFigure()
}

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  Add-Round $p (10 * $f) (10 * $f) (236 * $f) (236 * $f) (48 * $f)
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF ([float](256 * $f)), ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0x2E, 0xD3, 0xB7)), ([System.Drawing.Color]::FromArgb(255, 0x3B, 0x6E, 0xF5))
  $g.FillPath($grad, $p)
  # three boxes: a tall one on the left, two stacked on the right; each with a title strip and (when big enough) icon dots
  $boxes = @(@(46, 52, 74, 152), @(136, 52, 74, 68), @(136, 136, 74, 68))
  foreach ($b in $boxes) {
    $bp = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-Round $bp ($b[0] * $f) ($b[1] * $f) ($b[2] * $f) ($b[3] * $f) ([Math]::Max(1.5, 12 * $f))
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(110, 255, 255, 255))), $bp)
    $tp = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-Round $tp ($b[0] * $f) ($b[1] * $f) ($b[2] * $f) ([Math]::Max(2, 18 * $f)) ([Math]::Max(1, 9 * $f))
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 255, 255))), $tp)
    if ($s -ge 48) {
      $dot = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(235, 255, 255, 255))
      $rows = [Math]::Floor(($b[3] - 30) / 40)
      for ($r = 0; $r -lt $rows; $r++) { for ($c = 0; $c -lt 2; $c++) {
        $g.FillEllipse($dot, [float](($b[0] + 12 + $c * 30) * $f), [float](($b[1] + 30 + $r * 40) * $f), [float](20 * $f), [float](20 * $f)) } }
    }
  }
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
