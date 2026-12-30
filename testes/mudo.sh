#!/bin/bash
# O mudo do PC e do celular andam juntos, mesmo com a rede perdendo pacotes. Uso (Git Bash): mudo.sh [sorteio]
cd "$(dirname "$0")"
JDK=$(ls -d "${FERRAMENTAS:-../ferramentas}"/jdk/*/)
mkdir -p build/classes
"$JDK/bin/javac.exe" -encoding UTF-8 -d build/classes ../android/src/app/alo/Link.java CelularMudo.java || exit 1
MSYS2_ARG_CONV_EXCL='*' "$(cygpath "$WINDIR")/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /nowarn:649 /codepage:65001 /out:build\\MudoTest.exe MudoTest.cs ..\\windows\\src\\Link.cs ..\\windows\\src\\JitterBuffer.cs || exit 1
./build/MudoTest.exe "$(cygpath -w "$JDK/bin/java.exe")" $1
