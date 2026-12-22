param([string]$Sender="build\components")
$ErrorActionPreference="Stop"
Set-Location (Split-Path $PSScriptRoot)
New-Item -Type Directory -Force build\bench | Out-Null
foreach ($file in 'ffmpeg.exe','FastCapture.dll','libx264-165.dll','libwinpthread-1.dll') {
    Copy-Item "$Sender\$file" build\bench -Force
}
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /define:TIMING /platform:x64 /t:exe /main:UsbDisplay.Live /out:build\bench\Timing.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll windows\Link.cs windows\PadConnection.cs windows\Video.cs windows\MonitorMode.cs windows\RootMonitor.cs windows\ScreenLayout.cs windows\FastCapture.cs windows\Touch.cs windows\Latency.cs bench\Live.cs bench\Markers.cs
if($LASTEXITCODE -ne 0){throw "Timing build failed"}
