param([string]$Destination=(Join-Path $PSScriptRoot '..\release'))
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$zig=Join-Path $root 'tools\native\zig-x86_64-windows-0.14.1\zig.exe'
$pkg=Join-Path $root 'tools\native\mingw64'
if (!(Test-Path $zig)) { throw 'Run python native\prepare.py first' }
New-Item -Type Directory -Force $Destination | Out-Null
$dll=Join-Path $Destination 'FastCapture.dll'
& $zig cc -shared -O3 -s -Wall -target x86_64-windows-gnu -std=c11 "-I$pkg\include" "$PSScriptRoot\capture.c" "$pkg\lib\libx264.dll.a" "$pkg\lib\libyuv.a" -ld3d11 -ldxgi -ldxguid -luser32 -o $dll
if ($LASTEXITCODE -ne 0) {throw 'Native build failed'}
Copy-Item "$pkg\bin\libx264-165.dll","$pkg\bin\libwinpthread-1.dll" $Destination -Force
Copy-Item "$pkg\share\licenses\libwinpthread\COPYING" (Join-Path $Destination 'winpthread-LICENSE.txt') -Force
Copy-Item "$pkg\share\licenses\libyuv\LICENSE" (Join-Path $Destination 'libyuv-LICENSE.txt') -Force
Copy-Item "$PSScriptRoot\x264-COPYING.txt" (Join-Path $Destination 'x264-COPYING.txt') -Force
