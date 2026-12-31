# Gera pronto\Alo.exe usando o compilador C# que já vem no Windows. Não precisa instalar nada.
# Para gerar em outro lugar (com o Alô aberto, o Windows não deixa trocar o arquivo): compilar.ps1 -Saida caminho\Alo.exe
param([string]$Saida)
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$out = if ($Saida) { $Saida } else { Join-Path (Split-Path $PSScriptRoot) 'pronto\Alo.exe' }
if (-not (Test-Path "$PSScriptRoot\alo.ico")) { & "$PSScriptRoot\icone.ps1" }
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
$refs = 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'WPF\WindowsBase.dll', 'System.Xaml.dll', 'System.dll', 'System.Core.dll',
    'System.ServiceProcess.dll', 'System.IO.Compression.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll' | ForEach-Object { "/reference:$net\$_" }
# O pacote do VB-CABLE vai dentro do Alo.exe exatamente como a VB-Audio publica (ver vb-cable\LEIA.txt).
$cabo = "$PSScriptRoot\vb-cable\VBCABLE_Driver_Pack46.zip"
if ((Get-FileHash $cabo -Algorithm SHA256).Hash -ne 'BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90') {
    throw 'O pacote do VB-CABLE não é o original da VB-Audio.'
}
& "$net\csc.exe" /nologo /unsafe /target:winexe /platform:anycpu /optimize+ /warn:4 /codepage:65001 "/out:$out" `
    "/win32icon:$PSScriptRoot\alo.ico" "/win32manifest:$PSScriptRoot\app.manifest" `
    "/resource:$PSScriptRoot\src\MainWindow.xaml,MainWindow.xaml" "/resource:$PSScriptRoot\alo.ico,alo.ico" "/resource:$cabo,VBCABLE_Driver_Pack46.zip" `
    $refs "$PSScriptRoot\src\*.cs"
if ($LASTEXITCODE) { throw 'A compilação do app Windows falhou.' }
Get-Item $out | Select-Object Name, Length
