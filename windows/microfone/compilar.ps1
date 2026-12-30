# Gera AloMic.dll, o componente que o serviço de som do Windows carrega. Precisa de um g++ (MinGW-w64) de 64 bits.
# Só é usado para compilar: o arquivo pronto não depende dele.
$ErrorActionPreference = 'Stop'
$gpp = (Get-Command g++ -ErrorAction SilentlyContinue).Source
if (-not $gpp) { throw 'Falta o g++ (MinGW-w64) para compilar o microfone.' }
Push-Location $PSScriptRoot
try {
    & $gpp -std=c++17 -O2 -Wall -Wextra -Wno-unused-parameter -fno-exceptions -fno-rtti -shared -static -s `
        '-Wl,--no-insert-timestamp' -o AloMic.dll AloMic.cpp AloMic.def -lole32 -ladvapi32 -luuid
    if ($LASTEXITCODE) { throw 'A compilação do microfone falhou.' }
}
finally { Pop-Location }
Get-Item "$PSScriptRoot\AloMic.dll" | Select-Object Name, Length
