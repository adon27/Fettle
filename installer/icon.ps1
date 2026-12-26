# Draws src/Fettle.App/fettle.ico and the installer's pictures: the same mark as Mark.Icon in Desktop.cs. Only needed when the mark changes.
Add-Type -AssemblyName System.Drawing
$pngs = foreach ($size in 16, 20, 24, 32, 48, 64, 256) {
    $b = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.ScaleTransform($size / 24, $size / 24)
    $dark = [Drawing.Color]::FromArgb(15, 16, 16); $plate = New-Object Drawing.SolidBrush $dark; $line = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(236, 238, 238))
    $g.FillRectangle($plate, 0, 0, 24, 24); $g.FillRectangle($line, 4, 5, 16, 11); $g.FillRectangle($line, 2, 17, 20, 2.5)
    $pen = New-Object Drawing.Pen $dark, 2
    $g.DrawLines($pen, [Drawing.PointF[]]@((New-Object Drawing.PointF 8.5, 10.3), (New-Object Drawing.PointF 11, 12.8), (New-Object Drawing.PointF 15.7, 7.8)))
    $g.Dispose(); $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $size; Bytes = $m.ToArray() }
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create((Join-Path $PSScriptRoot '..\src\Fettle.App\fettle.ico')))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count); $at = 6 + 16 * $pngs.Count
foreach ($p in $pngs) { $w.Write([byte]($p.Size % 256)); $w.Write([byte]($p.Size % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$p.Bytes.Length); $w.Write([uint32]$at); $at += $p.Bytes.Length }
foreach ($p in $pngs) { $w.Write($p.Bytes) }
$w.Dispose()

function Save-Picture($name, $width, $height, $mark) {
    $b = New-Object Drawing.Bitmap $width, $height; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::FromArgb(15, 16, 16)); $g.InterpolationMode = 'HighQualityBicubic'
    $icon = [Drawing.Image]::FromStream((New-Object IO.MemoryStream (, ($pngs | Where-Object Size -eq 256).Bytes)))
    $g.DrawImage($icon, [int](($width - $mark) / 2), [int](($height - $mark) / 2), $mark, $mark); $g.Dispose()
    $b.Save((Join-Path $PSScriptRoot $name), [Drawing.Imaging.ImageFormat]::Png)
}
Save-Picture 'small.png' 174 174 174
Save-Picture 'side.png' 328 628 200
