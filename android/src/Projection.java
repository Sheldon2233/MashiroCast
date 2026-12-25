package cn.mashiro.cast;

import android.app.*;
import android.content.*;
import android.content.pm.*;
import android.graphics.Rect;
import com.genymobile.scrcpy.video.FrameSize;
import android.hardware.display.*;
import android.media.*;
import android.media.projection.*;
import android.net.wifi.*;
import android.os.*;
import android.view.*;
import java.io.*;
import java.nio.ByteBuffer;
import java.util.concurrent.locks.LockSupport;
import com.genymobile.scrcpy.video.RatePolicy;
import com.genymobile.scrcpy.video.VideoBuffer;
import com.genymobile.scrcpy.video.LoadGuard;

public final class Projection extends Service {
    static volatile boolean active;
    static volatile int virtualHz;
    private volatile boolean closing;
    private volatile Link.Session link;
    private volatile DataOutputStream out;
    private MediaProjection projection;
    private DisplayManager displays;
    private VirtualDisplay display;
    private volatile long dimensions;
    // Cache only deterministic configure failures for this session, never resource contention.
    private final java.util.Set<String> rejected=new java.util.HashSet<>();
    private final LoadGuard guard=new LoadGuard();
    private final ActivityManager.MemoryInfo memory=new ActivityManager.MemoryInfo();
    private long lastHealth;
    private int density;
    private boolean adjustLoad()throws IOException{
        long now=SystemClock.elapsedRealtime();
        if(now-lastHealth<950)return false;
        lastHealth=now;
        int requested=Integer.parseInt(options[1]),before=guard.limit(requested);
        int thermal=getSystemService(PowerManager.class).getCurrentThermalStatus();
        getSystemService(ActivityManager.class).getMemoryInfo(memory);
        if(!guard.update(thermal,memory.lowMemory)){
            send(7,new byte[]{1});closing=true;throw new IOException("System under pressure");
        }
        return before!=guard.limit(requested);
    }
    private String[] options;
    private RatePolicy policy;
    private RatePolicy.Pacer budget;
    private WifiManager wifi;
    private volatile int rssi,tx;
    private volatile boolean wired;
    private Thread sampler;
    private final Handler main=new Handler(Looper.getMainLooper());
    private final MediaProjection.Callback changes=new MediaProjection.Callback(){
        @Override public void onStop(){finishCast();}
        @Override public void onCapturedContentResize(int w,int h){resize(w,h);}
    };
    private final DisplayManager.DisplayListener legacy=new DisplayManager.DisplayListener(){
        public void onDisplayChanged(int id){if(id==Display.DEFAULT_DISPLAY)physicalSize();}
        public void onDisplayAdded(int id){}
        public void onDisplayRemoved(int id){}
    };
    private void resize(int w,int h){
        if(w>0&&h>0)dimensions=((long)w<<32)|(h&0xffffffffL);
    }
    private void physicalSize(){
        Display d=displays.getDisplay(Display.DEFAULT_DISPLAY);
        Context dc=createDisplayContext(d).createWindowContext(WindowManager.LayoutParams.TYPE_APPLICATION,null);
        Rect r=dc.getSystemService(WindowManager.class).getMaximumWindowMetrics().getBounds();
        resize(r.width(),r.height());
    }
    public IBinder onBind(Intent i){return null;}
    public int onStartCommand(Intent i,int flags,int id){
        if(i==null||"stop".equals(i.getAction())){finishCast();return START_NOT_STICKY;}
        if(active)return START_NOT_STICKY;
        active=true;
        try{
            NotificationManager nm=getSystemService(NotificationManager.class);
            nm.createNotificationChannel(new NotificationChannel("display","屏幕共享",NotificationManager.IMPORTANCE_LOW));
            PendingIntent stop=PendingIntent.getService(this,1,new Intent(this,Projection.class).setAction("stop"),PendingIntent.FLAG_IMMUTABLE);
            Notification n=new Notification.Builder(this,"display").setContentTitle("正在共享屏幕")
                .setSmallIcon(R.drawable.tile).setContentText("点按停止投屏").setContentIntent(stop)
                .setOngoing(true).addAction(new Notification.Action.Builder(null,"停止",stop).build()).build();
            startForeground(17,n,ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);
            Intent data=i.getParcelableExtra("consent");
            projection=getSystemService(MediaProjectionManager.class).getMediaProjection(Activity.RESULT_OK,data);
            projection.registerCallback(changes,main);
            displays=getSystemService(DisplayManager.class);
            density=getResources().getDisplayMetrics().densityDpi;physicalSize();
            if(Build.VERSION.SDK_INT<34)displays.registerDisplayListener(legacy,main);
            wifi=getApplicationContext().getSystemService(WifiManager.class);
            new Thread(()->transport(i),"CastScreen").start();
        }catch(Exception e){android.util.Log.e("CastScreen","Projection unavailable",e);finishCast();}
        return START_NOT_STICKY;
    }
    private void finishCast(){
        closing=true;stopSelf();
    }
    public void onDestroy(){
        closing=true;active=false;virtualHz=0;
        if(displays!=null&&Build.VERSION.SDK_INT<34)displays.unregisterDisplayListener(legacy);
        if(projection!=null){projection.unregisterCallback(changes);projection.stop();}
        Link.Session s=link;
        if(s!=null)new Thread(()->{
            try{synchronized(this){if(out!=null){out.writeByte(8);out.writeInt(0);out.flush();}}}catch(IOException ignored){}
            finally{try{s.close();}catch(IOException ignored){}}
        },"CastClose").start();
        super.onDestroy();
    }
    private void transport(Intent request){
        SharedPreferences prefs=getSharedPreferences("cast",MODE_PRIVATE);
        String pin=prefs.getString("pin",""),ip=prefs.getString("last","");
        if(!pin.equals(request.getStringExtra("pin"))||!ip.equals(request.getStringExtra("ip"))){finishCast();return;}
        sampler=new Thread(()->{
            while(!closing){
                radio();
                try{Thread.sleep(2000);}catch(InterruptedException stopped){return;}
            }
        },"CastSignal");
        sampler.setDaemon(true);sampler.start();
        long expires=0;
        int misses=0;
        Link.Peer peer=new Link.Peer(ip,"",pin);
        try{
            while(!closing&&pin.equals(prefs.getString("pin",""))){
                if(expires!=0){
                    if(SystemClock.elapsedRealtime()>=expires)break;
                    SystemClock.sleep(Math.min(4500,450L<<Math.min(4,misses++)));
                    if(closing)break;
                    String last=prefs.getString("last",ip);
                    if(misses%3==0){
                        try{
                            Link.Peer again=Link.discover(prefs.getString("manual",""),pin);
                            if(again!=null)peer=again;
                        }catch(Exception ignored){}
                    }else if(misses%3==1)peer=new Link.Peer(last,"",pin);
                }
                try(Link.Session session=new Link.Session(peer,request.getStringExtra("device"),prefs)){
                    if(closing)break;
                    wired=peer.cable();if(wired)rssi=tx=0;link=session;
                    String[] reply=session.request("DISPLAY",request.getStringExtra("nonce"));
                    if("STOP".equals(reply[0]))break;
                    if(reply.length!=2||!"STREAM".equals(reply[0])||!Main.valid(reply[1]))throw new IOException("Receiver busy");
                    options=reply[1].split(",");
                    out=new DataOutputStream(new BufferedOutputStream(session.socket.getOutputStream(),16384));
                    int cap=Integer.parseInt(options[2])*1000000;
                    policy=new RatePolicy(cap);budget=new RatePolicy.Pacer(cap);
                    session.socket.setSoTimeout(11000);
                    session.socket.setSendBufferSize(192*1024);
                    Thread watch=new Thread(()->{
                        try{
                            while(!closing&&link==session){
                                String message=session.read();
                                if("STOP".equals(message)){if(link==session)finishCast();break;}
                            }
                        }catch(IOException ignored){}finally{try{session.close();}catch(IOException ignored){}}
                    },"CastStop");watch.setDaemon(true);watch.start();
                    if(request.getBooleanExtra("captureSound",false)&&checkSelfPermission(android.Manifest.permission.RECORD_AUDIO)==PackageManager.PERMISSION_GRANTED){
                        new Thread(()->audio(session),"CastAudio").start();
                    }
                    long connected=SystemClock.elapsedRealtime();
                    try{
                        while(!closing&&!session.socket.isClosed())encode(dimensions);
                        if(!closing)throw new IOException("Link down");
                    }finally{
                        if(SystemClock.elapsedRealtime()-connected>4000){expires=0;misses=0;}
                    }
                }catch(IOException network){
                    if(closing)break;
                    if(expires==0)expires=SystemClock.elapsedRealtime()+60000;
                    if(display!=null)try{display.setSurface(null);}catch(RuntimeException ignored){}
                }finally{link=null;out=null;}
            }
        }catch(Exception e){
            if(!closing)android.util.Log.e("CastScreen","Stream ended",e);
        }finally{
            closing=true;sampler.interrupt();if(display!=null)display.release();finishCast();
        }
    }
    private void send(int kind,byte[] payload)throws IOException{send(kind,payload,payload.length);}
    private synchronized void send(int kind,byte[] payload,int length)throws IOException{
        if(closing)throw new EOFException();
        out.writeByte(kind);out.writeInt(length);out.write(payload,0,length);out.flush();
    }
    // Event times use the Android monotonic clock. The receiver needs only the relative offset.
    private static long videoTime(long pts){
        long now=System.nanoTime()/1000;
        return pts>now-2000000&&pts<=now+50000?pts:now;
    }
    private synchronized void timed(int kind,long micros,byte[] data,int length)throws IOException{
        if(closing)throw new EOFException();
        out.writeByte(kind);out.writeInt(length+8);out.writeLong(micros);out.write(data,0,length);out.flush();
    }
    private void audio(Link.Session owner){
        AudioRecord a=null;
        try{android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_AUDIO);}
        catch(SecurityException ignored){}
        try{
            AudioPlaybackCaptureConfiguration config=new AudioPlaybackCaptureConfiguration.Builder(projection)
                .addMatchingUsage(AudioAttributes.USAGE_MEDIA).addMatchingUsage(AudioAttributes.USAGE_GAME)
                .addMatchingUsage(AudioAttributes.USAGE_UNKNOWN).build();
            AudioFormat fmt=new AudioFormat.Builder().setSampleRate(48000).setChannelMask(AudioFormat.CHANNEL_IN_STEREO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build();
            a=new AudioRecord.Builder().setAudioFormat(fmt).setBufferSizeInBytes(Math.max(19200,
                AudioRecord.getMinBufferSize(48000,AudioFormat.CHANNEL_IN_STEREO,AudioFormat.ENCODING_PCM_16BIT)))
                .setAudioPlaybackCaptureConfig(config).build();
            a.startRecording();
            byte[] chunk=new byte[960]; // 5 ms, 48 kHz stereo PCM16
            AudioTimestamp stamp=new AudioTimestamp();
            long frames=0,origin=0,probeAt=0;
            while(!closing&&link==owner){
                int count=a.read(chunk,0,chunk.length);
                if(count<=0)break;
                long now=System.nanoTime()/1000;
                if(frames>=probeAt){
                    probeAt=frames+12000;
                    try{
                        if(a.getTimestamp(stamp,AudioTimestamp.TIMEBASE_MONOTONIC)==AudioRecord.SUCCESS){
                            long base=stamp.nanoTime/1000-stamp.framePosition*1000/48;
                            long sample=base+frames*1000/48;
                            if(sample<=now+5000&&sample>=now-250000)origin=base;
                        }
                    }catch(RuntimeException ignored){}
                }
                if(origin==0)origin=now-(frames+count/4)*1000/48;
                long pts=origin+frames*1000/48;
                frames+=count/4;
                synchronized(this){
                    if(link!=owner||out==null)break;
                    // Do not replay an old queue of PCM after a long blocked video write.
                    if(System.nanoTime()/1000-pts>90000){origin=0;probeAt=frames;continue;}
                    timed(10,pts,chunk,count);
                }
            }
        }catch(Exception ignored){}finally{if(a!=null)a.release();}
    }
    private void radio(){
        if(wired){tx=rssi=0;return;}
        try{
            WifiInfo wi=wifi.getConnectionInfo();
            rssi=wi.getRssi();tx=wi.getTxLinkSpeedMbps();
            if(rssi>=0||rssi<=-126){rssi=tx=0;}
        }catch(RuntimeException e){rssi=tx=0;}
    }
    private void encode(long size)throws Exception{
        int[] dims=FrameSize.fit((int)(size>>>32),(int)size,Integer.parseInt(options[0]));
        int w=dims[0],h=dims[1];
        int fps=guard.limit(Integer.parseInt(options[1]));
        try{android.os.Process.setThreadPriority(fps>=60?android.os.Process.THREAD_PRIORITY_MORE_FAVORABLE:android.os.Process.THREAD_PRIORITY_DEFAULT);}
        catch(SecurityException ignored){}
        Exception failure=null;
        // Do not add more encoder sessions when one hardware encoder is sufficient.
        for(int attempt:fps>60?new int[]{fps,60}:new int[]{fps}){
            for(int mode=0;mode<5;mode++){
                if(mode>=3&&options[5].equals("1"))break;
                int count=mode==2?4:mode==1||mode==4?2:1;
                if(options.length==9&&!"0".equals(options[8])&&count!=Integer.parseInt(options[8]))continue;
                boolean split=count>1;
                if(count==4&&(w%4!=0||h%4!=0||memory.lowMemory))continue;
                if(split&&Math.max(w,h)%4!=0)continue;
                int tw=split&&(w>h||count==4)?w/2:w,th=split&&(h>=w||count==4)?h/2:h;
                for(EncoderPlan plan:EncoderPlan.candidates(options[3],tw,th,attempt)){
                    if(plan.info.isHardwareAccelerated()!=(mode<3)||!plan.exact)continue;
                    if(count>plan.instances||count==4&&!plan.rateOK)continue;
                    if(!plan.info.isHardwareAccelerated()&&attempt>60)continue;
                    if(closing||size!=dimensions)return;
                    String key=plan.info.getName()+"/"+tw+"x"+th+"/"+attempt+"/"+count;
                    if(rejected.contains(key))continue;
                    try{
                        if(split)tiles(plan,size,attempt,w,h,tw,th,count);
                        else stream(open(plan,w,h,attempt,1),plan,size,attempt,w,h);
                        return;
                    }catch(RuntimeException bad){
                        failure=bad;
                        if(bad.getCause() instanceof IllegalArgumentException&&rejected.size()<48)rejected.add(key);
                        android.util.Log.w("CastScreen","Encoder rejected "+tw+"x"+th+" "+plan.info.getName()+" "+bad);
                    }
                }
            }
        }
        if(closing||size!=dimensions)return;
        send(6,new byte[]{1});closing=true;
        throw new IOException("No video encoder for requested dimensions",failure);
    }
    private MediaCodec open(EncoderPlan plan,int w,int h,int fps,int count){
        String mime=EncoderPlan.TYPES[plan.kind];
        MediaCodecInfo.VideoCapabilities caps=plan.info.getCapabilitiesForType(mime).getVideoCapabilities();
        int target=Math.min(policy.target()/count,caps.getBitrateRange().getUpper());
        for(int pass=0;;pass++){
            MediaCodec codec=null;
            try{
                codec=MediaCodec.createByCodecName(plan.info.getName());
                MediaFormat format=MediaFormat.createVideoFormat(mime,w,h);
                format.setInteger(MediaFormat.KEY_COLOR_FORMAT,MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface);
                format.setInteger(MediaFormat.KEY_BIT_RATE,caps.getBitrateRange().clamp(target));
                format.setInteger(MediaFormat.KEY_FRAME_RATE,fps);
                if(count==1){
                    format.setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER,fps);
                    if(pass==0)format.setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER,500000);
                }
                format.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL,2);
                if(pass==0){
                    format.setInteger(MediaFormat.KEY_MAX_B_FRAMES,0);
                    format.setInteger(MediaFormat.KEY_PRIORITY,0);
                    format.setInteger(MediaFormat.KEY_LATENCY,1);
                    if(plan.info.isHardwareAccelerated())format.setInteger(MediaFormat.KEY_OPERATING_RATE,fps);
                }
                codec.configure(format,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE);
                return codec;
            }catch(Exception bad){
                if(codec!=null)codec.release();
                if(pass!=0||(!plan.sizeOK&&!plan.info.isHardwareAccelerated()))throw new IllegalStateException(bad);
            }
        }
    }
    private void stream(MediaCodec codec,EncoderPlan plan,long size,int fps,int w,int h)throws Exception{
        int kind=plan.kind,target=policy.target();
        MediaCodecInfo.VideoCapabilities caps=plan.info.getCapabilitiesForType(EncoderPlan.TYPES[kind]).getVideoCapabilities();
        
        target=Math.min(target,caps.getBitrateRange().getUpper());
        Surface surface=null;
        try{
            surface=codec.createInputSurface();codec.start();
            bind(surface,w,h);
            send(1,new byte[]{(byte)kind,(byte)(plan.info.isHardwareAccelerated()?1:0),(byte)fps});
            VideoBuffer unit=VideoBuffer.group(1,false)[0];
            int frames=0;boolean received=false;
            MediaCodec.BufferInfo info=new MediaCodec.BufferInfo();
            long start=SystemClock.elapsedRealtime(),blocked=0,peak=0,paced=0,bytes=0;
            boolean fixed=false;
            while(!closing&&size==dimensions){
                int index=codec.dequeueOutputBuffer(info,50000);
                if(index>=0){
                    try{
                        ByteBuffer b=codec.getOutputBuffer(index);
                        if(info.size>0)unit.read(b,info.size);
                    }finally{codec.releaseOutputBuffer(index,false);}
                    if(info.size<=0)continue;
                    long ns=System.nanoTime(),delay=budget.reserve(ns,unit.size);
                    if(delay>0)LockSupport.parkNanos(delay);
                    long begin=System.nanoTime();paced+=begin-ns;
                    if((info.flags&MediaCodec.BUFFER_FLAG_CODEC_CONFIG)==0){frames++;received=true;}
                    if((info.flags&MediaCodec.BUFFER_FLAG_CODEC_CONFIG)!=0)send(2,unit.bytes,unit.size);
                    else timed(9,videoTime(info.presentationTimeUs),unit.bytes,unit.size);
                    long spent=System.nanoTime()-begin;blocked+=spent;peak=Math.max(peak,spent);bytes+=unit.size;
                }
                long now=SystemClock.elapsedRealtime();
                if(!received&&now-start>2500)throw new IllegalStateException("No frames");
                if(now-start>=1000&&received){
                    if(adjustLoad())return;
                    long actual=bytes*8000/(now-start);
                    int next=policy.update(rssi,tx,blocked/1000000,peak/1000000,paced/1000000,actual);
                    next=Math.min(next,caps.getBitrateRange().getUpper());
                    if(!fixed&&next!=target){
                        Bundle cmd=new Bundle();cmd.putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE,next);
                        try{codec.setParameters(cmd);target=next;}catch(RuntimeException ex){fixed=true;}
                    }
                    send(5,(target/100000+" "+actual/100000+" "+rssi+" "+(fixed?1:0)+" "+Math.round(frames*1000f/(now-start))).getBytes(java.nio.charset.StandardCharsets.US_ASCII));
                    frames=0;start=now;blocked=peak=paced=bytes=0;
                }
            }
        }finally{
            if(display!=null)try{display.setSurface(null);}catch(RuntimeException ignored){}
            if(surface!=null)surface.release();
            codec.release();
        }
    }
    private void bind(Surface surface,int w,int h)throws IOException{
            if(display==null){
                display=projection.createVirtualDisplay("MashiroCast",w,h,density,DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,surface,null,main);
                if(display==null)throw new IOException("No virtual display");
            }else{
                display.resize(w,h,density);display.setSurface(surface);
            }
            if(display.getDisplay()!=null)virtualHz=Math.round(display.getDisplay().getRefreshRate());
    }
    // N-1 lengths, followed by N compressed access units. No aggregate video copy.
    private synchronized void writeGroup(int kind,VideoBuffer[] group,int length,long pts)throws IOException{
        if(closing)throw new EOFException();
        out.writeByte(kind);out.writeInt(kind==9?length+8:length);
        if(kind==9)out.writeLong(videoTime(pts));
        for(int i=0;i<group.length-1;i++)out.writeInt(group[i].size);
        for(VideoBuffer unit:group){out.write(unit.bytes,0,unit.size);unit.size=0;}
        out.flush();
    }
    private void tiles(EncoderPlan plan,long size,int fps,int w,int h,int tw,int th,int count)throws IOException{
        MediaCodec[] enc=new MediaCodec[count];
        Surface[] sinks=new Surface[count];
        try(SplitSurface gpu=new SplitSurface()){
            for(int i=0;i<count;i++){
                enc[i]=open(plan,tw,th,fps,count);
                sinks[i]=enc[i].createInputSurface();enc[i].start();
            }
            bind(gpu.open(w,h,fps,sinks),w,h);
            send(1,new byte[]{(byte)plan.kind,(byte)(plan.info.isHardwareAccelerated()?1:0),(byte)fps,(byte)(count==4?3:h>=w?1:2)});
            int max=plan.info.getCapabilitiesForType(EncoderPlan.TYPES[plan.kind]).getVideoCapabilities().getBitrateRange().getUpper();
            int target=Math.min(max,policy.target()/count);
            MediaCodec.BufferInfo info=new MediaCodec.BufferInfo();
            VideoBuffer[] data=VideoBuffer.group(count,false),csd=VideoBuffer.group(count,true);
            long[] pts=new long[count];
            long start=SystemClock.elapsedRealtime(),blocked=0,peak=0,paced=0,bytes=0,partial=0;
            int frames=0;boolean received=false,fixed=false;
            while(!closing&&size==dimensions){
                if(gpu.error!=null)throw gpu.error;
                for(int i=0;i<count;i++){
                    if(data[i].size>0)continue;
                    int index=enc[i].dequeueOutputBuffer(info,i!=0&&data[0].size==0?0:12000);
                    if(index<0)continue;
                    try{
                        if(info.size<=0)continue;
                        ByteBuffer packet=enc[i].getOutputBuffer(index);
                        if((info.flags&MediaCodec.BUFFER_FLAG_CODEC_CONFIG)!=0)csd[i].read(packet,info.size);
                        else{data[i].read(packet,info.size);pts[i]=info.presentationTimeUs;}
                    }finally{enc[i].releaseOutputBuffer(index,false);}
                }
                int videoLength=VideoBuffer.length(data);
                if(videoLength>0){
                    for(int i=1;i<count;i++)if(pts[i]!=pts[0])throw new IllegalStateException("Tile timestamp mismatch");
                    int configLength=VideoBuffer.length(csd);
                    long ns=System.nanoTime(),delay=budget.reserve(ns,videoLength+configLength);
                    if(delay>0)LockSupport.parkNanos(delay);
                    long begin=System.nanoTime();paced+=begin-ns;
                    if(configLength!=0)writeGroup(2,csd,configLength,0);
                    writeGroup(9,data,videoLength,pts[0]);
                    long spent=System.nanoTime()-begin;blocked+=spent;peak=Math.max(peak,spent);
                    bytes+=videoLength+configLength;frames++;received=true;partial=0;
                }
                long now=SystemClock.elapsedRealtime();
                for(VideoBuffer v:data)if(v.size>0){
                    if(partial==0)partial=now;
                    if(now-partial>1200)throw new IllegalStateException("Missing tile");
                }
                if(!received&&now-start>3000)throw new IllegalStateException("No paired frames");
                if(now-start>=1000&&received){
                    if(adjustLoad())return;
                    long actual=bytes*8000/(now-start);
                    int next=Math.min(max,policy.update(rssi,tx,blocked/1000000,peak/1000000,paced/1000000,actual)/count);
                    if(!fixed&&next!=target){
                        Bundle cmd=new Bundle();cmd.putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE,next);
                        try{for(MediaCodec c:enc)c.setParameters(cmd);target=next;}catch(RuntimeException ex){fixed=true;}
                    }
                    send(5,(target*count/100000+" "+actual/100000+" "+rssi+" "+(fixed?1:0)+" "+Math.round(frames*1000f/(now-start))).getBytes(java.nio.charset.StandardCharsets.US_ASCII));
                    frames=0;start=now;blocked=peak=paced=bytes=0;
                }
            }
        }finally{
            if(display!=null)try{display.setSurface(null);}catch(RuntimeException ignored){}
            for(MediaCodec c:enc)if(c!=null)c.release();
            for(Surface s:sinks)if(s!=null)s.release();
        }
    }
}
