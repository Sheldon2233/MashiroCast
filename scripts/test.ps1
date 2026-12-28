$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
New-Item -ItemType Directory build -Force|Out-Null
New-Item -ItemType Directory -Force build/fonts|Out-Null
Get-ChildItem android/res/font/rounded.ttf,android/res/raw/*_license.txt | ForEach-Object {
    $target=Join-Path "build/fonts" $_.Name
    if(!(Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $_.FullName).Hash){
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
}
$compiler="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$receiverSources=@('windows\Core.cs','windows\EngineProcesses.cs','windows\WirelessAdb.cs','windows\PairWindow.cs','windows\FileTransfer.cs','windows\FilePanel.cs','windows\PhoneDrag.cs','windows\Transport.cs','windows\ProjectionReceiver.cs','windows\App.cs','windows\Material.cs','windows\AudioSync.cs')
& $compiler /nologo /target:exe /main:ScreenFallback /define:ISOLATED_TEST /codepage:65001 /out:build\screen-fallback.exe @receiverSources tests\ScreenFallback.cs
if($LASTEXITCODE){throw 'Screen fallback compilation failed'}
& ./build/screen-fallback.exe
if($LASTEXITCODE){throw 'Screen fallback tests failed'}

& $compiler /nologo /win32icon:windows\Cast.ico /target:exe /main:Test /define:ISOLATED_TEST /codepage:65001 /out:build\test.exe @receiverSources tests\Test.cs tests\Pairing.cs tests\Lifetime.cs
if($LASTEXITCODE){throw 'Compilation failed'}
& ./build/test.exe
if($LASTEXITCODE){throw 'Tests failed'}

$jdk='E:\android\jbr\bin'
if(!(Test-Path $jdk)){$jdk=Join-Path $env:JAVA_HOME 'bin'}
& "$jdk\javac.exe" -d build adaptive\audio\SampleClock.java adaptive\RatePolicy.java adaptive\FrameSize.java adaptive\FrameCadence.java adaptive\VideoBuffer.java adaptive\LoadGuard.java tests\RateTest.java
if($LASTEXITCODE){throw 'Rate policy compilation failed'}
& "$jdk\java.exe" -cp build RateTest
if($LASTEXITCODE){throw 'Rate policy test failed'}
