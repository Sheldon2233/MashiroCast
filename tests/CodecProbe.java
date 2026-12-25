import android.media.*;
import java.util.Arrays;
public final class CodecProbe {
    static void probe(MediaCodecInfo info,String mime,int w,int h,int mbps,int fps,boolean tuned){
        MediaCodec c=null;
        String phase="create",result;
        try{
            c=MediaCodec.createByCodecName(info.getName());
            MediaFormat f=MediaFormat.createVideoFormat(mime,w,h);
            f.setInteger(MediaFormat.KEY_COLOR_FORMAT,MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface);
            f.setInteger(MediaFormat.KEY_BIT_RATE,mbps*1000000);
            f.setInteger(MediaFormat.KEY_FRAME_RATE,fps);
            f.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL,2);
            if(tuned){
                f.setInteger(MediaFormat.KEY_PRIORITY,0);
                f.setInteger(MediaFormat.KEY_LATENCY,1);
                f.setInteger(MediaFormat.KEY_MAX_B_FRAMES,0);
                f.setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER,fps);
                f.setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER,150000);
            }
            phase="configure";c.configure(f,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE);
            phase="surface";android.view.Surface s=c.createInputSurface();
            try{phase="start";c.start();result="ok";}finally{s.release();}
        }catch(Exception e){result=phase+"."+e.getClass().getSimpleName();}
        finally{if(c!=null)c.release();}
        System.out.println("  "+w+"x"+h+" "+mbps+"M "+fps+"Hz "+(tuned?"tuned ":"basic ")+result);
    }
    public static void main(String[] args){
        for(MediaCodecInfo info:new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos()){
            if(!info.isEncoder()||info.isAlias())continue;
            for(String mime:info.getSupportedTypes()){
                if(!Arrays.asList("video/avc","video/hevc","video/av01").contains(mime))continue;
                MediaCodecInfo.CodecCapabilities caps=info.getCapabilitiesForType(mime);
                MediaCodecInfo.VideoCapabilities vc=caps.getVideoCapabilities();
                int mbps=Math.min(70,vc.getBitrateRange().getUpper()/1000000);
                System.out.println(info.getName()+" HW="+info.isHardwareAccelerated()+" maxInstances="+caps.getMaxSupportedInstances()
                    +" W="+vc.getSupportedWidths()+" H="+vc.getSupportedHeights()+" align="+vc.getWidthAlignment()+"x"+vc.getHeightAlignment()
                    +" bitrate="+vc.getBitrateRange()+" native="+vc.isSizeSupported(1440,3200)+" native60="+vc.areSizeAndRateSupported(1440,3200,60));
                if(mime.equals("video/avc")){
                    for(int h:new int[]{2400,2560,2688,2800,2848,2880,2912,2928,3008,3072,3184})
                        probe(info,mime,1440,h,8,60,false);
                    probe(info,mime,1280,3200,8,60,false);
                    probe(info,mime,1600,2880,8,60,false);
                }
                probe(info,mime,1440,3200,mbps,60,true);
                probe(info,mime,1440,3200,mbps,60,false);
                probe(info,mime,1440,3200,8,30,false);
                probe(info,mime,3200,1440,8,30,false);
                probe(info,mime,1440,1600,8,60,false);
                probe(info,mime,1080,2400,8,60,false);
                probe(info,mime,720,1600,8,60,false);
            }
        }
    }
}
