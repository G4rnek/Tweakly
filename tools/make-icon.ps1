# Generuje Tweakly.ico (błyskawica w zaokrąglonym kwadracie) w kilku rozmiarach
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\Tweakly.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $k = $s / 24.0
    # tło: zaokrąglony kwadrat z delikatnym gradientem
    $r = 6.5 * $k; $d = 2 * $r
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($s - $d - 0.01, 0, $d, $d, 270, 90)
    $path.AddArc($s - $d - 0.01, $s - $d - 0.01, $d, $d, 0, 90); $path.AddArc(0, $s - $d - 0.01, $d, $d, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 232, 140, 102)), ([System.Drawing.Color]::FromArgb(255, 196, 94, 62)), 90
    $g.FillPath($grad, $path)
    # błyskawica
    $pts = @(@(13.2, 3.2), @(5.6, 13.4), @(11.2, 13.4), @(10.4, 20.8), @(18.4, 10.4), @(12.8, 10.4)) |
        ForEach-Object { New-Object System.Drawing.PointF ($_[0] * $k), ($_[1] * $k) }
    $bolt = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bolt.AddPolygon([System.Drawing.PointF[]]$pts)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([Math]::Max(1, 1.2 * $k))
    $pen.LineJoin = 'Round'
    $g.FillPath([System.Drawing.Brushes]::White, $bolt)
    $g.DrawPath($pen, $bolt)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $bmp.Dispose()
}
# zapis ICO z wpisami PNG
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $b = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"OK $out"
