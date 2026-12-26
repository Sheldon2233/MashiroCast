package com.genymobile.scrcpy.audio;

import android.media.AudioRecord;
import android.media.MediaCodec;
import java.nio.ByteBuffer;

/** MashiroCast replacement for the scrcpy capture reader. */
public final class AudioRecordReader {
    private final PcmReader pcm;
    public AudioRecordReader(AudioRecord recorder){pcm=new PcmReader(recorder);}
    public int read(ByteBuffer data,MediaCodec.BufferInfo info){
        int count=pcm.read(data);
        if(count<=0)return count;
        long pts=pcm.pts;
        info.set(0,count,pts,0);
        return count;
    }
}
