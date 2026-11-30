# Draws the TrayQuota app icon (dark tile, green/amber/red gauge, white needle) at every size Windows uses
# and writes assets\TrayQuota.ico (PNG entries) plus assets\icon-256.png.
Add-Type -AssemblyName System.Drawing
$dir = $PSScriptRoot

function Get-Color([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function New-Pen([string]$hex, [float]$w) { $p = New-Object System.Drawing.Pen (Get-Color $hex), $w; $p.StartCap = 'Round'; $p.EndCap = 'Round'; $p }

function New-IconBitmap([int]$size) {
    $k = $size / 256.0
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($k, $k)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 64
    $path.AddArc(8, 8, $r, $r, 180, 90); $path.AddArc(248 - $r, 8, $r, $r, 270, 90)
    $path.AddArc(248 - $r, 248 - $r, $r, $r, 0, 90); $path.AddArc(8, 248 - $r, $r, $r, 90, 90); $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush (Get-Color '#1E2230')), $path)
    # Thicker strokes at tiny sizes so the gauge still reads at 16px.
    $w = if ($size -le 24) { 30 } else { 22 }
    $arc = New-Object System.Drawing.Rectangle 52, 56, 152, 152
    $g.DrawArc((New-Pen '#2FA84F' $w), $arc, 135, 150)
    $g.DrawArc((New-Pen '#E8A317' $w), $arc, 297, 60)
    $g.DrawArc((New-Pen '#E5484D' $w), $arc, 369, 36)
    $g.DrawLine((New-Pen '#F2F4F8' ([float]$(if ($size -le 24) { 18 } else { 12 }))), 128, 132, 176, 92)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush (Get-Color '#F2F4F8')), 114, 118, 28, 28)
    $g.Dispose()
    $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = foreach ($s in $sizes) {
    $b = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $b.Save((Join-Path $dir 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose()
    , $ms.ToArray()
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $dir 'TrayQuota.ico'), $out.ToArray())
"wrote $(Join-Path $dir 'TrayQuota.ico') ($($out.Length) bytes, sizes $($sizes -join ','))"
