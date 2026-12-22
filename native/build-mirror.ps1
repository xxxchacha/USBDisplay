param([string]$Destination="release")
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot
Set-Location $root
$zig="$root\tools\native\zig-x86_64-windows-0.14.1\zig.exe"
$mirror="$root\tools\mirror"
$inc="$mirror\ffmpeg-9.1"
$dist="$mirror\scrcpy-win64-v5.1"
if(!(Test-Path "$inc\libavutil\avconfig.h")){throw 'Run python native\mirror_prepare.py first'}
New-Item -ItemType Directory -Force $Destination,build\clock | Out-Null
$jdk=(Get-ChildItem tools\jdk -Directory | Select-Object -First 1).FullName
$sdk=(Get-ChildItem tools\sdk -Directory | Select-Object -First 1).FullName
$jar=(Get-ChildItem tools\platform -Recurse -Filter android.jar | Select-Object -First 1).FullName
function Invoke-MirrorBuild { $exe,$parameters=$args; & $exe @parameters; if($LASTEXITCODE -ne 0){throw "Build failed in $exe"} }
Invoke-MirrorBuild "$jdk\bin\javac.exe" -encoding UTF-8 -source 8 -target 8 -bootclasspath $jar -d build\clock native\TimeEcho.java
Invoke-MirrorBuild "$jdk\bin\java.exe" -cp "$sdk\lib\d8.jar" com.android.tools.r8.D8 --min-api 30 --lib $jar --output "$Destination\TimeEcho.jar" build\clock\TimeEcho.class
foreach($lib in 'avcodec','avutil'){
    Invoke-MirrorBuild $zig dlltool -m i386:x86-64 -d "native\$lib.def" -l "build\$lib.a"
}
Invoke-MirrorBuild $zig cc -shared -s -O3 -Wall -target x86_64-windows-gnu -std=c11 "-I$inc" native\mirror.c build\avcodec.a build\avutil.a -ld3d11 -ldxgi -ld3dcompiler_47 -luser32 -o "$Destination\MirrorVideo.dll"
Copy-Item "$dist\avcodec-63.dll","$dist\avutil-61.dll","$dist\swresample-7.dll" $Destination -Force
Copy-Item "$mirror\scrcpy-server-v5.1" "$Destination\scrcpy-server.jar" -Force
Copy-Item "$dist\LICENSE.txt" "$Destination\scrcpy-LICENSE.txt" -Force
Copy-Item "$inc\COPYING.LGPLv2.1" "$Destination\FFmpeg-LGPL.txt" -Force
