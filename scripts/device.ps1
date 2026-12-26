$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
$zig='build/zig-x86_64-windows-0.14.1/zig.exe'
$ff='build/ffmpeg-9.1'
if(!(Test-Path $zig)){
    if(!(Test-Path build/zig.zip)){Invoke-WebRequest https://ziglang.org/download/0.14.1/zig-x86_64-windows-0.14.1.zip -OutFile build/zig.zip}
    if((Get-FileHash build/zig.zip).Hash -ne '554f5378228923ffd558eac35e21af020c73789d87afeabf4bfd16f2e6feed2c'){throw 'Unexpected compiler archive'}
    tar.exe -xf build/zig.zip -C build
}
if(!(Test-Path build/ffmpeg-9.1.tar.xz)){Invoke-WebRequest https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz -OutFile build/ffmpeg-9.1.tar.xz}
if((Get-FileHash build/ffmpeg-9.1.tar.xz).Hash -ne '1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433'){throw 'Unexpected FFmpeg archive'}
tar.exe -xf build/ffmpeg-9.1.tar.xz -C build ffmpeg-9.1/libavutil ffmpeg-9.1/libavcodec
Set-Content "$ff/libavutil/avconfig.h" -Encoding ascii -Value @('#define AV_HAVE_BIGENDIAN 0','#define AV_HAVE_FAST_UNALIGNED 1')
$env:ZIG_GLOBAL_CACHE_DIR="$PWD\build\zig-cache"
& $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 -shared -O2 -DMC_RTX_DLL "-I$ff" windows/VideoDevice.c windows/Rtx.c -o build/VideoDevice.dll
if($LASTEXITCODE){throw 'Video device build failed'}
& $zig cc -target x86_64-windows-gnu -mcpu=x86_64_v3 -O2 -UNDEBUG -Iwindows tests/Rtx.c -o build/test-rtx.exe
if($LASTEXITCODE){throw 'GPU test build failed'}
& ./build/test-rtx.exe
if($LASTEXITCODE){throw 'GPU tests failed'}
Copy-Item build/VideoDevice.dll dist/MashiroCast/engine/VideoDevice.dll -Force
