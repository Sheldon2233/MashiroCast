$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
Copy-Item README.md,LICENSE dist\MashiroCast -Force
Compress-Archive -Path dist\MashiroCast -DestinationPath dist/MashiroCast-Win11-x64.zip -Force
Compress-Archive -Path android,windows,adaptive,scripts,tests,README.md,LICENSE,.gitignore -DestinationPath dist/MashiroCast-source.zip -Force
Get-ChildItem dist/*.zip,dist/*.apk,dist/MashiroCast/*.exe,dist/MashiroCast/engine/scrcpy-server |ForEach-Object {
    "$((Get-FileHash $_).Hash)  $($_.Name)"
}|Set-Content -Encoding ascii dist/SHA256.txt
foreach($file in Get-ChildItem dist/*.zip){
    $z=[IO.Compression.ZipFile]::OpenRead($file.FullName)
    try{
        if($z.Entries.FullName -match 'private/|\.p12|key\.txt'){throw 'Unexpected private material'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'adaptive/FrameCadence.java'){throw 'Missing frame cadence source'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'windows/AudioSync.cs'){throw 'Missing sound timing source'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'windows/Transport.cs'){throw 'Missing transport source'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'adaptive/AdaptiveRate.java'){throw 'Missing adaptive source'}
        if($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains 'MashiroCast/engine/scrcpy-server'){throw 'Missing server'}
        if($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains 'MashiroCast/engine/viewer.exe'){throw 'Missing viewer'}
        if($file.Name -match 'Win11' -and $z.Entries.FullName -notcontains 'MashiroCast/engine/VideoDevice.dll'){throw 'Missing hardware video support'}
        if($file.Name -match 'source' -and $z.Entries.FullName -notcontains 'android/src/SplitSurface.java'){throw 'Missing split encoder'}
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
