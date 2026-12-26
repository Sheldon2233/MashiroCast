package com.genymobile.scrcpy.audio;

/** A timeline for contiguous mixed PCM. Use the hardware clock to correct
 * drift, not the arrival time of a burst. All times are monotonic us. */
public final class SampleClock {
    private long origin,frames,probe,previous,counterBase;
    private boolean aligned,saturated;
    public long batch(long now,int count,long hardware,long position,boolean drained){
        long end=frames+count;
        boolean usable=hardware>0&&position>=0&&drained&&hardware<=now+5000&&hardware>now-35000;
        if(usable){
            long bias=position-end;
            // A driver position may move a mixer period either side of our
            // read when a track starts/stops. Reset only with independent
            // evidence of lost samples, never merely for a full FIFO read.
            long lag=now-end*1000/48-origin;
            boolean lost=origin!=0&&lag>80000&&
                (saturated||aligned&&bias-counterBase>1536);
            if(!aligned||lost){
                counterBase=bias;aligned=true;
                if(lost)origin=hardware-end*1000/48;
            }
            saturated=false;
        }
        if(!drained)saturated=true;
        // When a blocked writer leaves multiple reads queued, the first full
        // read is not the newest sound. Keep its original timestamp; only the
        // last, drained read can establish the new capture epoch.
        long result=stamp(now,count,usable||(!aligned&&!drained)?hardware:0,position-counterBase,drained);
        if(saturated)probe=frames;
        return result;
    }
    public boolean shouldProbe(){return frames>=probe;}
    public long stamp(long nowUs,int samples,long hardwareUs,long hardwareFrame){
        return stamp(nowUs,samples,hardwareUs,hardwareFrame,true);
    }
    private long stamp(long nowUs,int samples,long hardwareUs,long hardwareFrame,boolean drained){
        long elapsed=frames*1000/48;
        long fallback=nowUs-(frames+samples)*1000/48;
        if(shouldProbe()){
            probe=frames+12000;
            if(hardwareUs>0&&hardwareFrame>=0){
                long base=hardwareUs-hardwareFrame*1000/48;
                long first=base+elapsed;
                if(first<=nowUs+5000&&first>=nowUs-250000){
                    if(origin==0)origin=base;
                    // A persistent one-period error is still a position mismatch,
                    // even when spread over many probes. Do not slowly adopt it.
                    else if(Math.abs(base-origin)<4000)
                        origin+=Math.max(-100,Math.min(100,(base-origin)/16));
                }
            }
        }
        // Fail over only for a discontinuous epoch. An isolated late read or
        // an early wake must not repeat or skip a whole period of timestamps.
        if(origin==0||(drained&&(origin+elapsed<nowUs-250000||origin+elapsed>nowUs+50000)))origin=fallback;
        else if(drained && origin+elapsed>nowUs) {
            // A startup burst may contain several short reads at once.
            // Correct an early phase without subtracting a whole packet.
            origin-=Math.min(100,origin+elapsed-nowUs);
        }
        long pts=Math.max(previous+1,origin+elapsed);
        previous=pts;frames+=samples;
        return pts;
    }
}
