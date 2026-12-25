$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
New-Item -ItemType Directory build -Force|Out-Null
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /win32icon:windows\Cast.ico /target:exe /main:Test /define:ISOLATED_TEST /codepage:65001 /out:build\test.exe windows\Core.cs windows\Transport.cs windows\ProjectionReceiver.cs windows\App.cs windows\Material.cs windows\AudioSync.cs tests\Test.cs
if($LASTEXITCODE){throw 'Compilation failed'}
& ./build/test.exe
if($LASTEXITCODE){throw 'Tests failed'}

$jdk='E:\android\jbr\bin'
if(!(Test-Path $jdk)){$jdk=Join-Path $env:JAVA_HOME 'bin'}
& "$jdk\javac.exe" -d build adaptive\RatePolicy.java adaptive\FrameSize.java adaptive\FrameCadence.java adaptive\VideoBuffer.java adaptive\LoadGuard.java tests\RateTest.java
if($LASTEXITCODE){throw 'Rate policy compilation failed'}
& "$jdk\java.exe" -cp build RateTest
if($LASTEXITCODE){throw 'Rate policy test failed'}
