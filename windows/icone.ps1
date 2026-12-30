# Desenha windows\alo.ico: o botão do app. As formas são as mesmas de android\res\drawable\ic_mark.xml (grade de 108).
Add-Type -AssemblyName PresentationCore, WindowsBase
$fundo = '#E8EFEE', '#D6E3E1'
$camadas = @(
    @{ Cor = '#1D5560'; Forma = 'M32,60 A22,22 0 1 1 76,60 A22,22 0 1 1 32,60 Z' }
    @{ Cor = '#FFFFFF'; Forma = 'M54,46.5 A4.8,4.8 0 0 1 58.8,51.3 V59.2 A4.8,4.8 0 0 1 54,64 A4.8,4.8 0 0 1 49.2,59.2 V51.3 A4.8,4.8 0 0 1 54,46.5 Z' }
    @{ Cor = '#FFFFFF'; Traço = 3; Forma = 'M44,58.5 A10,10 0 0 0 64,58.5 M54,68.5 V73.5 M49.5,74 H58.5' }
    @{ Cor = '#FF5A3C'; Traço = 6; Forma = 'M34.91,35.57 A31,31 0 0 1 73.09,35.57' }
)
function Get-Color($texto) { [Windows.Media.ColorConverter]::ConvertFromString($texto) }

$pngs = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $k = $size / 72                                     # o ícone mostra os 72 do meio da grade de 108
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform $k, $k))
    $gradiente = New-Object Windows.Media.LinearGradientBrush (Get-Color $fundo[0]), (Get-Color $fundo[1]), 90
    $dc.DrawRoundedRectangle($gradiente, $null, (New-Object Windows.Rect 0, 0, 72, 72), 16, 16)
    # No Windows não há corte redondo: o desenho pode ser um pouco maior que no Android
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform 1.12, 1.12, 36, 36))
    $dc.PushTransform((New-Object Windows.Media.TranslateTransform -18, -18))
    foreach ($c in $camadas) {
        $cor = New-Object Windows.Media.SolidColorBrush (Get-Color $c.Cor)
        $forma = [Windows.Media.Geometry]::Parse($c.Forma)
        if ($c.Traço) {
            $caneta = New-Object Windows.Media.Pen $cor, $c.Traço
            $caneta.StartLineCap = $caneta.EndLineCap = $caneta.LineJoin = 'Round'
            $dc.DrawGeometry($null, $caneta, $forma)
        } else { $dc.DrawGeometry($cor, $null, $forma) }
    }
    $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $png = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object IO.MemoryStream
    $png.Save($ms)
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
Copy-Item "$PSScriptRoot\alo.ico" "$PSScriptRoot\..\docs\favicon.ico"
