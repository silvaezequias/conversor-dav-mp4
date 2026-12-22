param([Parameter(Mandatory = $true)][string]$OutDir)
# Gera icon.ico (vários tamanhos, PNG dentro) e icon.png (256px) do Conversor DAV para MP4.
# Logo no padrão da Magistral Prime, desenhado em grade de 64: quadrado preto, tela branca e botão de reproduzir.
Add-Type -AssemblyName System.Drawing

function Add-Box($g, $color, [single]$k, [single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $x *= $k; $y *= $k; $w *= $k; $h *= $k; $d = [Math]::Max(0.1, 2 * $r * $k)
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $b = New-Object System.Drawing.SolidBrush $color
    $g.FillPath($b, $p); $b.Dispose(); $p.Dispose()
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    $k = $s / 64
    $black = [System.Drawing.Color]::Black; $white = [System.Drawing.Color]::White; $gray = [System.Drawing.Color]::FromArgb(140, 140, 140)
    Add-Box $g $black $k 0 0 64 64 15
    Add-Box $g $gray $k 16 9 32 14 5
    Add-Box $g $black $k 6 14 52 44 12
    Add-Box $g $white $k 9 17 46 37 9
    # triângulo com cantos arredondados: preenchido e contornado com a mesma cor
    $tri = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(28.5 * $k, 26.7 * $k),
        [System.Drawing.PointF]::new(28.5 * $k, 44.3 * $k),
        [System.Drawing.PointF]::new(41.3 * $k, 35.5 * $k))
    $pen = New-Object System.Drawing.Pen $black, (3 * $k)
    $pen.LineJoin = 'Round'
    $g.FillPolygon([System.Drawing.Brushes]::Black, $tri)
    $g.DrawPolygon($pen, $tri)
    $pen.Dispose()
    $g.Dispose()
    return $bmp
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = foreach ($s in $sizes) {
    $b = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $b.Save((Join-Path $OutDir 'icon.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose()
    , $ms.ToArray()
}

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $bw.Write($png) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'icon.ico'), $out.ToArray())
