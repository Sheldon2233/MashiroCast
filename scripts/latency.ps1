param([string]$Ffmpeg="ffmpeg.exe",[switch]$HighFps,[switch]$WithAudio)
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
New-Item -ItemType Directory -Force build/latency|Out-Null
foreach($h in 3200,1600,"grid"){
    if(Test-Path "build/clip$h.h264"){continue}
    $rate=if($h -eq 3200){'70M'}else{'35M'}
    $size=if($h -eq "grid"){$rate="17M";"720x1600"}else{"1440x"+$h}
    & $Ffmpeg -hide_banner -loglevel error -y -f lavfi -i ("testsrc2=size="+$size+":rate=60") -frames:v 180 -an -c:v libx264 -tune zerolatency -preset ultrafast -x264-params aud=1:keyint=60:scenecut=0 -b:v "$rate" -maxrate "$rate" -bufsize "$rate" -f h264 "build/clip$h.h264"
    if($LASTEXITCODE){throw 'FFmpeg required'}
}
Copy-Item dist/MashiroCast/engine/*.dll build/latency -Force
# Only instrument test copies. Release binaries never log frame timestamps.
(Get-Content -Raw -Encoding UTF8 windows/Viewer.cs).Replace('+" "+Hardware());','+" "+Hardware()+" sound="+playing+" targetMs="+sync.TargetMs);').Replace('&&fresh)presented++;','&&fresh){presented++;Console.WriteLine("TICK "+System.Diagnostics.Stopwatch.GetTimestamp());}')|Set-Content -Encoding UTF8 build/timed-viewer.cs
(Get-Content -Raw -Encoding UTF8 windows/ProjectionReceiver.cs).Replace('if(e.Data==null)return;','if(e.Data==null)return;if(e.Data.StartsWith("PRESENT "))Console.WriteLine(e.Data);if(e.Data.StartsWith("TICK ")){lock(Latency.Presented)Latency.Presented.Add(long.Parse(e.Data.Substring(5)));return;}')|Set-Content -Encoding UTF8 build/timed-receiver.cs
$csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:build\latency\viewer.exe build\timed-viewer.cs windows\AudioSync.cs
if($LASTEXITCODE){throw 'Player build failed'}
& $csc /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /out:build\latency.exe windows\Core.cs windows\Transport.cs build\timed-receiver.cs tests\Latency.cs
if($LASTEXITCODE){throw 'Test build failed'}
$testArgs=@()
if($HighFps){$testArgs+='fast'}
if($WithAudio){$testArgs+='audio'}
& ./build/latency.exe @testArgs
if($LASTEXITCODE){throw 'Loopback test failed'}
