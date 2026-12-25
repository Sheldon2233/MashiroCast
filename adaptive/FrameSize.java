package com.genymobile.scrcpy.video;

/** Shared by MediaProjection and the patched scrcpy screen capture. Zero means native. */
public final class FrameSize {
    public static int[] fit(int width,int height,int shortEdge){
        if(width<=0||height<=0)throw new IllegalArgumentException();
        if(shortEdge==1440)return width<=height?new int[]{1440,2560}:new int[]{2560,1440};
        if(shortEdge!=720&&shortEdge!=1080&&shortEdge!=0)throw new IllegalArgumentException();
        int min=Math.min(width,height);
        if(shortEdge==0||min<=shortEdge)return new int[]{width,height};
        int other=2*(int)Math.round((double)Math.max(width,height)*shortEdge/(2*min));
        return width<height?new int[]{shortEdge,other}:new int[]{other,shortEdge};
    }
}
