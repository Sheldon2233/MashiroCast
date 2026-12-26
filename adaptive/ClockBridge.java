package com.genymobile.scrcpy.video;

import android.net.LocalSocket;
import java.io.DataOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.FileDescriptor;
import java.nio.ByteBuffer;
import java.util.List;
import com.genymobile.scrcpy.model.CodecOption;
import com.genymobile.scrcpy.util.IO;

/** Only negotiated by the paired MashiroCast scrcpy client. No extra ports. */
public final class ClockBridge {
    private static FileDescriptor active;
    private static long next;
    private static InputStream input;
    private static volatile LocalSocket readyAudio;
    static int pressure;
    // Preserve bit 31 (session) and bit 0 (client resize). The remaining
    // bits carry source width and height only on our negotiated video stream.
    private static int bounds;
    static void source(int w,int h){
        bounds=w>0&&h>0&&w<32768&&h<32768?(w<<16)|(h<<1):0;
    }
    public static int dimensions(FileDescriptor fd){return fd==active?bounds:0;}
    private ClockBridge(){}
    public static void start(LocalSocket socket,LocalSocket sound,List<CodecOption> opts,boolean control)throws IOException{
        if(socket==null||opts==null||!opts.removeIf(o->"mc-clock".equals(o.getKey())))return;
        input=socket.getInputStream();
        DataOutputStream out=new DataOutputStream(socket.getOutputStream());
        for(int i=0;i<4;i++){
            int probe=input.read();
            if(probe!=0x53 && !(control && i==3 && probe==0x54))throw new IOException("Clock probe");
            out.writeLong(System.nanoTime()/1000);
            out.flush();
            if(probe==0x54){
                byte[] id=new byte[32];
                new java.io.DataInputStream(input).readFully(id);
                FilesBridge.start(new String(id,java.nio.charset.StandardCharsets.US_ASCII));
            }
        }
        active=socket.getFileDescriptor();
        readyAudio=sound;
    }
    // Avoid capturing into the ADB tunnel while Windows is still creating
    // its renderer and demuxers. Only the audio worker waits for the cue.
    public static void awaitAudio() throws IOException {
        LocalSocket s=readyAudio;
        if(s==null)return;
        readyAudio=null;
        InputStream pipe=s.getInputStream();
        long until=System.nanoTime()+900000000L;
        while(pipe.available()==0&&System.nanoTime()<until){
            if(Thread.currentThread().isInterrupted())return;
            java.util.concurrent.locks.LockSupport.parkNanos(1500000);
        }
        if(pipe.available()>0 && pipe.read()==0x42){
            // Negotiate before any samples exist. The optional connection
            // cannot introduce a wait on the recorder during streaming.
            s.setSoTimeout(600);
            try{
                com.genymobile.scrcpy.audio.LanAudio.start(new java.io.DataInputStream(pipe));
            }catch(IOException | RuntimeException ignored){
                // An incomplete offer cannot affect primary capture.
            }finally{s.setSoTimeout(0);}
        }
    }
    // A reserved length cannot collide with a valid scrcpy packet or session.
    // The PC measures drift from the fastest timestamps in a rolling window.
    public static void pulse(FileDescriptor fd,ByteBuffer header)throws IOException{
        if(fd!=active)return;
        long now=System.nanoTime()/1000;
        if(now<next)return;
        next=now+500000;
        if(input.available()>0)pressure=Math.min(2,Math.max(0,input.read()));
        header.clear();header.putLong(System.nanoTime()/1000);header.putInt(-5);header.flip();
        IO.writeFully(fd,header);
    }
}
