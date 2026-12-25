param($Sdk='E:\androidsdk',$Jdk='E:\android\jbr')
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
$env:Path="$Jdk\bin;$env:Path"
$bt="$Sdk\build-tools\36.0.0"
$platform="$Sdk\platforms\android-37.0"
$jar="$platform\android.jar"
function Invoke-ServerBuild {param($program) & $program @args; if($LASTEXITCODE){throw "$program exited $LASTEXITCODE"}}
$dest="$PWD\build\server-"+[guid]::NewGuid().ToString("N")
New-Item -Type Directory -Force "$dest\gen","$dest\classes","$PWD\dist\MashiroCast\engine"|Out-Null
$source='build\scrcpy-src.zip'
if(!(Test-Path $source)){Invoke-WebRequest 'https://codeload.github.com/Genymobile/scrcpy/zip/refs/tags/v5.2' -OutFile $source}
if((Get-FileHash $source).Hash -ne '49E88AE0E7BA5A1868014FAFD46261EB03296041426A7DEDF9938F67BC957F3B'){throw 'Unexpected server source'}
Expand-Archive $source "$dest\upstream"
$base="$dest\upstream\scrcpy-5.2\server\src\main"
$video="$base\java\com\genymobile\scrcpy\video"
Copy-Item adaptive\*.java -Destination $video
$capture="$video\ScreenCapture.java"
$screen=Get-Content $capture -Raw
$screen=$screen.Replace('videoSize = filter.getOutputSize().constrain(videoConstraints);','// MashiroCast: the configured size is the short edge, including after rotation.
        Size source = filter.getOutputSize();
        int[] dims = FrameSize.fit(source.getWidth(), source.getHeight(), videoConstraints.getMaxSize());
        videoSize = new Size(dims[0],dims[1]);')
$screen=$screen.Replace('SurfaceControl.setDisplayProjection(display, 0, deviceRect, displayRect);','// Aspect fit on platforms where the DisplayManager mirror is unavailable.
            displayRect = new Rect(displayRect);
            float scale = Math.min((float)displayRect.width()/deviceRect.width(), (float)displayRect.height()/deviceRect.height());
            int w = Math.round(deviceRect.width()*scale), h = Math.round(deviceRect.height()*scale);
            int x = (displayRect.width()-w)/2, y = (displayRect.height()-h)/2;
            displayRect.set(x,y,x+w,y+h);
            SurfaceControl.setDisplayProjection(display, 0, deviceRect, displayRect);')
if(!$screen.Contains('FrameSize.fit(')){throw 'Unexpected display source'}
Set-Content $capture $screen -Encoding utf8
$encoder="$video\SurfaceEncoder.java"
$code=Get-Content $encoder -Raw
$code=$code.Replace('createFormat(codec.getMimeType(), videoBitRate,','createFormat(codec.getMimeType(), new RatePolicy(videoBitRate).target(),')
$code=$code.Replace('MediaCodec mediaCodec = MediaCodec.createEncoderByType(codec.getMimeType());','MediaCodec mediaCodec = EncoderChoice.preferHardware(codec.getMimeType());')
$code=$code.Replace('mediaCodec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);','EncoderChoice.configure(mediaCodec, format);')
if(!$code.Contains('EncoderChoice.configure(') -or !$code.Contains('EncoderChoice.preferHardware(')){throw 'Encoder patch mismatch'}
$code=$code.Replace('private void encode(MediaCodec codec, Streamer streamer) throws IOException {','// Modified by MashiroCast: adapt bitrate in the active encoder.
    private void encode(MediaCodec codec, Streamer streamer) throws IOException {
        try (AdaptiveRate rate = new AdaptiveRate(videoBitRate, EncoderChoice.limit(codec))) {
            encodeWithRate(codec, streamer, rate);
        }
    }

    private void encodeWithRate(MediaCodec codec, Streamer streamer, AdaptiveRate rate) throws IOException {')
$code=$code.Replace('streamer.writePacket(codecBuffer, bufferInfo);','rate.before(bufferInfo.size);
                    long writeStart = System.nanoTime();
                    streamer.writePacket(codecBuffer, bufferInfo);
                    rate.after(codec, bufferInfo.size, System.nanoTime() - writeStart);')
if(!$code.Contains('rate.after(codec') -or !$code.Contains('encodeWithRate(codec')){throw 'Server source mismatch'}
Set-Content $encoder $code -Encoding utf8
Set-Content "$dest\gen\BuildConfig.java" 'package com.genymobile.scrcpy; public final class BuildConfig { public static final boolean DEBUG=false; public static final String VERSION_NAME="5.2"; }' -Encoding ascii
Push-Location "$base\aidl"
try {
    Invoke-ServerBuild "$bt\aidl.exe" "-o$dest\gen" "-I$base\aidl" "$base\aidl\android\content\IOnPrimaryClipChangedListener.aidl"
    Invoke-ServerBuild "$bt\aidl.exe" "-o$dest\gen" "-I$base\aidl" "-p$platform\framework.aidl" "$base\aidl\android\view\IDisplayWindowListener.aidl"
} finally {Pop-Location}
Get-ChildItem "$base\java","$dest\gen" -Recurse -Filter *.java|ForEach-Object {'"'+$_.FullName.Replace('\','/')+'"'}|Set-Content "$dest\sources.txt" -Encoding utf8
Invoke-ServerBuild javac.exe '-J-Duser.language=en' -encoding UTF-8 -source 8 -target 8 '-Xlint:-options' -bootclasspath "$jar;$bt\core-lambda-stubs.jar" -d "$dest\classes" "@$dest\sources.txt"
Invoke-ServerBuild jar.exe cf "$dest\classes.jar" -C "$dest\classes" .
Invoke-ServerBuild java.exe -cp "$bt\lib\d8.jar" com.android.tools.r8.D8 --release --min-api 30 --lib $jar --output "$dest\server.zip" "$dest\classes.jar"
Copy-Item "$dest\server.zip" dist\MashiroCast\engine\scrcpy-server -Force
Get-Item dist\MashiroCast\engine\scrcpy-server|Select-Object Name,Length
