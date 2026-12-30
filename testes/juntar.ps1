# Junta capturas lado a lado. Uso: juntar.ps1 saida.png a.png b.png ...
param([string]$Saida, [Parameter(ValueFromRemainingArguments)][string[]]$Fotos)
Add-Type -AssemblyName System.Drawing
$imgs = @($Fotos | ForEach-Object { New-Object Drawing.Bitmap $_ })
$w = 10; $h = 0
foreach ($i in $imgs) { $w += $i.Width + 10; $h = [Math]::Max($h, $i.Height) }
$b = New-Object Drawing.Bitmap $w, ($h + 20)
$g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::Gray)
$x = 10
foreach ($i in $imgs) { $g.DrawImage($i, $x, 10, $i.Width, $i.Height); $x += $i.Width + 10; $i.Dispose() }
$g.Dispose(); $b.Save($Saida)
