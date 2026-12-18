param([Parameter(Mandatory = $true)][string]$OutDir)
# Gera icon.ico (vários tamanhos, PNG dentro) e icon.png (256px) do Conversor DAV para MP4.
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)

    $m = [Math]::Max(0.5, $s * 0.04); $w = $s - 2 * $m; $d = [Math]::Max(3, $w * 0.44)
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($m, $m, $d, $d, 180, 90)
    $p.AddArc($m + $w - $d, $m, $d, $d, 270, 90)
    $p.AddArc($m + $w - $d, $m + $w - $d, $d, $d, 0, 90)
    $p.AddArc($m, $m + $w - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $rect = [System.Drawing.RectangleF]::new($m, $m, $w, $w)
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(48, 145, 255)), ([System.Drawing.Color]::FromArgb(10, 66, 180)), 90
    $g.FillPath($br, $p)

    $text = $s -ge 40
    $cx = $s / 2
    $cy = if ($text) { $s * 0.40 } else { $s / 2 }
    $t = if ($text) { $s * 0.38 } else { $s * 0.52 }
    $tri = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($cx - $t * 0.36, $cy - $t / 2),
        [System.Drawing.PointF]::new($cx - $t * 0.36, $cy + $t / 2),
        [System.Drawing.PointF]::new($cx + $t * 0.52, $cy))
    $g.FillPolygon([System.Drawing.Brushes]::White, $tri)

    if ($text) {
        $f = New-Object System.Drawing.Font 'Segoe UI', ($s * 0.18), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
        $sf = New-Object System.Drawing.StringFormat
        $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
        $g.DrawString('MP4', $f, [System.Drawing.Brushes]::White, [System.Drawing.RectangleF]::new(0, $s * 0.61, $s, $s * 0.26), $sf)
    }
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
