package com.genymobile.scrcpy.video;

import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaFormat;
import java.io.IOException;

/** Helpers compiled exclusively into the Android 16+ scrcpy server. */
final class EncoderChoice {
    static boolean wired,directOnly;
    static MediaCodec preferHardware(String mime)throws IOException{
        try{
            for(MediaCodecInfo info:new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos()){
                if(!info.isEncoder()||info.isAlias()||!info.isHardwareAccelerated())continue;
                for(String type:info.getSupportedTypes()){
                    if(!type.equalsIgnoreCase(mime))continue;
                    for(int format:info.getCapabilitiesForType(type).colorFormats){
                        if(format!=MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)continue;
                        try{return MediaCodec.createByCodecName(info.getName());}
                        catch(IOException|RuntimeException unavailable){break;}
                    }
                }
            }
        }catch(RuntimeException ignored){}
        return MediaCodec.createEncoderByType(mime);
    }
    static int limit(MediaCodec codec){
        try{
            MediaCodecInfo info=codec.getCodecInfo();
            String type=codec.getOutputFormat().getString(MediaFormat.KEY_MIME);
            return info.getCapabilitiesForType(type).getVideoCapabilities().getBitrateRange().getUpper();
        }catch(RuntimeException unavailable){return Integer.MAX_VALUE;}
    }
    static void configure(MediaCodec codec,MediaFormat format){
        if(format.containsKey("mc-wired")){
            wired=format.getInteger("mc-wired")==1;
            format.removeKey("mc-wired");
        }
        try{
            String type=format.getString(MediaFormat.KEY_MIME);
            int cap=codec.getCodecInfo().getCapabilitiesForType(type).getVideoCapabilities().getBitrateRange().getUpper();
            format.setInteger(MediaFormat.KEY_BIT_RATE,Math.min(cap,format.getInteger(MediaFormat.KEY_BIT_RATE)));
        }catch(RuntimeException ignored){}
        int hz=format.getInteger(MediaFormat.KEY_FRAME_RATE,60);
        format.setInteger(MediaFormat.KEY_LATENCY,0);
        format.setInteger(MediaFormat.KEY_PRIORITY,0);
        if(!codec.getCodecInfo().isHardwareAccelerated()){
            if(!directOnly){
                format.removeKey(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER);
                format.removeKey(MediaFormat.KEY_MAX_FPS_TO_ENCODER);
            }else{
                format.setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER,100000);
                format.setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER,hz);
            }
        }
        if(hz>=60&&codec.getCodecInfo().isHardwareAccelerated()){
            format.setInteger(MediaFormat.KEY_OPERATING_RATE,hz);
        }
        try{ScreenEncoding.configure(codec,format,!wired);}
        catch(IllegalArgumentException bad){
            // Retry with the same resolution and fps, without optional scheduling keys.
            codec.reset();
            format.removeKey(MediaFormat.KEY_OPERATING_RATE);
            format.removeKey(MediaFormat.KEY_PRIORITY);
            format.removeKey(MediaFormat.KEY_LATENCY);
            format.removeKey(MediaFormat.KEY_MAX_B_FRAMES);
            codec.configure(format,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE);
        }
    }
}
