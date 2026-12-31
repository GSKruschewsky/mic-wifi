#!/bin/bash
# Alo.exe de verdade + celular simulado + um "Discord" que escuta o Microfone Alô (nada é salvo). Uso (Git Bash): ponta-a-ponta.sh [pasta para os resultados] [recusa|criar]
# Troca o alo.ini durante o teste e devolve o original no fim.
cd "$(dirname "$0")"
OUT=$(cygpath -m "${1:-build}"); JDK=$(ls -d ../ferramentas/jdk/*/)
INI="$(cygpath "$APPDATA")/Alo/alo.ini"
mkdir -p "$(dirname "$INI")" build/classes "$OUT"
[ -f "$INI" ] && cp "$INI" build/alo.ini.original
limpar() {
  [ -n "$PC" ] && powershell -NoProfile -Command "Get-Process Alo -ErrorAction SilentlyContinue | Where-Object Path -eq '$(cygpath -w ../pronto/Alo.exe)' | Stop-Process"
  if [ -f build/alo.ini.original ]; then mv build/alo.ini.original "$INI"; else rm -f "$INI"; rmdir "$(dirname "$INI")" 2>/dev/null; fi
}
trap limpar EXIT
if tasklist | grep -qi '^Alo.exe'; then echo "Feche o Alô antes de testar."; PC=; exit 1; fi
printf 'id=11111111-2222-3333-4444-555555555555\r\ncelular=127.0.0.1\r\n' > "$INI"
(cd .. && MSYS2_ARG_CONV_EXCL='*' "$(cygpath "$WINDIR")/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /unsafe /nowarn:649 /codepage:65001 /platform:x64 /reference:System.ServiceProcess.dll /reference:System.IO.Compression.dll /reference:WPF\\WindowsBase.dll /reference:WPF\\PresentationCore.dll /reference:WPF\\PresentationFramework.dll /reference:System.Xaml.dll /out:testes\\build\\MicTest.exe testes\\MicTest.cs windows\\src\\{MicOut,MicSetup,Cable,Legacy,Devices,JitterBuffer,Link}.cs) || exit 1
"$JDK/bin/javac.exe" -encoding UTF-8 -d build/classes ../android/src/app/alo/Link.java CelularSimulado.java || exit 1
foto() { powershell -NoProfile -ExecutionPolicy Bypass -File janela.ps1 "$OUT/$1.png"; }
cpu() { powershell -NoProfile -Command "(Get-Process Alo).TotalProcessorTime.TotalSeconds.ToString([cultureinfo]::InvariantCulture)"; }
if [ "$2" = recusa ]; then
  ../pronto/Alo.exe & PC=1
  "$JDK/bin/java.exe" -cp build/classes app.alo.CelularSimulado 1 recusar & J=$!
  sleep 5; foto recusado; wait $J; exit
fi
if [ "$2" = criar ]; then
  echo "== o microfone some no meio da conversa e a pessoa clica em Criar microfone"
  "$JDK/bin/java.exe" -cp build/classes app.alo.CelularSimulado 32 aceitar & J=$!
  sleep 1
  ../pronto/Alo.exe & PC=1
  sleep 7
  # só vale quando foi o Alô que instalou o cabo: sem a anotação de "pronto", o app pede para criar de novo
  powershell -NoProfile -Command "Start-Process reg.exe -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList 'delete HKLM\SOFTWARE\Alo\Cabo /v Pronto /f'"
  sleep 6; foto falta-criar
  powershell -NoProfile -Command "
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    \$j = [Windows.Automation.AutomationElement]::FromHandle((Get-Process Alo | Where-Object MainWindowHandle -ne 0).MainWindowHandle)
    \$b = \$j.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Criar microfone')))
    \$b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()"
  foto criando
  for i in $(seq 1 40); do reg query 'HKLM\SOFTWARE\Alo\Cabo' //v Pronto >/dev/null 2>&1 && break; sleep 0.5; done
  sleep 1
  ./build/MicTest.exe ouvir 5 && foto voltou
  wait $J; exit
fi
echo "== conversa com pausa de 3 s no meio"
# o celular simulado abre antes, para o PC não chamar um celular de verdade que esteja na rede
"$JDK/bin/java.exe" -cp build/classes app.alo.CelularSimulado 10 aceitar 3000 & J=$!
sleep 1
../pronto/Alo.exe & PC=1
./build/MicTest.exe ouvir 18 & G=$!
sleep 3.5; a=$(cpu); sleep 3; b=$(cpu); sleep 4.5; foto no-ar       # a medida cai com a voz passando, antes da pausa
python -c "print(f'processador no ar: {($b-$a)/3*100:.0f}% de um nucleo')"
wait $J $G
# o único silêncio esperado é a pausa de 3 s
