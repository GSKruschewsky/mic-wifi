# Gera pronto\Alo.exe usando o compilador C# que já vem no Windows. Não precisa instalar nada.
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$out = Join-Path (Split-Path $PSScriptRoot) 'pronto\Alo.exe'
if (-not (Test-Path "$PSScriptRoot\alo.ico")) { & "$PSScriptRoot\icone.ps1" }
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
$refs = 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'WPF\WindowsBase.dll', 'System.Xaml.dll', 'System.dll', 'System.Core.dll', 'System.ServiceProcess.dll' |
    ForEach-Object { "/reference:$net\$_" }
if (-not (Test-Path "$PSScriptRoot\microfone\AloMic.dll")) { & "$PSScriptRoot\microfone\compilar.ps1" }
& "$net\csc.exe" /nologo /unsafe /target:winexe /platform:anycpu /optimize+ /warn:4 /codepage:65001 "/out:$out" `
    "/win32icon:$PSScriptRoot\alo.ico" "/win32manifest:$PSScriptRoot\app.manifest" `
    "/resource:$PSScriptRoot\src\MainWindow.xaml,MainWindow.xaml" "/resource:$PSScriptRoot\alo.ico,alo.ico" "/resource:$PSScriptRoot\microfone\AloMic.dll,AloMic.dll" `
    $refs "$PSScriptRoot\src\*.cs"
if ($LASTEXITCODE) { throw 'A compilação do app Windows falhou.' }
Get-Item $out | Select-Object Name, Length
