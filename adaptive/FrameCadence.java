package com.genymobile.scrcpy.video;

/** Paces GPU crops from capture timestamps, without waiting on the capture thread. */
public final class FrameCadence {
    private final long period, slack;
    private long next, previous;
    public FrameCadence(int fps){
        if(fps<=0)throw new IllegalArgumentException();
        period=Math.round(1000000000.0/fps);
        slack=period/10;
    }
    public boolean accept(long ns){
        if(next==0||ns<previous||ns-next>period*2){
            previous=ns;next=ns+period;return true;
        }
        if(ns==previous)return false;
        previous=ns;
        if(ns+slack<next)return false;
        // Keep fractional timing across samples, e.g. select 2 of 3 frames at 90 -> 60 Hz.
        next+=period;
        if(next<=ns)next=ns+period;
        return true;
    }
}
