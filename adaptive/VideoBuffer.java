package com.genymobile.scrcpy.video;

import java.nio.ByteBuffer;

/** One retained access unit per encoder. A complete video frame has a shared 8 MiB ceiling. */
public final class VideoBuffer {
    private final int limit;
    public byte[] bytes=new byte[0];
    public int size;
    public VideoBuffer(int limit){this.limit=limit;}
    public void read(ByteBuffer src,int length){
        if(length<=0||length>limit||length>src.remaining())throw new IllegalArgumentException("Video unit size "+length);
        if(bytes.length<length){
            int n=4096;
            while(n<length)n*=2;
            bytes=new byte[Math.min(n,limit)];
        }
        src.get(bytes,0,length);size=length;
    }
    public static VideoBuffer[] group(int count,boolean config){
        if(count!=1&&count!=2&&count!=4)throw new IllegalArgumentException();
        VideoBuffer[] b=new VideoBuffer[count];
        for(int i=0;i<count;i++)b[i]=new VideoBuffer((config?256*1024:8*1024*1024)/count);
        return b;
    }
    public static int length(VideoBuffer[] group){
        int length=(group.length-1)*4;
        for(VideoBuffer b:group){
            if(b.size==0)return 0;
            length+=b.size;
        }
        return length;
    }
}
