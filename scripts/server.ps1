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
$device="$base\java\com\genymobile\scrcpy\device"
$conn="$device\DesktopConnection.java"
$network=(Get-Content $conn -Raw).Replace('    private LocalSocket getFirstSocket()', '    // MashiroCast: only the negotiated video connection carries timing probes.
    public void clockBridge(java.util.List<com.genymobile.scrcpy.model.CodecOption> options) throws IOException {
        com.genymobile.scrcpy.video.ClockBridge.start(videoSocket, audioSocket, options, controlSocket != null);
    }

    private LocalSocket getFirstSocket()')
if(!$network.Contains('ClockBridge.start(')){throw 'Timing channel mismatch'}
Set-Content $conn $network -Encoding utf8
$streamer="$device\Streamer.java"
$packets=(Get-Content $streamer -Raw).Replace('writeFrameMeta(fd, buffer.remaining(), pts, config, keyFrame);','// MashiroCast: timestamp for receiver feedback before the next video unit.
            com.genymobile.scrcpy.video.ClockBridge.pulse(fd, headerBuffer);
            writeFrameMeta(fd, buffer.remaining(), pts, config, keyFrame);')
$packets=$packets.Replace('headerBuffer.putInt(flags);','headerBuffer.putInt(flags | com.genymobile.scrcpy.video.ClockBridge.dimensions(fd));')
# Write a complete PCM packet to ADB in one call, without a separate 12-byte transfer.
$packets=$packets.Replace('private final ByteBuffer headerBuffer = ByteBuffer.allocate(12);',
'private final ByteBuffer headerBuffer = ByteBuffer.allocate(12);
    private final ByteBuffer samplePacket = ByteBuffer.allocateDirect(4108);')
$packets=$packets.Replace('if (sendFrameMeta) {','if (sendFrameMeta && codec == AudioCodec.RAW && !config && !keyFrame && buffer.remaining() <= 4096) {
            com.genymobile.scrcpy.audio.LanAudio.offer(pts,buffer);
            samplePacket.clear();
            samplePacket.putLong(pts).putInt(buffer.remaining()).put(buffer);
            samplePacket.flip();
            IO.writeFully(fd, samplePacket);
            return;
        }
        if (sendFrameMeta) {')
if(!$packets.Contains('IO.writeFully(fd, samplePacket)')){throw 'PCM pack mismatch'}
if(!$packets.Contains('ClockBridge.dimensions(fd)')){throw 'Session geometry mismatch'}
if(!$packets.Contains('ClockBridge.pulse(')){throw 'Frame timing mismatch'}
Set-Content $streamer $packets -Encoding utf8
$server="$base\java\com\genymobile\scrcpy\Server.java"
# The same controller thread handles a desktop commit and subsequent keys.
# This preserves key order without ever enabling clipboard autosync.
$controller="$base\java\com\genymobile\scrcpy\control\Controller.java"
$message="$base\java\com\genymobile\scrcpy\control\DeviceMessage.java"
$definition=(Get-Content $message -Raw).Replace('    private int type;', '    private int type;
    com.genymobile.scrcpy.video.SelectionTransfer selection;
    static DeviceMessage selected(int id) {
        DeviceMessage m = new DeviceMessage();
        m.type = 3;
        m.selection = com.genymobile.scrcpy.video.SelectionTransfer.capture(id);
        return m;
    }')
if(!$definition.Contains('SelectionTransfer.capture')){throw 'Device message mismatch'}
Set-Content $message $definition -Encoding utf8
$writer="$base\java\com\genymobile\scrcpy\control\DeviceMessageWriter.java"
$output=(Get-Content $writer -Raw).Replace('        dos.writeByte(type);','        if (type == 3) {
            msg.selection.write(dos);
            return;
        }
        dos.writeByte(type);')
if(!$output.Contains('msg.selection.write')){throw 'Device writer mismatch'}
Set-Content $writer $output -Encoding utf8
$controlText=(Get-Content $controller -Raw).Replace('    private boolean setClipboard(String text, boolean paste, long sequence) {',
'    private boolean setClipboard(String text, boolean paste, long sequence) {
        if ((sequence >>> 32) == 0x4d434350L) {
            if (!supportsInputEvents || paste || clipboardAutosync || !text.isEmpty()) return false;
            sender.send(DeviceMessage.selected((int) sequence));
            return true;
        }
        if (sequence == 0x4d434b4244000001L) {
            return supportsInputEvents && paste && com.genymobile.scrcpy.video.DropInput.keyboard(text);
        }')
if(!$controlText.Contains('DropInput.keyboard(text)')){throw 'Controller input mismatch'}
Set-Content $controller $controlText -Encoding utf8
Copy-Item adaptive/audio/*.java -Destination "$base\java\com\genymobile\scrcpy\audio"
# Initialize the timestamp reader and both direct buffers before recording.
# A cold class load after startRecording can fill the FIFO during setup.
foreach($class in 'AudioDirectCapture','AudioPlaybackCapture'){
    $capture="$base\java\com\genymobile\scrcpy\audio\$class.java"
    $body=(Get-Content $capture -Raw).Replace([string][char]13,'')
    $before="        recorder.startRecording();"+[char]10+"        reader = new AudioRecordReader(recorder);"
    if(!$body.Contains($before)){throw "Audio startup mismatch: $class"}
    $after="        reader = new AudioRecordReader(recorder);"+[char]10+"        recorder.startRecording();"
    Set-Content $capture $body.Replace($before,$after) -Encoding utf8
}
$raw="$base\java\com\genymobile\scrcpy\audio\AudioRawRecorder.java"
$audioCode=(Get-Content $raw -Raw).Replace('capture.checkCompatibility();','com.genymobile.scrcpy.video.ClockBridge.awaitAudio();
                capture.checkCompatibility();')
$audioCode=$audioCode.Replace('            capture.stop();','            com.genymobile.scrcpy.audio.LanAudio.close();
            capture.stop();')
if(!$audioCode.Contains('LanAudio.close();') -or !$packets.Contains('LanAudio.offer(pts,buffer)')){throw 'Audio transport mismatch'}
if(!$audioCode.Contains('ClockBridge.awaitAudio();')){throw 'Raw capture timing mismatch'}
Set-Content $raw $audioCode -Encoding utf8
$patched=(Get-Content $server -Raw).Replace('Streamer audioStreamer = new Streamer(','
                // MashiroCast: a failed REMOTE_SUBMIX must not tear down the video.
                if (audioSource == AudioSource.OUTPUT || audioSource == AudioSource.PLAYBACK) {
                    audioCapture = new com.genymobile.scrcpy.audio.ResilientAudio(audioCapture,
                            audioSource == AudioSource.OUTPUT ? new AudioPlaybackCapture(false) : null);
                }
                Streamer audioStreamer = new Streamer(')
$patched=$patched.Replace('connection.sendDeviceMeta(Device.getDeviceName());','connection.sendDeviceMeta(Device.getDeviceName());
                connection.clockBridge(options.getVideoCodecOptions());')
# Check the actual primary display before starting any audio, video or control worker.
$patched=$patched.Replace('Controller controller = null;', 'if (!com.genymobile.scrcpy.video.ScreenGuard.install()) return;
            Controller controller = null;')
$patched=$patched.Replace('            connection.shutdown();','            com.genymobile.scrcpy.video.FilesBridge.stop();
            com.genymobile.scrcpy.video.ScreenGuard.stop();
            connection.shutdown();')
if(!$patched.Contains('ScreenGuard.stop();')){throw 'Screen guard teardown mismatch'}
if(!$patched.Contains('FilesBridge.stop();')){throw 'File teardown mismatch'}
if(!$patched.Contains('ScreenGuard.install()')){throw 'Screen guard mismatch'}
if(!$patched.Contains('connection.clockBridge(')){throw 'Clock handshake mismatch'}
if(!$patched.Contains('new com.genymobile.scrcpy.audio.ResilientAudio')){throw 'Audio patch mismatch'}
Set-Content $server $patched -Encoding utf8
$capture="$video\ScreenCapture.java"
$screen=Get-Content $capture -Raw
$screen=$screen.Replace('videoSize = filter.getOutputSize().constrain(videoConstraints);','// MashiroCast: the configured size is the short edge, including after rotation.
        Size source = filter.getOutputSize();
        ClockBridge.source(source.getWidth(),source.getHeight());
        int[] dims = FrameSize.fit(source.getWidth(), source.getHeight(), videoConstraints.getMaxSize());
        videoSize = new Size(dims[0],dims[1]);')
$screen=$screen.Replace('SurfaceControl.setDisplayProjection(display, 0, deviceRect, displayRect);','// Aspect fit on platforms where the DisplayManager mirror is unavailable.
            displayRect = new Rect(displayRect);
            float scale = Math.min((float)displayRect.width()/deviceRect.width(), (float)displayRect.height()/deviceRect.height());
            int w = Math.round(deviceRect.width()*scale), h = Math.round(deviceRect.height()*scale);
            int x = (displayRect.width()-w)/2, y = (displayRect.height()-h)/2;
            displayRect.set(x,y,x+w,y+h);
            SurfaceControl.setDisplayProjection(display, 0, deviceRect, displayRect);')
# Preserve the mirrored display through a rotation. Re-create only when
# the ROM rejects changing the sink/size on the existing virtual display.
$screen=$screen.Replace([string][char]13,'')
$screen=$screen.Replace(('        if (virtualDisplay != null) {
            virtualDisplay.release();
            virtualDisplay = null;
        }

        Size inputSize;').Replace([string][char]13,''),'        Size inputSize;')
$screen=$screen.Replace('            virtualDisplay = ServiceManager.getDisplayManager()', '            if (virtualDisplay != null) {
                try {
                    virtualDisplay.setSurface(null);
                    virtualDisplay.resize(inputSize.getWidth(), inputSize.getHeight(), Math.max(1,displayInfo.getDpi()));
                    virtualDisplay.setSurface(surface);
                    Ln.d("MC_RESIZE mirror reused");
                } catch (RuntimeException cannotReuse) {
                    try { virtualDisplay.release(); } catch (RuntimeException ignored) {}
                    virtualDisplay = null;
                }
            }
            if (virtualDisplay == null) virtualDisplay = ServiceManager.getDisplayManager()')
if(!$screen.Contains('MC_RESIZE mirror reused') -or $screen.Substring($screen.IndexOf('public void start('),$screen.IndexOf('Size inputSize;')-$screen.IndexOf('public void start(')).Contains('virtualDisplay.release();')){throw 'Mirror update mismatch'}
if(!$screen.Contains('FrameSize.fit(')){throw 'Unexpected display source'}
Set-Content $capture $screen -Encoding utf8
# Reuse the same bounded software input path in the app and in the ADB server.
$crop=(Get-Content android/src/SplitSurface.java -Raw).Replace('package cn.mashiro.cast;', 'package com.genymobile.scrcpy.video;')
Set-Content "$video\SplitSurface.java" $crop -Encoding utf8
# Arm the independent copy before MediaCodec is told to drain on rotation.
$control="$video\CaptureControl.java"
$reset=(Get-Content $control -Raw).Replace('        reset |= reason;',
'        if ((reason & RESET_REASON_DISPLAY_PROPERTIES_CHANGED) != 0) com.genymobile.scrcpy.audio.LanAudio.rotate();
        reset |= reason;')
if(!$reset.Contains('LanAudio.rotate();')){throw 'Rotation protection hook mismatch'}
Set-Content $control $reset -Encoding utf8
$encoder="$video\SurfaceEncoder.java"
$code=Get-Content $encoder -Raw
$code=$code.Replace('createFormat(codec.getMimeType(), videoBitRate,','createFormat(codec.getMimeType(), new RatePolicy(videoBitRate).target(),')
$code=$code.Replace('MediaCodec mediaCodec = MediaCodec.createEncoderByType(codec.getMimeType());','MediaCodec mediaCodec = EncoderChoice.preferHardware(codec.getMimeType());')
$code=$code.Replace('mediaCodec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);','EncoderChoice.configure(mediaCodec, format);')
$code=$code.Replace('Surface surface = null;', 'Surface surface = null;
                SplitSurface latest = null;')
$code=$code.Replace('capture.start(surface);','Surface input = surface;
                    if (!EncoderChoice.directOnly && !mediaCodec.getCodecInfo().isHardwareAccelerated()) {
                        latest = new SplitSurface();
                        try {
                            input = latest.open(size.getWidth(), size.getHeight(),
                                    format.getInteger(MediaFormat.KEY_FRAME_RATE, 60), new Surface[]{surface});
                        } catch (RuntimeException unsupported) {
                            latest.close();
                            latest = null;
                            EncoderChoice.directOnly = true;
                        }
                    }
                    capture.start(input);')
$code=$code.Replace('if (mediaCodecStarted) {','if (latest != null) latest.close();
                    if (mediaCodecStarted) {')
$code=$code.Replace('encode(mediaCodec, streamer);','encode(mediaCodec, streamer, latest);')
if(!$code.Contains('EncoderChoice.configure(') -or !$code.Contains('EncoderChoice.preferHardware(')){throw 'Encoder patch mismatch'}
$code=$code.Replace('private void encode(MediaCodec codec, Streamer streamer) throws IOException {','// Modified by MashiroCast: adapt bitrate in the active encoder.
    private void encode(MediaCodec codec, Streamer streamer, SplitSurface latest) throws IOException {
        try (AdaptiveRate rate = new AdaptiveRate(videoBitRate, EncoderChoice.limit(codec))) {
            encodeWithRate(codec, streamer, rate, latest);
        }
    }

    private void encodeWithRate(MediaCodec codec, Streamer streamer, AdaptiveRate rate, SplitSurface latest) throws IOException {')
$code=$code.Replace('int outputBufferId = codec.dequeueOutputBuffer(bufferInfo, -1);','if (latest != null && (latest.error != null || latest.stalled())) {
                EncoderChoice.directOnly = true;
                throw new IllegalStateException("Software capture stalled");
            }
            int outputBufferId = codec.dequeueOutputBuffer(bufferInfo, latest == null ? -1 : 50000);
            if (outputBufferId < 0) {
                eos = false;
                continue;
            }')
$code=$code.Replace('streamer.writePacket(codecBuffer, bufferInfo);','rate.before(codec, bufferInfo.size, isConfig ? 0 : bufferInfo.presentationTimeUs);
                    long writeStart = System.nanoTime();
                    streamer.writePacket(codecBuffer, bufferInfo);
                    if (!isConfig && latest != null) latest.encoded();
                    rate.after(codec, bufferInfo.size, System.nanoTime() - writeStart);')
if(!$code.Contains('latest.open(') -or !$code.Contains('latest.stalled()') -or !$code.Contains('rate.after(codec') -or !$code.Contains('encodeWithRate(codec')){throw 'Server source mismatch'}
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
Invoke-ServerBuild java.exe -cp "$bt\lib\d8.jar" com.android.tools.r8.D8 --release --min-api 36 --lib $jar --output "$dest\server.zip" "$dest\classes.jar"
Copy-Item "$dest\server.zip" dist\MashiroCast\engine\scrcpy-server -Force
Get-Item dist\MashiroCast\engine\scrcpy-server|Select-Object Name,Length
