# Compare two passes per mode. Use a quiet desktop, no simultaneous builds.
param([string]$Ffmpeg="ffmpeg.exe",[switch]$Exclusive,[switch]$SeparateAudio,[switch]$StrictAudio)
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
New-Item -ItemType Directory -Force build | Out-Null
$previous=[Environment]::GetEnvironmentVariable('MASHIROCAST_NV_LOW_LATENCY','Process')
try {
    foreach($case in 'off','on','flip','on2','off2') {
        $off=$case.StartsWith('off')
        $env:MASHIROCAST_NV_LOW_LATENCY=if($off){'0'}else{'1'}
        $file="build/rtx-$case.log"
        $rotate=$case -eq 'flip'
        & "$PSScriptRoot/latency.ps1" -Ffmpeg $Ffmpeg -FastAudio -Exclusive:$Exclusive -SeparateAudio:$SeparateAudio -StrictAudio:$StrictAudio -HighFps:(!$rotate) -TransitMs 2 -MixerFrames 240 -Rotate:$rotate *> $file
        $lines=Get-Content $file
        $expected=if($rotate){1}else{3}
        $confirmed=@($lines|Where-Object {$_ -match '^MC_RTX state=1 arch=\d+ code=0 calls=300$'}).Count
        $runs=@($lines|Where-Object {$_ -match '^\d+ Hz 1 streams 360 frames'}).Count
        $modes=@($lines|Where-Object {$_ -match '^MC_OUTPUT '})
        $modes|Write-Output
        if($Exclusive -and @($modes|Where-Object {$_ -match '^MC_OUTPUT exclusive '}).Count -ne $expected){
            Write-Warning "Exclusive mode unavailable. Check fallback in $file before comparing results."
        }
        $gpu=@($lines|Where-Object {$_ -match '^PRESENT \d+ NVIDIA-GPU '}).Count
        Write-Output "$case (driver confirmed at present 300 in $confirmed of $expected runs)"
        $lines|Where-Object {$_ -match '^\d+ Hz |^PCM clock |^interval ms |^MC_RTX state=1 .*calls=300'}
        if($runs -ne $expected -or !$gpu){throw "Missing GPU playback. See $file"}
        if(($off -and $confirmed) -or (!$off -and $confirmed -ne $expected)){throw "Check NVAPI status in $file"}
        if($lines -match '^SINK -?\d+ \d+ (?!0 0 0 )'){Write-Warning "Audio counters changed. See $file"}
    }
} finally {
    [Environment]::SetEnvironmentVariable('MASHIROCAST_NV_LOW_LATENCY',$previous,'Process')
}
