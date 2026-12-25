package cn.mashiro.cast;

import android.media.*;
import android.view.Display;
import java.util.*;

/** Prefer an exact-size hardware encoder. Capability declarations are not a measured frame rate. */
final class EncoderPlan {
    static final String[] TYPES={"","video/avc","video/hevc","video/av01"};
    static final String[] NAMES={"","H.264","H.265","AV1"};
    final MediaCodecInfo info;
    final int kind,score,instances;
    final boolean rateOK,exact,sizeOK;
    EncoderPlan(MediaCodecInfo info,int kind,int width,int height,int fps){
        this.info=info;this.kind=kind;
        MediaCodecInfo.CodecCapabilities cc=info.getCapabilitiesForType(TYPES[kind]);
        MediaCodecInfo.VideoCapabilities vc=cc.getVideoCapabilities();
        instances=cc.getMaxSupportedInstances();
        boolean surface=false;
        for(int c:cc.colorFormats)if(c==MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)surface=true;
        if(!surface)throw new IllegalArgumentException();
        exact=width%vc.getWidthAlignment()==0&&height%vc.getHeightAlignment()==0;
        int w=width-width%vc.getWidthAlignment(),h=height-height%vc.getHeightAlignment();
        sizeOK=vc.isSizeSupported(w,h);
        rateOK=vc.areSizeAndRateSupported(w,h,fps);
        int points=0;
        List<MediaCodecInfo.VideoCapabilities.PerformancePoint> pp=vc.getSupportedPerformancePoints();
        if(pp!=null){
            MediaCodecInfo.VideoCapabilities.PerformancePoint desired=new MediaCodecInfo.VideoCapabilities.PerformancePoint(w,h,fps);
            for(MediaCodecInfo.VideoCapabilities.PerformancePoint item:pp)if(item.covers(desired)){points=150;break;}
        }
        score=(info.isHardwareAccelerated()?1000:0)+(exact?500:0)+(rateOK?250:0)+points+
              (vc.isSizeSupported(w,h)?100:0)+(kind==2?30:kind==1?20:10);
    }
    static List<EncoderPlan> candidates(String choice,int w,int h,int fps){
        ArrayList<EncoderPlan> result=new ArrayList<>();
        for(MediaCodecInfo entry:new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos()){
            if(!entry.isEncoder()||entry.isAlias())continue;
            for(int k=1;k<=3;k++){
                if(!choice.equals("auto")&&!choice.equals(k==1?"h264":k==2?"h265":"av1"))continue;
                for(String type:entry.getSupportedTypes())if(type.equalsIgnoreCase(TYPES[k])){
                    try{result.add(new EncoderPlan(entry,k,w,h,fps));}catch(RuntimeException badDeclaration){}
                }
            }
        }
        result.sort((a,b)->Integer.compare(b.score,a.score));
        return result;
    }
    static String describe(Display display,int w,int h){
        int maxW=0,maxH=0;
        float maxHz=0;
        for(Display.Mode mode:display.getSupportedModes()){
            int a=Math.max(mode.getPhysicalHeight(),mode.getPhysicalWidth()),b=Math.min(mode.getPhysicalHeight(),mode.getPhysicalWidth());
            if(a*b>maxW*maxH){maxW=a;maxH=b;}
            maxHz=Math.max(maxHz,mode.getRefreshRate());
        }
        StringBuilder s=new StringBuilder("当前画面  "+w+" × "+h+"\n系统报告  "+Math.round(display.getRefreshRate())+" Hz   /   最高 "+Math.round(maxHz)+" Hz\n");
        if(Projection.active&&Projection.virtualHz>0)s.append("共享显示报告  ").append(Projection.virtualHz).append(" Hz\n");
        if(maxW*maxH>w*h)s.append("系统还提供更高分辨率，请检查显示设置。\n");
        s.append("\n原尺寸 60 FPS 编码能力\n");
        List<EncoderPlan> plans=candidates("auto",w,h,60);
        boolean[] seen=new boolean[4];
        for(EncoderPlan p:plans){
            if(seen[p.kind])continue;
            seen[p.kind]=true;
            s.append(NAMES[p.kind]).append(p.info.isHardwareAccelerated()?" 硬件":" 软件")
             .append(!p.sizeOK?" · 超出尺寸声明":p.exact&&p.rateOK?" · 声明支持":" · 未确认").append("\n");
        }
        s.append("\n在系统显示设置里选择最高分辨率和刷新率，并检查目标应用的高刷开关。静止画面帧率会降低。请以动态画面中的实测值为准。");
        return s.toString();
    }
}
