package com.genymobile.scrcpy.video;

/** Called about once per second. No oscillation between full speed and cooling mode. */
public final class LoadGuard {
    private int pressure,healthy,low;
    private boolean cooling;
    public int limit(int requested){return cooling?Math.min(30,requested):requested;}
    public boolean update(int thermal,boolean lowMemory){
        low=lowMemory?low+1:0;
        pressure=thermal>=3||lowMemory?pressure+1:0;
        healthy=thermal<=1&&!lowMemory?healthy+1:0;
        if(pressure>=2)cooling=true;
        if(healthy>=30)cooling=false;
        return thermal<4&&low<5;
    }
}
