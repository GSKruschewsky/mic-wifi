# Desenha windows\alo.ico: o "ô" do Alô, com o acento em forma de onda de Wi-Fi.
Add-Type -AssemblyName System.Drawing
$pngs = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $k = $size / 100
    $r = 44 * $k
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $r, $r, 180, 90)
    $path.AddArc($size - $r, 0, $r, $r, 270, 90)
    $path.AddArc($size - $r, $size - $r, $r, $r, 0, 90)
    $path.AddArc(0, $size - $r, $r, $r, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 90, 60))), $path)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), (12 * $k)
    $pen.StartCap = $pen.EndCap = 'Round'
    # círculo com centro em (50, 60) e raio 17; acento no mesmo centro, raio 38
    $g.DrawEllipse($pen, 33 * $k, 43 * $k, 34 * $k, 34 * $k)
    $g.DrawArc($pen, 12 * $k, 22 * $k, 76 * $k, 76 * $k, 232, 76)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $size; Bytes = $ms.ToArray() }
}
$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $w.Write([byte]($p.Size % 256)); $w.Write([byte]($p.Size % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$p.Bytes.Length); $w.Write([uint32]$offset)
    $offset += $p.Bytes.Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p.Bytes) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'alo.ico'), $out.ToArray())
