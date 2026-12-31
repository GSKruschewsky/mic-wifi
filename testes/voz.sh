#!/bin/bash
# O volume acima do normal (Voice.java do APK) não atrasa, não estoura e quase não gasta processador. Uso (Git Bash): voz.sh
cd "$(dirname "$0")"
JDK=$(ls -d "${FERRAMENTAS:-../ferramentas}"/jdk/*/)
mkdir -p build/classes
"$JDK/bin/javac.exe" -encoding UTF-8 -d build/classes ../android/src/app/alo/Link.java ../android/src/app/alo/Voice.java VozTest.java || exit 1
"$JDK/bin/java.exe" -Dfile.encoding=UTF-8 -cp build/classes app.alo.VozTest
