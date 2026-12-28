param($Sdk='E:\androidsdk',$Jdk='E:\android\jbr',$Zip="$PSScriptRoot\..\..\scrcpy.zip")
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
$env:JAVA_HOME=$Jdk
$env:Path="$Jdk\bin;$env:Path"
$bt="$Sdk\build-tools\36.0.0"
$android="$Sdk\platforms\android-36\android.jar"
function Invoke-Checked {param($program) & $program @args; if($LASTEXITCODE){throw "$program exited $LASTEXITCODE"}}
New-Item -Force -ItemType Directory build,dist,dist\MashiroCast,private|Out-Null
New-Item -ItemType Directory -Force dist/MashiroCast/fonts|Out-Null
Get-ChildItem android/res/font/rounded.ttf,android/res/raw/*_license.txt | ForEach-Object {
    $target=Join-Path "dist/MashiroCast/fonts" $_.Name
    if(!(Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $_.FullName).Hash){
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
}
if(!(Test-Path $Zip)){
    Invoke-WebRequest 'https://github.com/Genymobile/scrcpy/releases/download/v5.2/scrcpy-win64-v5.2.zip' -OutFile $Zip
}
if((Get-FileHash $Zip).Hash -ne 'F5F70ED1F7FA09577F1B6D79743623BFD52F325C5E4D3C37EEC6771D8234E0FA'){throw 'Unexpected archive'}
if(!(Test-Path build\scrcpy-win64-v5.2\scrcpy.exe)){Expand-Archive $Zip build}
if(!(Test-Path dist\MashiroCast\engine)){Copy-Item build\scrcpy-win64-v5.2 dist\MashiroCast\engine -Recurse}
if(!(Test-Path dist/MashiroCast/engine/VideoDevice.dll) -or (Get-ChildItem windows/VideoDevice.c,tests/Rtx.c,scripts/device.ps1,windows/Presentation.h,windows/Rtx.c,windows/Rtx.h,windows/Viewport.h,windows/Cadence.h|Where-Object LastWriteTime -gt (Get-Item dist/MashiroCast/engine/VideoDevice.dll).LastWriteTime)){& "$PSScriptRoot\device.ps1"}
$player="dist/MashiroCast/engine/scrcpy.exe"
if(!(Test-Path $player) -or !(Test-Path dist/MashiroCast/engine/AudioDevice.dll) -or (Get-ChildItem scripts/player.ps1,windows/AudioDevice.h,windows/AudioDevice.c,windows/Presentation.h,windows/Rtx.c,windows/Rtx.h,windows/Viewport.h,windows/Cadence.h,windows/ScreenView.h,windows/DesktopInput.h,windows/Preedit.h,windows/CopyBack.h,windows/SelectRegion.h,windows/DropTarget.c,windows/Playout.c,windows/AudioRace.h,windows/Playout.h,windows/Continuity.h,tests/Continuity.c,tests/Endpoint.c,tests/Viewport.c,tests/DesktopInput.c,tests/Clipboard.c|Where-Object LastWriteTime -gt (Get-Item $player).LastWriteTime) -or
    (Get-FileHash $player).Hash -eq (Get-FileHash build/scrcpy-win64-v5.2/scrcpy.exe).Hash){& "$PSScriptRoot/player.ps1"}
if(!$env:MC_SKIP_SERVER){& "$PSScriptRoot\server.ps1" -Sdk $Sdk -Jdk $Jdk}
Invoke-Checked "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /win32icon:windows\Cast.ico /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:dist\MashiroCast\engine\viewer.exe windows\Viewer.cs windows\AudioSync.cs
Invoke-Checked "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /win32icon:windows\Cast.ico /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:dist\MashiroCast\MashiroCast.exe windows\Core.cs windows\EngineProcesses.cs windows\WirelessAdb.cs windows\PairWindow.cs windows\FileTransfer.cs windows\FilePanel.cs windows\PhoneDrag.cs windows\Transport.cs windows\ProjectionReceiver.cs windows\App.cs windows\Material.cs
$tmp='build\'+[guid]::NewGuid().ToString('N')
New-Item -Type Directory "$tmp\classes","$tmp\generated"|Out-Null
Invoke-Checked "$bt\aapt2.exe" compile --dir android\res -o "$tmp\res.zip"
Invoke-Checked "$bt\aapt2.exe" link -I $android --manifest android\AndroidManifest.xml --java "$tmp\generated" -o "$tmp\app.apk" "$tmp\res.zip"
$src=(Get-ChildItem android\src,"$tmp\generated" -Filter '*.java' -Recurse).FullName
$src+= (Resolve-Path adaptive/audio/SampleClock.java).Path
$src+= (Resolve-Path adaptive/audio/PcmReader.java).Path
$src+= (Resolve-Path adaptive/RatePolicy.java).Path
$src+= (Resolve-Path adaptive/FrameSize.java).Path
$src+= (Resolve-Path adaptive/FrameCadence.java).Path
$src+= (Resolve-Path adaptive/ScreenEncoding.java).Path
$src+= (Resolve-Path adaptive/ScreenProbe.java).Path
$src+= (Resolve-Path adaptive/VideoBuffer.java).Path
$src+= (Resolve-Path adaptive/LoadGuard.java).Path
Invoke-Checked javac.exe -encoding UTF-8 -source 8 -target 8 '-Xlint:-options' -bootclasspath "$android;$bt\core-lambda-stubs.jar" -d "$tmp\classes" @src
Invoke-Checked jar.exe cf "$tmp\classes.jar" -C "$tmp\classes" .
Invoke-Checked java.exe -cp "$bt\lib\d8.jar" com.android.tools.r8.D8 --release --min-api 36 --lib $android --output $tmp "$tmp\classes.jar"
Invoke-Checked jar.exe uf "$tmp\app.apk" -C $tmp classes.dex
Invoke-Checked "$bt\zipalign.exe" -f 4 "$tmp\app.apk" "$tmp\aligned.apk"
if(!(Test-Path private\signing.p12)){
    $bytes=New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $env:MC_KEY=[Convert]::ToBase64String($bytes)
    Set-Content private\key.txt $env:MC_KEY -Encoding ascii
    Invoke-Checked keytool.exe -genkeypair -alias cast -keystore private\signing.p12 '-storepass:env' MC_KEY -keyalg RSA -keysize 3072 -validity 9000 -dname CN=MashiroCast
}
$env:MC_KEY=Get-Content private\key.txt
Invoke-Checked java.exe -jar "$bt\lib\apksigner.jar" sign --ks private\signing.p12 --ks-pass env:MC_KEY --out dist\MashiroCast.apk "$tmp\aligned.apk"
Remove-Item Env:MC_KEY
Invoke-Checked java.exe -jar "$bt\lib\apksigner.jar" verify --verbose dist\MashiroCast.apk
Invoke-Checked "$bt\aapt.exe" dump badging dist\MashiroCast.apk | Select-String "package:|launchable-activity"





