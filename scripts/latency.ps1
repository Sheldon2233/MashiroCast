param([string]$Ffmpeg="ffmpeg.exe",[switch]$HighFps,[switch]$WithAudio,[switch]$FastAudio,[ValidateRange(0,75)][int]$TransitMs=0,[ValidateRange(0,7)][int]$JitterMs=0,
    [ValidateSet(0,120,240,480,960,1024)][int]$MixerFrames=0,[switch]$Rotate,[switch]$Single,[switch]$StableAudio,[switch]$Exclusive,[switch]$SeparateAudio,
    [ValidateRange(0,60)][int]$StallMs=0,[ValidateRange(0,24)][int]$CpuWorkers=0,[switch]$StrictAudio,[switch]$LongRun)
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
New-Item -ItemType Directory -Force build/latency|Out-Null
$clips=@(3200,1600,"grid")
if($Rotate){$clips+="wide"}
foreach($h in $clips){
    if(Test-Path "build/clip$h.h264"){continue}
    $rate=if($h -eq 3200){'70M'}else{'35M'}
    $size=if($h -eq "grid"){$rate="17M";"720x1600"}else{"1440x"+$h}
    if($h -eq "wide"){$rate="70M";$size="3200x1440"}
    & $Ffmpeg -hide_banner -loglevel error -y -f lavfi -i ("testsrc2=size="+$size+":rate=60") -frames:v 180 -an -c:v libx264 -tune zerolatency -preset ultrafast -x264-params aud=1:keyint=60:scenecut=0 -b:v "$rate" -maxrate "$rate" -bufsize "$rate" -f h264 "build/clip$h.h264"
    if($LASTEXITCODE){throw 'FFmpeg required'}
}
Copy-Item dist/MashiroCast/engine/*.dll build/latency -Force
# Only instrument test copies. Release binaries never log frame timestamps.
# In loopback only, both origins are QPC. "next" is the predicted device time
# minus the first queued sample PTS, before the normal smoothing of the phase.
(Get-Content -Raw -Encoding UTF8 windows/AudioSync.cs).Replace('long next=now+deviceUs-first;', 'long next=now+deviceUs-first;Console.WriteLine("PCMAGE "+next);')|Set-Content -Encoding UTF8 build/timed-sync.cs
(Get-Content -Raw -Encoding UTF8 windows/Viewer.cs).Replace('clockStarted=playing=true;', 'clockStarted=playing=true;Console.WriteLine("PCMAGE "+status.Delay);if(status.Missing!=0||status.Dropped!=0||status.Overruns!=0)Console.WriteLine("PCMFAULT");').Replace('+" "+Hardware());' ,'+" "+Hardware()+" sound="+playing+" targetMs="+sync.TargetMs);').Replace('if(catchUp){fresh=dirty=false;discarded=true;}', 'if(catchUp){Console.WriteLine("SKIP "+frameTime+" age="+(NowUs()-itemArrival));fresh=dirty=false;discarded=true;}').Replace('long pendingAt=0;', 'long pendingAt=0,itemArrival=0;').Replace('pendingAt=item.Arrived;', 'pendingAt=itemArrival=item.Arrived;')|Set-Content -Encoding UTF8 build/timed-viewer.cs
(Get-Content -Raw -Encoding UTF8 windows/ProjectionReceiver.cs).Replace('if(e.Data==null)return;','if(e.Data==null)return;if(e.Data=="PCMFAULT")Latency.SignalAudioFault();if(e.Data.StartsWith("SINK "))Latency.SampleOutput(e.Data);if(e.Data.StartsWith("MC_OUTPUT ")||e.Data.StartsWith("MC_RTX ")||e.Data.StartsWith("DXGI ")||e.Data.StartsWith("SIZE ")||e.Data.StartsWith("SINK ")||e.Data.StartsWith("DEVICE ")||e.Data.StartsWith("PRESENT ")||e.Data.StartsWith("SOUND ")||e.Data.StartsWith("AGE ")||e.Data.StartsWith("SKIP "))Console.WriteLine(e.Data);if(e.Data.StartsWith("PCMAGE ")){lock(Latency.Heard)Latency.Heard.Add(long.Parse(e.Data.Substring(7)));return;}if(e.Data.StartsWith("TRACE ")){Latency.Record(e.Data);return;}')|Set-Content -Encoding UTF8 build/timed-receiver.cs
$csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /define:TIMING /platform:x64 /optimize+ /codepage:65001 /out:build\latency\viewer.exe build\timed-viewer.cs build\timed-sync.cs
if($LASTEXITCODE){throw 'Player build failed'}
& $csc /nologo /target:exe /define:ISOLATED_TEST /platform:x64 /optimize+ /codepage:65001 /out:build\latency.exe windows\Core.cs windows\EngineProcesses.cs windows\WirelessAdb.cs windows\FileTransfer.cs windows\Transport.cs build\timed-receiver.cs tests\Latency.cs
if($LASTEXITCODE){throw 'Test build failed'}
$testArgs=@()
if($Exclusive){$testArgs+='exclusive'}
if($StableAudio){
    if($FastAudio){throw "Choose one audio setting"}
    $testArgs+='stable';$WithAudio=$true
}
if($SeparateAudio){$testArgs+='separate';$WithAudio=$true}
if($StrictAudio){$testArgs+='strict'}
$testArgs+="stall=$StallMs"
$testArgs+="workers=$CpuWorkers"
if($LongRun){$testArgs+='long'}
if($Single){$testArgs+='single'}
if($HighFps){$testArgs+='fast'}
if($Rotate){$testArgs+="rotate"}
$testArgs+="mixer=$MixerFrames"
if($WithAudio -or $FastAudio -or $Rotate -or $MixerFrames){$testArgs+='audio'}
if($FastAudio){$testArgs+='quick'}
$testArgs+="delay=$TransitMs"
$testArgs+="jitter=$JitterMs"
& ./build/latency.exe @testArgs
if($LASTEXITCODE){throw 'Loopback test failed'}
