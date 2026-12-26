package com.genymobile.scrcpy.audio;

import android.media.AudioRecord;
import android.media.AudioTimestamp;
import android.os.Process;
import java.nio.ByteBuffer;

/** Single consumer, one mixed stereo stream, no cross-thread handoff and no
 * packet assembly delay. Every returned packet is audio already available. */
public final class PcmReader {
    private final AudioRecord recorder;
    private final AudioTimestamp stamp=new AudioTimestamp();
    private final SampleClock clock=new SampleClock();
    private final ByteBuffer batch=ByteBuffer.allocateDirect(12288);
    private final ByteBuffer rest;
    private int pos,size;
    private long first;
    public long pts;
    private final boolean trace=android.util.Log.isLoggable("CastTiming",android.util.Log.DEBUG);
    private long previous,lastRead,maxSend,report,frames,maxGap,maxCollect,maxBatch;
    public PcmReader(AudioRecord recorder){
        this.recorder=recorder;
        batch.position(4);
        rest=batch.slice();batch.clear();
        try{
            if(Process.getThreadPriority(Process.myTid())>Process.THREAD_PRIORITY_AUDIO)
                Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO);
        }catch(SecurityException ignored){}
    }

    private int receive(){
        if(trace&&lastRead!=0)maxSend=Math.max(maxSend,System.nanoTime()/1000-lastRead);
        if(pos==size){
            // AudioRecord writes at the base address of a direct ByteBuffer,
            // irrespective of position. The slice starts after one stereo frame.
            batch.clear();
            int n=recorder.read(batch,4,AudioRecord.READ_BLOCKING);
            if(n!=4)return n<=0?n:AudioRecord.ERROR;
            int more=recorder.read(rest,rest.capacity(),AudioRecord.READ_NON_BLOCKING);
            if(more<0)return more;
            size=n+more;pos=0;
            long now=System.nanoTime()/1000;
            boolean ok=false;
            if(clock.shouldProbe())try{
                ok=recorder.getTimestamp(stamp,AudioTimestamp.TIMEBASE_MONOTONIC)==AudioRecord.SUCCESS;
            }catch(RuntimeException ignored){}
            first=clock.batch(now,size/4,ok?stamp.nanoTime/1000:0,stamp.framePosition,size<batch.capacity());
            if(trace){
                long gap=previous==0?0:now-previous;
                previous=now;
                maxGap=Math.max(maxGap,gap);
                maxBatch=Math.max(maxBatch,size/4);
                maxCollect=Math.max(maxCollect,System.nanoTime()/1000-now);
                if(report==0)report=now;
                if(now-report>=1000000){
                    android.util.Log.d("CastTiming","PCM out frames="+frames+" span="+(now-report)
                        +" period="+maxBatch+" captureGap="+maxGap+" writer="+maxSend
                        +" stampUs="+maxCollect+" first age(us)="+(now-first)
                        +" priority="+Process.getThreadPriority(Process.myTid()));
                    frames=maxGap=maxBatch=maxSend=maxCollect=0;
                    report=now;
                }
            }
        }
        pts=first+pos*1000L/192;
        return size-pos;
    }
    private void advance(int n){
        pos+=n;
        if(trace){frames+=n/4;lastRead=System.nanoTime()/1000;}
    }
    public int read(byte[] chunk,int offset){
        int n=receive();
        if(n<=0)return n;
        n=Math.min(n,Math.min(4096,chunk.length-offset));
        batch.position(pos);batch.get(chunk,offset,n);
        advance(n);
        return n;
    }
    public int read(ByteBuffer dst){
        int n=receive();
        if(n<=0)return n;
        dst.clear();
        n=Math.min(n,dst.remaining());
        batch.position(pos);batch.limit(pos+n);
        dst.put(batch);dst.flip();batch.limit(batch.capacity());
        advance(n);
        return n;
    }
}
