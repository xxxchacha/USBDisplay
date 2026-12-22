$Destination="build\components"
$ErrorActionPreference="Stop"
Set-Location $PSScriptRoot
New-Item -Type Directory -Force $Destination,"$Destination\driver" | Out-Null
$Destination=(Resolve-Path -LiteralPath $Destination).Path
& "$PSScriptRoot\native\build.ps1" -Destination $Destination
& "$PSScriptRoot\native\build-mirror.ps1" -Destination $Destination
$ff=Get-ChildItem tools\ffmpeg -Recurse -Filter ffmpeg.exe | Select-Object -First 1
Copy-Item $ff.FullName "$Destination\ffmpeg.exe" -Force
Copy-Item tools\ffmpeg\*\LICENSE "$Destination\FFmpeg-GPL.txt" -Force
Copy-Item tools\vdd\* "$Destination\driver" -Force
Copy-Item tools\vdd-license.txt "$Destination\driver\LICENSE.txt" -Force
if (!(Test-Path "$Destination\USBDisplay.apk")) { & "$PSScriptRoot\build-android.ps1" }
python -X utf8 "$PSScriptRoot\package.py"
if ($LASTEXITCODE -ne 0) {throw "Single-file build failed"}
