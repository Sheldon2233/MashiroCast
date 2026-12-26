# Build only. Never sign with the production key or install on a user's phone.
param($Sdk="E:\androidsdk",$Jdk="E:\android\jbr")
$ErrorActionPreference="Stop"
Set-Location "$PSScriptRoot\.."
$env:PATH="$Jdk\bin;$env:PATH"
$bt="$Sdk\build-tools\36.0.0"
$platform="$Sdk\platforms\android-36\android.jar"
$work="build\mixers"
New-Item -Force -ItemType Directory $work,"$work\classes" | Out-Null
function Invoke-MixerBuild {param($program) & $program @args; if($LASTEXITCODE){throw "$program exited $LASTEXITCODE"}}
Invoke-MixerBuild javac.exe -encoding UTF-8 -source 8 -target 8 '-Xlint:-options' -bootclasspath "$platform;$bt\core-lambda-stubs.jar" -d "$work\classes" tests\MixerSource.java tests\MixerMotion.java
Invoke-MixerBuild jar.exe cf "$work\test.jar" -C "$work\classes" .
Invoke-MixerBuild java.exe -cp "$bt\lib\d8.jar" com.android.tools.r8.D8 --release --min-api 36 --lib $platform --output $work "$work\test.jar"
if(!(Test-Path "$work\fixture.p12")){
    Invoke-MixerBuild keytool.exe -genkeypair -alias test -keystore "$work\fixture.p12" -storepass emulator -keyalg RSA -keysize 2048 -validity 365 -dname CN=LocalMixerTest
}
foreach($n in 1,2,3){
    @"
<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="cn.mashiro.mixertest.t$n">
 <uses-sdk android:minSdkVersion="36" android:targetSdkVersion="36"/>
 <uses-permission android:name="android.permission.FOREGROUND_SERVICE"/>
 <uses-permission android:name="android.permission.FOREGROUND_SERVICE_MEDIA_PLAYBACK"/>
 <application android:label="Cast test $n" android:allowBackup="false">
  <activity android:name="cn.mashiro.mixertest.MixerMotion" android:exported="true"
   android:permission="android.permission.DUMP" android:configChanges="orientation|screenSize|smallestScreenSize|screenLayout"/>
  <service android:name="cn.mashiro.mixertest.MixerSource" android:exported="true"
   android:permission="android.permission.DUMP" android:foregroundServiceType="mediaPlayback"/>
 </application>
</manifest>
"@ |Set-Content -Encoding utf8 "$work\AndroidManifest.xml"
    Invoke-MixerBuild "$bt\aapt2.exe" link -I $platform --manifest "$work\AndroidManifest.xml" -o "$work\raw.apk"
    Invoke-MixerBuild jar.exe uf "$work\raw.apk" -C $work classes.dex
    Invoke-MixerBuild "$bt\zipalign.exe" -f 4 "$work\raw.apk" "$work\aligned.apk"
    Invoke-MixerBuild java.exe -jar "$bt\lib\apksigner.jar" sign --ks "$work\fixture.p12" --ks-pass pass:emulator --out "$work\test$n.apk" "$work\aligned.apk"
}
