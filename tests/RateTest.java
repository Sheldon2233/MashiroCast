import com.genymobile.scrcpy.video.VideoBuffer;
import com.genymobile.scrcpy.video.LoadGuard;
import com.genymobile.scrcpy.video.FrameSize;
import com.genymobile.scrcpy.video.FrameCadence;
import com.genymobile.scrcpy.video.RatePolicy;
public final class RateTest {
    static void check(boolean b){if(!b)throw new AssertionError();}
    public static void main(String[] args){
        for(int source:new int[]{60,90,120,144}){
            for(int target:new int[]{30,60,90,120}){
                FrameCadence cadence=new FrameCadence(target);
                int count=0;
                for(int i=0;i<10*source;i++){
                    long pts=1000000000L+i*1000000000L/source;
                    if(cadence.accept(pts))count++;
                    check(!cadence.accept(pts));
                }
                check(Math.abs(count-10*Math.min(target,source))<=1);
                check(cadence.accept(15000000000L)&&cadence.accept(1000000000L));
            }
        }
        System.out.println("PASS 16 source and target cadence combinations including 90->60 and 120->90");
        LoadGuard guard=new LoadGuard();
        check(guard.update(3,false)&&guard.limit(60)==60);
        check(guard.update(3,false)&&guard.limit(60)==30);
        for(int i=0;i<29;i++)check(guard.update(1,false)&&guard.limit(60)==30);
        check(guard.update(1,false)&&guard.limit(60)==60);
        check(!guard.update(4,false));
        for(int i=0;i<4;i++)check(guard.update(0,true));
        check(!guard.update(0,true));
        for(int n:new int[]{1,2,4}){
            VideoBuffer[] units=VideoBuffer.group(n,false);
            int cap=8388608/n;
            java.nio.ByteBuffer frame=java.nio.ByteBuffer.allocate(cap+1);
            for(VideoBuffer unit:units){
                frame.rewind();unit.read(frame,cap);
                byte[] old=unit.bytes;
                for(int i=0;i<10000;i++){
                    frame.rewind();unit.read(frame,111);
                    check(old==unit.bytes);
                }
                try{frame.rewind();unit.read(frame,cap+1);throw new AssertionError();}
                catch(IllegalArgumentException expected){}
            }
            check(VideoBuffer.length(units)==(n-1)*4+n*111);
            units[n-1].size=0;check(VideoBuffer.length(units)==0);
        }
        System.out.println("PASS bounded 1/2/4-unit reuse, incomplete frames, thermal and memory protection");
        for(int[] sample:new int[][]{{1440,3200,1440,1440,2560},{1080,2340,1440,1440,2560},{1440,3200,0,1440,3200},{1400,3200,0,1400,3200},{1440,3200,720,720,1600},
                {1440,3200,1080,1080,2400},{1080,2340,720,720,1560},{720,1280,1080,720,1280}}){
            int[] port=FrameSize.fit(sample[0],sample[1],sample[2]),land=FrameSize.fit(sample[1],sample[0],sample[2]);
            check(port[0]==sample[3]&&port[1]==sample[4]&&land[0]==port[1]&&land[1]==port[0]);
        }
        System.out.println("PASS native, 1440x2560, 1080p and 720p in both orientations");
        for (int cap:new int[]{8000000,20000000,100000000}){
            RatePolicy p=new RatePolicy(cap);
            for(int i=0;i<12;i++)p.update(-50,550,12,4,0,1000000);
            check(p.target()==cap);
            int underLoad=p.update(-50,550,300,120,0,cap);
            check(underLoad<cap);
            for(int i=0;i<15;i++)p.update(-85,30,20,5,0,1000000);
            check(p.target()==p.floor);
            int weak=p.target();
            for(int i=0;i<2;i++)check(p.update(-46,500,3,1,0,1000000)==weak);
            for(int i=0;i<26;i++)p.update(-46,500,5,1,0,1000000);
            check(p.target()==cap);
            check(p.update(0,0,0,0,60,cap)<cap);
            for(int i=0;i<6;i++)p.update(-86,18,480,180,5,6000000);
            System.out.println("WEAK cap="+cap+" stalled="+p.target());
            check(p.target()>=p.safetyFloor&&p.target()<=p.floor);
            int limited=p.target();
            for(int i=0;i<2;i++)check(p.update(-48,780,6,3,0,3000000)==limited);
            for(int i=0;i<70;i++)p.update(-48,780,6,3,0,3000000);
            check(p.target()==cap);
            for(int i=0;i<200;i++)check(p.update(i%2==0?-88:-45,100,4,1,0,0)>=p.floor);
            java.util.Random rng=new java.util.Random(902);
            for (int i=0;i<5000;i++) {
                int target=p.update(-30-rng.nextInt(60),rng.nextInt(500),rng.nextInt(200),rng.nextInt(100),0,cap/2);
                check(target>=p.safetyFloor && target<=cap);
            }
            RatePolicy.Pacer pace=new RatePolicy.Pacer(cap);
            long now=10000000000L,begin=now,bits=0;
            for(int i=0;i<1000;i++){
                int bytes=1000+rng.nextInt(120000);bits+=8L*bytes;
                now+=pace.reserve(now,bytes);
                check(bits<=cap*((now-begin)/1e9+0.12)+1);
            }
            System.out.println("PASS drop, recovery, bounds, pacing, ceiling "+cap);
        }
    }
}
