$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$env:JAVA_HOME=(Get-ChildItem tools\jdk -Directory | Select-Object -First 1).FullName
$java="$env:JAVA_HOME\bin"
$env:Path="$java;$env:Path"
$tools=(Get-ChildItem tools\sdk -Directory | Select-Object -First 1).FullName
$jar=(Get-ChildItem tools\platform -Recurse -Filter android.jar | Select-Object -First 1).FullName
function Invoke-BuildStep { $exe, $params=$args; & $exe @params; if ($LASTEXITCODE -ne 0) { throw "$exe failed" } }
New-Item -Type Directory -Force build\classes-04,build\dex,build\components,tools\local | Out-Null
Invoke-BuildStep "$java\javac.exe" -encoding UTF-8 -source 8 -target 8 -bootclasspath "$jar;$tools\core-lambda-stubs.jar" -d build\classes-04 android\Main.java android\AudioSink.java android\TouchWire.java android\ConnectionService.java android\PairingPane.java
Invoke-BuildStep "$java\jar.exe" cf build\classes.jar -C build\classes-04 .
Invoke-BuildStep "$java\java.exe" -cp "$tools\lib\d8.jar" com.android.tools.r8.D8 --min-api 30 --lib $jar --output build\dex build\classes.jar
Invoke-BuildStep "$tools\aapt2.exe" link -I $jar --manifest android\AndroidManifest.xml -o build\unsigned.apk
Invoke-BuildStep "$java\jar.exe" uf build\unsigned.apk -C build\dex classes.dex
Invoke-BuildStep "$tools\zipalign.exe" -f 4 build\unsigned.apk build\aligned.apk
$key="tools\local\dev.jks"
if (!(Test-Path $key)) {
  Invoke-BuildStep "$java\keytool.exe" -genkeypair -keystore $key -alias dev -keyalg RSA -keysize 3072 -validity 3650 -storepass android -keypass android -dname "CN=USBDisplay local test"
}
Invoke-BuildStep "$java\java.exe" -jar "$tools\lib\apksigner.jar" sign --ks $key --ks-pass pass:android --out build\components\USBDisplay.apk build\aligned.apk
Invoke-BuildStep "$java\java.exe" -jar "$tools\lib\apksigner.jar" verify --verbose build\components\USBDisplay.apk
Invoke-BuildStep "$tools\aapt.exe" dump permissions build\components\USBDisplay.apk

