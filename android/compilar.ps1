# Gera pronto\Alo.apk com as ferramentas da pasta "ferramentas" (JDK + Android SDK), sem Gradle.
$ErrorActionPreference = 'Stop'
$base = Split-Path $PSScriptRoot
$jdk = (Get-ChildItem "$base\ferramentas\jdk" -Directory | Select-Object -First 1).FullName
$tools = "$base\ferramentas\android-sdk\build-tools\36.0.0"
$android = "$base\ferramentas\android-sdk\platforms\android-36\android.jar"
$work = "$PSScriptRoot\build"
$key = "$PSScriptRoot\chave.keystore"
$out = "$base\pronto\Alo.apk"

function Invoke-Tool($name, $exe, $arguments) {
    # Os avisos das ferramentas saem pelo canal de erro; quem manda é o código de saída.
    $ErrorActionPreference = 'Continue'
    & $exe @arguments
    if ($LASTEXITCODE) { $ErrorActionPreference = 'Stop'; throw "$name falhou (código $LASTEXITCODE)." }
}

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force "$work\gen", "$work\classes", "$work\dex", "$base\pronto" | Out-Null

Invoke-Tool 'aapt2 compile' "$tools\aapt2.exe" @('compile', '--dir', "$PSScriptRoot\res", '-o', "$work\res.zip")
Invoke-Tool 'aapt2 link' "$tools\aapt2.exe" @('link', '-o', "$work\base.apk", '-I', $android,
    '--manifest', "$PSScriptRoot\AndroidManifest.xml", '--java', "$work\gen", "$work\res.zip")

$sources = Get-ChildItem "$PSScriptRoot\src", "$work\gen" -Recurse -Filter *.java | ForEach-Object FullName
Invoke-Tool 'javac' "$jdk\bin\javac.exe" (@('-encoding', 'UTF-8', '--release', '11', '-Xlint:all,-options', '-classpath', $android, '-d', "$work\classes") + $sources)

$classes = Get-ChildItem "$work\classes" -Recurse -Filter *.class | ForEach-Object FullName
Invoke-Tool 'd8' "$jdk\bin\java.exe" (@('-cp', "$tools\lib\d8.jar", 'com.android.tools.r8.D8', '--release', '--min-api', '26',
    '--lib', $android, '--output', "$work\dex") + $classes)

Copy-Item "$work\base.apk" "$work\full.apk"
Invoke-Tool 'jar' "$jdk\bin\jar.exe" @('uf0', "$work\full.apk", '-C', "$work\dex", 'classes.dex')
Invoke-Tool 'zipalign' "$tools\zipalign.exe" @('-f', '-p', '4', "$work\full.apk", "$work\aligned.apk")

# A chave identifica o app: com outra chave o Android recusa a atualização e pede para desinstalar antes.
if (-not (Test-Path $key)) {
    Invoke-Tool 'keytool' "$jdk\bin\keytool.exe" @('-genkeypair', '-keystore', $key, '-storepass', 'alo-mic', '-alias', 'alo',
        '-keyalg', 'RSA', '-keysize', '2048', '-validity', '10000', '-dname', 'CN=Alo')
}
Invoke-Tool 'apksigner' "$jdk\bin\java.exe" @('-jar', "$tools\lib\apksigner.jar", 'sign', '--ks', $key, '--ks-pass', 'pass:alo-mic', '--out', $out, "$work\aligned.apk")
Remove-Item "$out.idsig" -ErrorAction SilentlyContinue
Invoke-Tool 'apksigner verify' "$jdk\bin\java.exe" @('-jar', "$tools\lib\apksigner.jar", 'verify', '--min-sdk-version', '26', $out)
Get-Item $out | Select-Object Name, Length
