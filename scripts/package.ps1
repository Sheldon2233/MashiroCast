param([switch]$WindowsOnly)
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
Copy-Item README.md,LICENSE dist\MashiroCast -Force
New-Item -ItemType Directory -Force dist\MashiroCast\docs | Out-Null
Copy-Item tests\RESULTS.md,docs\SIGNING.md,docs\PRIVACY.md dist\MashiroCast\docs -Force
$forbidden='(?i)(^|[\\/])(private[\\/]|key\.txt$)|\.(p12|jks|keystore|pfx|key|pem|idsig|pdb|lib)$'
if(Get-ChildItem -LiteralPath dist\MashiroCast -Recurse -Force -File | Where-Object FullName -Match $forbidden){throw 'Unexpected private material in Windows directory'}
$screens = 'android-phone.png','windows.png','android-landscape.png','android-tablet.png' |
    ForEach-Object { "docs/screenshots/$_" }
New-Item -ItemType Directory -Force dist\MashiroCast\docs\screenshots | Out-Null
Copy-Item -LiteralPath $screens -Destination dist\MashiroCast\docs\screenshots -Force
Compress-Archive -Path dist\MashiroCast -DestinationPath dist/MashiroCast-Win11-x64.zip -Force
$windowsZip=Get-Item -LiteralPath dist/MashiroCast-Win11-x64.zip
if($WindowsOnly){
    $archives=@($windowsZip)
    "$((Get-FileHash $windowsZip).Hash)  $($windowsZip.Name)" | Set-Content -Encoding ascii dist/SHA256.txt
}else{
    Compress-Archive -Path android,windows,adaptive,scripts,tests,README.md,LICENSE,.gitignore -DestinationPath dist/MashiroCast-source.zip -Force
    # Keep a fixed allowlist for documentation and CI configuration.
    $source = [IO.Compression.ZipFile]::Open((Resolve-Path dist/MashiroCast-source.zip).Path, 'Update')
    try {
        foreach ($screen in ($screens + @('docs/PRIVACY.md','docs/SIGNING.md','docs/signpath.xml','.github/workflows/windows.yml'))) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($source, (Resolve-Path $screen).Path, $screen) | Out-Null
        }
    } finally { $source.Dispose() }
    Get-ChildItem dist/*.zip,dist/*.apk,dist/*.gif,dist/MashiroCast/*.exe,dist/MashiroCast/engine/scrcpy-server |ForEach-Object {
        "$((Get-FileHash $_).Hash)  $($_.Name)"
    }|Set-Content -Encoding ascii dist/SHA256.txt
    $archives=Get-ChildItem dist/*.zip
}
foreach($file in $archives){
    $z=[IO.Compression.ZipFile]::OpenRead($file.FullName)
    try{
        if($z.Entries.FullName -match $forbidden){throw 'Unexpected private material'}
        $prefix = if ($file.Name -match 'Win11') { 'MashiroCast/' } else { '' }
        foreach ($required in @('README.md') + $screens) {
            if ($z.Entries.FullName -notcontains ($prefix + $required)) { throw "Missing $required" }
        }
        foreach ($required in 'MashiroCast.exe','engine/adb.exe','engine/AdbWinApi.dll','engine/AdbWinUsbApi.dll') {
            if ($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains ($prefix + $required)) { throw "Missing $required" }
        }
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'adaptive/FrameCadence.java'){throw 'Missing frame cadence source'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'windows/AudioSync.cs'){throw 'Missing sound timing source'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'windows/Transport.cs'){throw 'Missing transport source'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'adaptive/AdaptiveRate.java'){throw 'Missing adaptive source'}
        if($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains 'MashiroCast/docs/RESULTS.md'){throw 'Missing test report'}
        if($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains 'MashiroCast/engine/scrcpy-server'){throw 'Missing server'}
        if($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains 'MashiroCast/engine/viewer.exe'){throw 'Missing viewer'}
        if($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains 'MashiroCast/engine/VideoDevice.dll'){throw 'Missing hardware video support'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'android/src/SplitSurface.java'){throw 'Missing split encoder'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'adaptive/audio/ResilientAudio.java'){throw 'Missing backup audio route'}
        if($file.Name -match 'source'){
            foreach($required in 'android/src/ScreenStateProvider.java','adaptive/ScreenProbe.java','tests/ScreenGuardTest.java','tests/ScreenFallback.cs','android/src/ChoiceRow.java','android/src/PanelSpec.java','android/res/drawable/devices.xml','android/res/drawable/scan.xml','windows/PairWindow.cs','windows/WirelessAdb.cs','windows/EngineProcesses.cs','tests/Pairing.cs','tests/Lifetime.cs','windows/DropTarget.c','windows/DesktopInput.h','windows/Preedit.h','windows/CopyBack.h','windows/SelectRegion.h','adaptive/SelectionTransfer.java','adaptive/SelectionImage.java','tests/DesktopInput.c','tests/Clipboard.c','adaptive/DropInput.java','tests/DropEditor.java','windows/FileTransfer.cs','windows/FilePanel.cs','windows/PhoneDrag.cs','adaptive/FilesBridge.java','adaptive/ClockBridge.java','adaptive/audio/LanAudio.java','adaptive/ScreenGuard.java','adaptive/ScreenEncoding.java','adaptive/audio/PcmReader.java','adaptive/audio/SampleClock.java','adaptive/audio/AudioRecordReader.java','windows/Playout.c','windows/AudioRace.h','windows/Playout.h','windows/AudioDevice.c','windows/AudioDevice.h','windows/Viewport.h','windows/Presentation.h','windows/Rtx.h','windows/Rtx.c','tests/Rtx.c','scripts/rtx.ps1','windows/ScreenView.h','windows/Cadence.h','tests/Viewport.c','tests/ViewportCheck.cs','tests/viewport.py','tests/colors.py','windows/Continuity.h','tests/Continuity.c','tests/Endpoint.c','tests/endpoint.py','tests/MixerSource.java','tests/MixerMotion.java','tests/mixer.py','scripts/mixer-test.ps1','scripts/player.ps1'){
                if($z.Entries.FullName -notcontains $required){throw "Missing $required"}
            }
        }else{
            if($z.Entries.FullName -notcontains 'MashiroCast/engine/AudioDevice.dll'){throw 'Missing audio device'}
            if($z.Entries.FullName -notcontains 'MashiroCast/engine/scrcpy.exe'){throw 'Missing synchronized player'}
            if((Get-FileHash dist/MashiroCast/engine/scrcpy.exe).Hash -eq (Get-FileHash build/scrcpy-win64-v5.2/scrcpy.exe).Hash){throw 'Unexpected stock ADB player'}
        }
        foreach($asset in 'rounded.ttf','chill_license.txt','nunito_license.txt'){
            if(!($z.Entries | Where-Object Name -eq $asset)){throw "Missing $asset"}
        }
        foreach($entry in $z.Entries){
            if(!$entry.Name){continue}
            $stream=$entry.Open()
            try{
                $origin=if($file.Name -match 'Win11'){'dist/'+$entry.FullName}else{$entry.FullName}
                if((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $origin).Hash){throw "Mismatch $origin"}
            }finally{$stream.Dispose()}
        }
        Write-Output "Verified $($file.Name) ($($z.Entries.Count) entries)"
    }finally{$z.Dispose()}
}
