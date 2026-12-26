package com.genymobile.scrcpy.audio;

import android.media.MediaCodec;
import com.genymobile.scrcpy.util.Ln;
import java.nio.ByteBuffer;

/** Probe capture before scrcpy commits its audio header. Never reroute to a microphone. */
public final class ResilientAudio implements AudioCapture {
    private final AudioCapture first, backup;
    private AudioCapture current;
    private final ByteBuffer initial=ByteBuffer.allocateDirect(AudioConfig.MAX_READ_SIZE);
    private final MediaCodec.BufferInfo info=new MediaCodec.BufferInfo();
    private int pending;

    public ResilientAudio(AudioCapture primary,AudioCapture secondary){
        first=primary;backup=secondary;
    }
    public void checkCompatibility(){} // Each route has its own API level requirement.
    private boolean open(AudioCapture candidate){
        if(candidate==null||Thread.currentThread().isInterrupted())return false;
        current=candidate;
        try{
            current.checkCompatibility();
            current.start();
            initial.clear();
            pending=current.read(initial,info);
            if(pending>0&&pending<=initial.capacity())return true;
        }catch(AudioCaptureException|RuntimeException|LinkageError failure){
            Ln.w("Audio route unavailable: "+failure.getClass().getSimpleName());
        }
        stop();
        return false;
    }
    public void start() throws AudioCaptureException {
        try{android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_AUDIO);}
        catch(SecurityException ignored){}
        if(open(first))return;
        if(open(backup)){
            Ln.i("MC_AUDIO playback");
            return;
        }
        Ln.w("MC_AUDIO unavailable");
        throw new AudioCaptureException();
    }
    public int read(ByteBuffer buffer,MediaCodec.BufferInfo out){
        if(pending==0)return current.read(buffer,out);
        int n=pending;
        pending=0;
        initial.position(0);
        initial.limit(n);
        buffer.put(initial);
        buffer.position(0);
        out.set(0,n,info.presentationTimeUs,info.flags);
        return n;
    }
    public void stop(){
        AudioCapture closing=current;
        current=null;pending=0;
        if(closing!=null)try{closing.stop();}catch(RuntimeException ignored){}
    }
}
