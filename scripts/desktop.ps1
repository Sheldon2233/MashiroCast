# Shared by the local build and the isolated Windows signing job.
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
$compiler="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force build\desktop | Out-Null
$flags='/nologo','/win32icon:windows\Cast.ico','/target:winexe','/platform:x64','/optimize+','/codepage:65001'
& $compiler @flags /out:build\desktop\viewer.exe windows\Viewer.cs windows\AudioSync.cs
if($LASTEXITCODE){throw 'Viewer compilation failed'}
& $compiler @flags /out:build\desktop\MashiroCast.exe windows\Core.cs windows\EngineProcesses.cs windows\WirelessAdb.cs windows\PairWindow.cs windows\FileTransfer.cs windows\FilePanel.cs windows\PhoneDrag.cs windows\Transport.cs windows\ProjectionReceiver.cs windows\App.cs windows\Material.cs
if($LASTEXITCODE){throw 'Receiver compilation failed'}
& "$PSScriptRoot\verify-desktop.ps1" -Directory build\desktop
