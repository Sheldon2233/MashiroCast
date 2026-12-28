using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.Threading;
using P=System.IntPtr;

// Separate x64 process, using the exact FFmpeg 63 / avutil 61 and SDL3 DLLs supplied with the desktop package.
[assembly:System.Reflection.AssemblyProduct("MashiroCast")]
[assembly:System.Reflection.AssemblyTitle("MashiroCast Viewer")]
[assembly:System.Reflection.AssemblyVersion("0.31.1.0")]
[assembly:System.Reflection.AssemblyFileVersion("0.31.1.0")]
class Viewer {
    const string AV="avcodec-63.dll", U="avutil-61.dll", S="SDL3.dll";
    [DllImport("VideoDevice.dll")] static extern int mc_rtx_open(P graphics);
    [DllImport("VideoDevice.dll")] static extern int mc_rtx_next(P graphics);
    [DllImport("VideoDevice.dll")] static extern int mc_rtx_arch();
    [DllImport("VideoDevice.dll")] static extern int mc_rtx_error();
    [DllImport("VideoDevice.dll")] static extern uint mc_rtx_calls();
    [DllImport("VideoDevice.dll")] static extern void mc_rtx_close();
    static int gpuState=int.MinValue;
    static P Graphics(){
        return SDL_GetPointerProperty(SDL_GetRendererProperties(renderer),"SDL.renderer.d3d11.device",P.Zero);
    }
    static void DriverState(int value){
        uint n=mc_rtx_calls();
        if(value!=gpuState||n==8||n==30||n==300){
            Console.WriteLine("MC_RTX state="+value+" arch="+mc_rtx_arch()+" code="+mc_rtx_error()+" calls="+n);
            gpuState=value;
        }
        if(value<0)throw new IOException("RTX 30 series or newer required on the presentation device");
    }
#if TIMING
    // Shared QPC timebase, only in the local regression harness.
    static long arrivedAt,takenAt,readyAt,drawAt,beforePresent;
#endif
    static void Present(bool picture){
#if TIMING
        beforePresent=NowUs();
#endif
        if(SDL_RenderPresent(renderer)!=0){
            if(picture)presented++;
#if TIMING
            long tick=System.Diagnostics.Stopwatch.GetTimestamp();
            long presentedAt=NowUs();
#endif
            DriverState(mc_rtx_next(Graphics()));
#if TIMING
            if(picture)Console.WriteLine("TRACE "+tick+" "+frameTime+" "+arrivedAt+" "+takenAt+" "+readyAt+" "+drawAt+" "+beforePresent+" "+presentedAt+" "+NowUs());
#endif
        }
    }
    [DllImport("VideoDevice.dll")] static extern void attach(P context,P device);
    [DllImport("VideoDevice.dll")] static extern int is_d3d11(P frame);
    [DllImport("VideoDevice.dll")] static extern int is_nv12(P frame);
    [DllImport("VideoDevice.dll")] static extern int limit_queue(P graphics);
    [DllImport("VideoDevice.dll")] static extern uint video_color(P frame);
    [DllImport("VideoDevice.dll")] static extern P packet_storage(P packet,int length);
    [DllImport("VideoDevice.dll")] static extern int share_device(P reference,P graphics);
    [DllImport("VideoDevice.dll")] static extern int blit_nv12(P frame,P texture);
    [DllImport(S)] static extern byte SDL_SetHint(string name,string value);
    [DllImport(S)] static extern uint SDL_GetRendererProperties(P renderer);
    [DllImport(S)] static extern uint SDL_GetTextureProperties(P texture);
    [DllImport(S)] static extern P SDL_GetPointerProperty(uint props,string name,P fallback);
    [DllImport(U)] static extern P av_hwdevice_ctx_alloc(int type);
    [DllImport(U)] static extern int av_hwdevice_ctx_init(P device);
    [DllImport(U)] static extern void av_buffer_unref(ref P device);
    [DllImport(U)] static extern int av_hwdevice_find_type_by_name(string name);
    [DllImport(U)] static extern int av_hwdevice_ctx_create(out P device,int type,P name,P opts,int flags);
    [DllImport(U)] static extern int av_hwframe_transfer_data(P dst,P src,int flags);
    [DllImport(S)] static extern byte SDL_UpdateNVTexture(P tex,P rect,P y,int pitch,P uv,int uvpitch);
    [DllImport(AV)] static extern P avcodec_find_decoder_by_name(string name);
    [DllImport(AV)] static extern P avcodec_alloc_context3(P codec);
    [DllImport(AV)] static extern void avcodec_flush_buffers(P ctx);
    [DllImport(AV)] static extern int avcodec_open2(P ctx,P codec,P options);
    [DllImport(AV)] static extern void avcodec_free_context(ref P ctx);
    [DllImport(AV)] static extern P av_packet_alloc();
    [DllImport(AV)] static extern int av_new_packet(P pkt,int size);
    [DllImport(AV)] static extern void av_packet_unref(P pkt);
    [DllImport(AV)] static extern int avcodec_send_packet(P ctx,P pkt);
    [DllImport(AV)] static extern int avcodec_receive_frame(P ctx,P frame);
    [DllImport(U)] static extern P av_frame_alloc();
    [DllImport(U)] static extern void av_frame_unref(P frame);
    [DllImport(U)] static extern int av_buffer_is_writable(P buffer);
    [DllImport(U)] static extern int av_opt_set(P ctx,string name,string value,int flags);
    [DllImport(S)] static extern byte SDL_Init(uint flags);
    [DllImport(S)] static extern byte SDL_CreateWindowAndRenderer(string title,int w,int h,ulong flags,out P window,out P renderer);
    [DllImport(S)] static extern byte SDL_SetWindowBordered(P window,byte on);
    [DllImport(S)] static extern byte SDL_SetWindowFullscreen(P window,byte on);
    [DllImport(S)] static extern byte SDL_SetWindowAlwaysOnTop(P window,byte on);
    [DllImport(S)] static extern byte SDL_SetWindowSize(P window,int w,int h);
    [DllImport(S)] static extern byte SDL_SetWindowPosition(P window,int x,int y);
    [DllImport(S)] static extern byte SDL_GetRenderOutputSize(P renderer,out int w,out int h);
    [DllImport(S)] static extern P SDL_CreateTexture(P renderer,uint format,int access,int w,int h);
    [DllImport(S)] static extern uint SDL_CreateProperties();
    [DllImport(S)] static extern void SDL_DestroyProperties(uint properties);
    [DllImport(S)] static extern byte SDL_SetNumberProperty(uint properties,string name,long number);
    [DllImport(S)] static extern P SDL_CreateTextureWithProperties(P renderer,uint properties);
    static P ScreenTexture(uint fmt,int access,int w,int h,uint color){
        uint props=SDL_CreateProperties();
        if(props!=0)try{
            if(SDL_SetNumberProperty(props,"SDL.texture.create.format",fmt)!=0 &&
               SDL_SetNumberProperty(props,"SDL.texture.create.access",access)!=0 &&
               SDL_SetNumberProperty(props,"SDL.texture.create.width",w)!=0 &&
               SDL_SetNumberProperty(props,"SDL.texture.create.height",h)!=0 &&
               SDL_SetNumberProperty(props,"SDL.texture.create.colorspace",color)!=0){
                var texture=SDL_CreateTextureWithProperties(renderer,props);
                if(texture!=P.Zero)return texture;
            }
        }finally{SDL_DestroyProperties(props);}
        return SDL_CreateTexture(renderer,fmt,access,w,h);
    }
    [DllImport(S)] static extern void SDL_DestroyTexture(P tex);
    [DllImport(S)] static extern byte SDL_UpdateYUVTexture(P tex,P rect,P y,int py,P u,int pu,P v,int pv);
    [DllImport(S)] static extern byte SDL_SetRenderDrawColor(P r,byte red,byte green,byte blue,byte alpha);
    [DllImport(S)] static extern byte SDL_RenderClear(P r);
    [DllImport(S)] static extern byte SDL_RenderTexture(P r,P tex,ref Rect source,ref Rect dest);
    [DllImport(S)] static extern ushort SDL_GetModState();
    [DllImport(S)] static extern byte SDL_GetWindowSize(P window,out int w,out int h);
    [DllImport(S)] static extern ulong SDL_GetWindowFlags(P window);
    [DllImport("VideoDevice.dll")] static extern void mc_visible(int w,int h,int sw,int sh,out int cw,out int ch);
    [DllImport("VideoDevice.dll")] static extern void mc_layout(ref View state,int w,int h,int cw,int ch,int mode,
        float factor,float px,float py,out Rect dest);
    [StructLayout(LayoutKind.Sequential)] struct View {public float zoom,cx,cy;}
    // SDL3 wheel layout. Coordinates are logical window units, not renderer pixels.
    [StructLayout(LayoutKind.Explicit)] struct Wheel {
        [FieldOffset(28)] public float step;
        [FieldOffset(32)] public int flipped;
        [FieldOffset(36)] public float x;
        [FieldOffset(40)] public float y;
    }
    [StructLayout(LayoutKind.Sequential)] struct Cadence {
        public long pts,due,lastNow,floor,jitter;
        public int fps,audio;
    }
    [DllImport("VideoDevice.dll")] static extern long mc_schedule(ref Cadence pacing,long pts,long now,long target,int fps,int audio);
    [DllImport(S)] static extern void SDL_DelayPrecise(ulong ns);
    static Cadence pacing;
    static int frameRate;
    static View view;
    static int contentW,contentH,sourceW,sourceH;
    static void ViewAction(int mode,float factor=1,float x=0,float y=0){
        if(vw==0||vh==0)return;
        int w,h,lw,lh;Rect dest;
        if(SDL_GetRenderOutputSize(renderer,out w,out h)==0||w<1||h<1||
           SDL_GetWindowSize(window,out lw,out lh)==0||lw<1||lh<1)return;
        mc_layout(ref view,w,h,contentW,contentH,mode,factor,x*w/lw,y*h/lh,out dest);
        dirty=true;
    }
    static void WheelZoom(P ev){
        var a=(Wheel)Marshal.PtrToStructure(ev,typeof(Wheel));
        if(a.step==0||float.IsNaN(a.step))return;
        float d=Math.Max(-12,Math.Min(12,a.flipped==1?-a.step:a.step));
        ViewAction(3,(float)Math.Pow(1.12,d),a.x,a.y);
    }
    [DllImport(S)] static extern byte SDL_RenderPresent(P r);
    [DllImport(S)] static extern byte SDL_PollEvent(P evt);
    [DllImport(S)] static extern P SDL_GetKeyboardState(P keys);
    [DllImport(S)] static extern P SDL_GetError();
    [DllImport(S)] static extern void SDL_Quit();
    [DllImport(S)] static extern P SDL_OpenAudioDeviceStream(uint id,ref Spec spec,P cb,P userdata);
    [DllImport(S)] static extern void SDL_DelayNS(ulong ns);
    [DllImport(S)] static extern uint SDL_GetAudioStreamDevice(P audio);
    [DllImport(S)] static extern byte SDL_GetAudioDeviceFormat(uint device,out Spec spec,out int frames);
    [DllImport(S)] static extern byte SDL_ResumeAudioStreamDevice(P audio);
    [DllImport(S)] static extern byte SDL_PauseAudioStreamDevice(P audio);
    [DllImport(S)] static extern byte SDL_SetAudioStreamFrequencyRatio(P stream,float ratio);
    [DllImport(S)] static extern int SDL_GetAudioStreamQueued(P audio);
    [DllImport(S)] static extern byte SDL_PutAudioStreamData(P audio,byte[] data,int len);
    [DllImport(S)] static extern byte SDL_ClearAudioStream(P audio);
    [DllImport("user32")] static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] struct Spec {public int format,channels,rate;}
    [StructLayout(LayoutKind.Sequential)] struct Rect {public float x,y,w,h;}
    static P window,renderer,audio;
    static readonly AudioSync sync=new AudioSync();
    static readonly CaptureClock capture=new CaptureClock();
    static int expired,expiredSound,expiredPeak,ageCount,unclocked,lateInput;
    static long ageMax,ageSum;
    static long frameTime;
    static float audioRate=1;
    static int blocks,refills,clears,deviceUs=10000,lockedFrames;
    static long phaseSum,phaseMax,primeUntil,primeLimit;
    static bool expectSound,discarded;
    static volatile bool clockStarted;
    static bool playing,closing,audioReady,reportedAudio;
    static readonly object soundGate=new object();
    static long NowUs(){
        long t=System.Diagnostics.Stopwatch.GetTimestamp(),f=System.Diagnostics.Stopwatch.Frequency;
        return t/f*1000000+(t%f)*1000000/f;
    }
    static long Stamp(byte[] bytes){return System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt64(bytes,0));}
    static int vw,vh,presented,reportTime;
    [DllImport(U)] static extern int av_dict_set(ref P dict,string key,string value,int flags);
    [DllImport(U)] static extern void av_dict_free(ref P dict);
    [DllImport(U)] static extern void av_frame_free(ref P f);
    [DllImport(AV)] static extern void av_packet_free(ref P p);
    static bool full,borderless,dirty,fresh;
    static int split;
    static readonly Decoder[] decoders=new Decoder[4];
    static readonly Lane[] lanes=new Lane[4];
    static readonly int[] offsets=new int[4],lengths=new int[4];
    static int tileCount;
    static string Hardware(){
        if(tileCount==0)return "-";
        string device=decoders[0].Device;
        for(int i=1;i<tileCount;i++)if(device!=decoders[i].Device)return "Mixed";
        return device;
    }
    // A slot is owned by exactly one of input, queue, renderer or free-list.
    sealed class Unit {
        public int Kind,Length,Generation;
        public byte[] Data=new byte[4096];
        public long Arrived;
        public int Reserved;
        public void Ensure(int length){
            if(length>524288){
                int need=1;
                while(need<length)need*=2;
                lock(memoryGate){
                    while(bytesHeld+need>33554432)Monitor.Wait(memoryGate);
                    Reserved=need;bytesHeld+=need;
                }
            }
            if(length<=Data.Length)return;
            int cap=Data.Length;
            while(cap<length)cap*=2;
            Data=new byte[cap];
        }
    }
    static readonly object memoryGate=new object();
    static int bytesHeld;
    static void Recycle(Unit unit){
        if(unit.Reserved>0){
            unit.Data=new byte[4096];
            lock(memoryGate){bytesHeld-=unit.Reserved;unit.Reserved=0;Monitor.Pulse(memoryGate);}
        }
        free.Add(unit);
    }
    static readonly BlockingCollection<Unit> queue=new BlockingCollection<Unit>(15);
    static readonly BlockingCollection<Unit> free=new BlockingCollection<Unit>(15);
    static int videoBacklog,formatGeneration,currentGeneration;
    static long staleUs,lateUs;
    static void Check(byte ok){if(ok==0)throw new IOException(Marshal.PtrToStringAnsi(SDL_GetError()));}
    static void Input(){
        try{
            using(var input=new BinaryReader(Console.OpenStandardInput())){
                while(true){
                    int kind=input.ReadByte();
                    int length=System.Net.IPAddress.NetworkToHostOrder(input.ReadInt32());
                    if(kind<1||(kind>4&&kind!=9&&kind!=10&&kind!=12)||length<1||length>16777216||kind>=9&&length<=8)break;
                    if(kind==12&&length!=16)break;
                    // Every format starts at a new keyframe. Only obsolete
                    // video work is dropped; the PCM clock is session-wide.
                    if(kind==1)Interlocked.Increment(ref formatGeneration);
                    var unit=free.Take();
                    unit.Generation=Volatile.Read(ref formatGeneration);
                    unit.Kind=kind;unit.Length=length;unit.Ensure(length);
                    int offset=0;
                    while(offset<length){
                        int n=input.Read(unit.Data,offset,length-offset);
                        if(n<=0)throw new EndOfStreamException();
                        offset+=n;
                    }
                    unit.Arrived=NowUs();
                    if(kind==12){
                        long shift=Stamp(unit.Data),rtt=System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt64(unit.Data,8));
                        lock(capture)capture.Set(shift,rtt,unit.Arrived);
                        Recycle(unit);continue;
                    }
                    // Keep even legacy inline PCM moving during video playout waits.
                    if(kind==4||kind==10){
                        Play(unit.Data,length,kind==10);Recycle(unit);continue;
                    }
                    if(kind==9)lock(sync)sync.Picture(Stamp(unit.Data),unit.Arrived);
                    if(kind==3||kind==9)Interlocked.Increment(ref videoBacklog);
                    queue.Add(unit);
                }
            }
        }catch(IOException){}finally{queue.CompleteAdding();}
    }
    sealed class Decoder : IDisposable {
        public P texture;
        public int width,height;
        P ctx,frame=av_frame_alloc(),staging=av_frame_alloc(),packet=av_packet_alloc();
        bool av1,hw,wasNv12,shared,softwareAV1;
        int failures;
        public byte[] header;
        uint color;
        public string Device {get{return !hw?"CPU":shared?"NVIDIA-GPU":"NVIDIA-D3D11";}}
        public void Dispose(){
            if(ctx!=P.Zero)avcodec_free_context(ref ctx);
            av_frame_free(ref frame);av_frame_free(ref staging);av_packet_free(ref packet);
            if(texture!=P.Zero)SDL_DestroyTexture(texture);
        }
        public readonly byte codecKind;
        public void Restart(){
            // New SPS/PPS after rotation reconfigures the FFmpeg frame pool.
            // Keep the D3D11 device, worker, packets and renderer alive.
            avcodec_flush_buffers(ctx);av_frame_unref(frame);av_frame_unref(staging);
            header=null;failures=0;
        }
        public Decoder(byte[] id){
            codecKind=id[0];
            av1=id[0]==3;
            string name=id[0]==1?"h264":id[0]==2?"hevc":"av1";
            var codec=avcodec_find_decoder_by_name(name);
            if(codec==P.Zero)throw new IOException(name);
            ctx=avcodec_alloc_context3(codec);
            av_opt_set(ctx,"threads","4",0);av_opt_set(ctx,"thread_type","slice",0);av_opt_set(ctx,"flags","+low_delay",0);

            P device;
            {
                int type=av_hwdevice_find_type_by_name("d3d11va");
                var graphics=SDL_GetPointerProperty(SDL_GetRendererProperties(renderer),"SDL.renderer.d3d11.device",P.Zero);
                if(graphics!=P.Zero){
                    var reference=av_hwdevice_ctx_alloc(type);
                    if(reference!=P.Zero){
                        int vendor=share_device(reference,graphics);
                        if(vendor!=0&&av_hwdevice_ctx_init(reference)==0){
                            attach(ctx,reference);shared=true;
                        }else av_buffer_unref(ref reference);
                    }
                }
                P options=P.Zero;
                if(!shared)
                try{
                    if(av_dict_set(ref options,"vendor_id","0x10de",0)==0 &&
                       av_hwdevice_ctx_create(out device,type,P.Zero,options,0)==0){
                        attach(ctx,device);
                    }
                }finally{av_dict_free(ref options);}
            }
            if(avcodec_open2(ctx,codec,P.Zero)<0){
                if(av1){UseDav1d();return;}
                shared=false;
                avcodec_free_context(ref ctx);
                ctx=avcodec_alloc_context3(codec);
                if(avcodec_open2(ctx,codec,P.Zero)<0)throw new IOException("decoder");
            }
        }
        void UseDav1d(){
            avcodec_free_context(ref ctx);
            softwareAV1=true;shared=hw=false;
            var decoder=avcodec_find_decoder_by_name("libdav1d");
            if(decoder==P.Zero)throw new IOException("AV1 decoder unavailable");
            ctx=avcodec_alloc_context3(decoder);
            av_opt_set(ctx,"threads","4",0);av_opt_set(ctx,"max_frame_delay","1",1);
            if(avcodec_open2(ctx,decoder,P.Zero)<0)throw new IOException("dav1d");
        }
        public bool Decode(byte[] data,int offset,int size){
            // Android AV1 csd-0 starts with the four-byte configuration record, not an OBU.
            int skip=av1&&header!=null&&header.Length>=4&&header[0]==0x81?4:0;
            int pre=header==null?0:header.Length-skip;
            int length=size+pre;
            // Retain at most 512 KiB per lane. FFmpeg may hold the previous
            // packet past avcodec_send_packet, so never overwrite shared data.
            var buffer=Marshal.ReadIntPtr(packet);
            P src=buffer!=P.Zero && av_buffer_is_writable(buffer)!=0?packet_storage(packet,length):P.Zero;
            if(src==P.Zero){
                av_packet_unref(packet);
                int capacity=length>524288?length:65536;
                while(capacity<length)capacity*=2;
                if(av_new_packet(packet,capacity)<0)throw new OutOfMemoryException();
                src=packet_storage(packet,length);
                if(src==P.Zero)throw new IOException("Invalid compressed packet buffer");
            }
            if(pre!=0)Marshal.Copy(header,skip,src,pre);
            header=null;
            Marshal.Copy(data,offset,P.Add(src,pre),size);
            int rc=avcodec_send_packet(ctx,packet);
            if(rc<0&&av1&&!softwareAV1){
                UseDav1d();
                rc=avcodec_send_packet(ctx,packet);
            }
            if(length>524288)av_packet_unref(packet);
            if(rc<0){if(++failures>18)throw new IOException("Invalid stream");return false;}failures=0;
            if(avcodec_receive_frame(ctx,frame)==0){
                // AVFrame x64 layout: data[8], linesize[8], extended_data, width, height, nb_samples, format.
                hw=is_d3d11(frame)!=0;
                if(hw&&!shared&&av_hwframe_transfer_data(staging,frame,0)<0)throw new IOException("D3D11 frame transfer");
                return true;
            }
            return false;
        }
        public void Upload(){
                uint matrix=video_color(frame);
                if(hw&&shared){
                    int x=Marshal.ReadInt32(frame,104),y=Marshal.ReadInt32(frame,108);
                    if(x<1||y<1||x>16384||y>16384)throw new IOException("Invalid NV12 dimensions");
                    if(width!=x||height!=y||!wasNv12||color!=matrix){
                        if(texture!=P.Zero)SDL_DestroyTexture(texture);
                        texture=ScreenTexture(0x3231564eu,0,x,y,matrix);color=matrix;
                        wasNv12=true;width=x;height=y;
                    }
                    if(texture!=P.Zero&&blit_nv12(frame,SDL_GetPointerProperty(SDL_GetTextureProperties(texture),"SDL.texture.d3d11.texture",P.Zero))!=0){
                        av_frame_unref(frame);
                        return;
                    }
                    shared=false;width=0;
                    if(av_hwframe_transfer_data(staging,frame,0)<0)throw new IOException("Texture fallback");
                }
                P pic=hw?staging:frame;
                bool nv12=is_nv12(pic)!=0;
                int w=Marshal.ReadInt32(pic,104),h=Marshal.ReadInt32(pic,108),format=Marshal.ReadInt32(pic,116);
                if(w<=0||w>16384||h<=0||h>16384||(format!=0&&!nv12))throw new IOException("Unsupported output "+w+"x"+h+" format="+format);
                if(width!=w||height!=h||nv12!=wasNv12||color!=matrix){
                    wasNv12=nv12;
                    if(texture!=P.Zero)SDL_DestroyTexture(texture);
                    texture=ScreenTexture(nv12?0x3231564eu:0x56555949u,1,w,h,matrix);color=matrix;
                    if(texture==P.Zero)Check(0);
                    width=w;height=h;
                }
                if(nv12)Check(SDL_UpdateNVTexture(texture,P.Zero,Marshal.ReadIntPtr(pic,0),Marshal.ReadInt32(pic,64),
                    Marshal.ReadIntPtr(pic,8),Marshal.ReadInt32(pic,68)));
                else Check(SDL_UpdateYUVTexture(texture,P.Zero,Marshal.ReadIntPtr(pic,0),Marshal.ReadInt32(pic,64),
                    Marshal.ReadIntPtr(pic,8),Marshal.ReadInt32(pic,68),Marshal.ReadIntPtr(pic,16),Marshal.ReadInt32(pic,72)));
                if(hw)av_frame_unref(staging);
                av_frame_unref(frame);
        }
    }
    // A persistent second worker avoids thread-pool ramp-up stalls and per-frame tasks.
    sealed class Lane : IDisposable {
        readonly AutoResetEvent start=new AutoResetEvent(false),done=new AutoResetEvent(false);
        readonly Thread thread;
        readonly Decoder decoder;
        byte[] input;
        int offset,count;
        bool ok;
        Exception failed;
        public Lane(Decoder d){
            decoder=d;
            thread=new Thread(Work){IsBackground=true,Name="Video tile 2"};
            thread.Start();
        }
        void Work(){
            while(true){
                start.WaitOne();
                if(input==null)return;
                try{ok=decoder.Decode(input,offset,count);}
                catch(Exception ex){failed=ex;}
                finally{input=null;done.Set();}
            }
        }
        public void Begin(byte[] data,int off,int len){input=data;offset=off;count=len;start.Set();}
        public bool Finish(){
            if(!done.WaitOne(4000))throw new IOException("Secondary decoder stalled");
            if(failed!=null)throw new IOException("Secondary decoder",failed);
            return ok;
        }
        public void Dispose(){
            input=null;start.Set();thread.Join();start.Dispose();done.Dispose();
        }
    }
    static void Reset(byte[] id,int len){
        if(len<1||id[0]<1||id[0]>3)throw new IOException("Video codec");
        frameTime=0;
        sourceW=len>=8?(id[4]<<8)|id[5]:0;
        sourceH=len>=8?(id[6]<<8)|id[7]:0;
        int hz=len>=3?Math.Max(30,(int)id[2]):60;
        frameRate=hz;pacing=new Cadence();
        staleUs=2000000/hz;lateUs=1000000/hz;
        split=len>=4?id[3]:0;
        if(split>3)throw new IOException("Layout");
        int nextCount=split==0?1:split==3?4:2;
        if(tileCount==nextCount&&decoders[0].codecKind==id[0]&&id[0]!=3){
            for(int i=0;i<tileCount;i++)decoders[i].Restart();
            vw=vh=0;fresh=dirty=false;return;
        }
        for(int i=0;i<tileCount;i++){
            if(i!=0){lanes[i].Dispose();lanes[i]=null;}
            decoders[i].Dispose();decoders[i]=null;
        }
        tileCount=nextCount;
        for(int i=0;i<tileCount;i++){
            decoders[i]=new Decoder(id);
            if(i!=0)lanes[i]=new Lane(decoders[i]);
        }
        vw=vh=0;fresh=false;
    }
    static void Video(byte[] data,int size,bool config,int prefix=0){
        if(tileCount==0)throw new IOException("Missing video configuration");
        int offset=prefix+(tileCount-1)*4;
        if(size-offset<tileCount)throw new IOException("Missing units");
        for(int i=0;i<tileCount;i++){
            int length=i==tileCount-1?size-offset:System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data,prefix+4*i));
            if(length<1||length>size-offset)throw new IOException("Unit length");
            lengths[i]=length;offsets[i]=offset;
            if(config){
                decoders[i].header=new byte[length];
                Buffer.BlockCopy(data,offset,decoders[i].header,0,length);
            }
            offset+=length;
        }
        if(config)return;
        for(int i=1;i<tileCount;i++)lanes[i].Begin(data,offsets[i],lengths[i]);
        Decoder first=decoders[0];
        bool ready=first.Decode(data,offsets[0],lengths[0]);
        for(int i=1;i<tileCount;i++)if(ready!=lanes[i].Finish())throw new IOException("Asymmetric decoder output");
        if(!ready)return;
        for(int i=0;i<tileCount;i++){
            decoders[i].Upload();
            if(first.width!=decoders[i].width||first.height!=decoders[i].height)throw new IOException("Mismatched tiles");
        }
        int w=first.width*(split>=2?2:1),h=first.height*(split==1||split==3?2:1);
        if(vw!=w||vh!=h){
            vw=w;vh=h;
            mc_visible(w,h,sourceW,sourceH,out contentW,out contentH);
            view=new View();
            if(!full&&!borderless&&(SDL_GetWindowFlags(window)&0xc0UL)==0)Fit();
            Console.WriteLine("SIZE "+vw+"x"+vh);
        }
        frameTime=prefix==8?Stamp(data):0;
        discarded=false;fresh=dirty=true;
    }
    static void CoverDesktop(){
        var b=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        Check(SDL_SetWindowSize(window,b.Width,b.Height));
        Check(SDL_SetWindowPosition(window,b.X,b.Y));
    }
    static void Fit(){
        var area=System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
        double k=Math.Min(1,Math.Min(area.Width*.88/contentW,area.Height*.88/contentH));
        int w=(int)Math.Round(contentW*k),h=(int)Math.Round(contentH*k);
        SDL_SetWindowSize(window,w,h);SDL_SetWindowPosition(window,area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2);
    }
#if TESTVIEW
    [DllImport(S)] static extern P SDL_RenderReadPixels(P renderer,P rect);
    [DllImport(S)] static extern byte SDL_SaveBMP(P surface,string file);
    [DllImport(S)] static extern void SDL_DestroySurface(P surface);
    static int count,stable,prev,stamp;
#endif
    static void Draw(){
#if TIMING
        drawAt=NowUs();
#endif
        if(vw==0||vh==0||discarded)return;
        int w,h;Check(SDL_GetRenderOutputSize(renderer,out w,out h));if(w<=0||h<=0)return;
        Rect dest;
        mc_layout(ref view,w,h,contentW,contentH,0,1,0,0,out dest);
        Check(SDL_RenderClear(renderer));
        int cols=split>=2?2:1,rows=tileCount/cols;
        int tw=vw/cols,th=vh/rows;
        int ix=(vw-contentW)/2,iy=(vh-contentH)/2;
        for(int i=0;i<tileCount;i++){
            int x=i%cols*tw,y=i/cols*th;
            // Intersect each decoded texture with the active area. Round the
            // shared tile boundary once so all scales remain seam-free.
            int left=Math.Max(x,ix),top=Math.Max(y,iy);
            int right=Math.Min(x+tw,ix+contentW),bottom=Math.Min(y+th,iy+contentH);
            if(left>=right||top>=bottom)continue;
            var source=new Rect{x=left-x,y=top-y,w=right-left,h=bottom-top};
            float a=(float)Math.Round((left-ix)*dest.w/contentW),b=(float)Math.Round((top-iy)*dest.h/contentH);
            var area=new Rect{x=dest.x+a,y=dest.y+b,w=(float)Math.Round((right-ix)*dest.w/contentW)-a,
                h=(float)Math.Round((bottom-iy)*dest.h/contentH)-b};
            Check(SDL_RenderTexture(renderer,decoders[i].texture,ref source,ref area));
        }
#if TESTVIEW
        if(prev!=vw){prev=vw;stable=0;stamp=Environment.TickCount;}
        if(Environment.TickCount-stamp>1500&&++stable==1&&count<8){
            P pixels=SDL_RenderReadPixels(renderer,P.Zero);
            if(pixels!=P.Zero){
                string file="rotation-"+(++count)+".bmp";
                Check(SDL_SaveBMP(pixels,file));SDL_DestroySurface(pixels);
                Console.WriteLine("RENDER "+file+" "+w+"x"+h+" "+dest.x+","+dest.y+" "+dest.w+"x"+dest.h);
            }
        }
#endif
        if(fresh&&frameTime>0){
            // Check again after uploading the textures. Decode all references,
            // but do not hand a stale image to the compositor.
            long age;
            lock(capture)age=capture.Age(frameTime,NowUs());
            if(age>=CaptureClock.RenderBudgetUs){
                Expire(age);fresh=dirty=false;discarded=true;return;
            }
            if(age>=0){ageCount++;ageMax=Math.Max(ageMax,age);ageSum+=age;}else unclocked++;
            long wait;
            if(Due(frameTime,NowUs(),out wait)){
                lockedFrames++;phaseSum+=Math.Abs(wait);phaseMax=Math.Max(phaseMax,Math.Abs(wait));
            }
        }
        Present(fresh);
        fresh=false;dirty=false;
    }
    static void Expire(long age){
        expired++;
        expiredPeak=Math.Max(expiredPeak,(int)Math.Min(int.MaxValue,Math.Max(0,age/1000)));
    }
    // The sound pipe is independent of the renderer, texture creation and compressed frame backlog.
    [StructLayout(LayoutKind.Sequential)] struct Endpoint {
        public long Phase,Observed,Delay,SampleAt;
        public int Period,Gaps,Missing,Dropped,Recoveries,Overruns,Corrections,Queued,Scan,Exclusive;
    }
    [DllImport("AudioDevice.dll")] static extern P mc_pcm_worker();
    [DllImport("AudioDevice.dll")] static extern void mc_pcm_done(P handle);
    [DllImport("AudioDevice.dll")] static extern int mc_pcm_open(int margin,int offset);
    [DllImport("AudioDevice.dll")] static extern int mc_pcm_push(byte[] data,int frames,long pts,long age);
    [DllImport("AudioDevice.dll")] static extern int mc_pcm_gap_us();
    [DllImport("AudioDevice.dll")] static extern void mc_pcm_timing([Out] long[] values);
    static readonly long[] pcmTiming=new long[5];
    [DllImport("AudioDevice.dll")] static extern int mc_pcm_read(out Endpoint state);
    [DllImport("AudioDevice.dll")] static extern void mc_pcm_picture(long pts,long leadUs);
    [DllImport("AudioDevice.dll")] static extern void mc_pcm_close();
    static int extraMs,offsetMs;
    static bool triedEndpoint,openedEndpoint;
    static volatile bool nativeSound;
    static bool Due(long pts,long now,out long wait){
        if(nativeSound){
            Endpoint t;wait=0;
            if(mc_pcm_read(out t)==0||t.Observed==0||now-t.Observed>70000||pts<=0)return false;
            wait=pts+t.Phase+offsetMs*1000L-t.Scan-now;
            return wait>=-1500000&&wait<=95000;
        }
        lock(sync)return sync.Due(pts,now,out wait);
    }
    static bool OpenSound(){
        if(nativeSound||audio!=P.Zero)return true;
        if(!triedEndpoint&&!closing){
            triedEndpoint=true;
            try{
                int us=mc_pcm_open(extraMs,offsetMs);
                if(us>0){
                    nativeSound=openedEndpoint=true;
                    Endpoint initial;
                    if(mc_pcm_read(out initial)!=0)
                        Console.WriteLine("MC_OUTPUT "+(initial.Exclusive>0?"exclusive":"shared")+" period="+us);
                    Console.WriteLine("DEVICE "+us);
                    Console.WriteLine("AUDIO ready");return true;
                }
            }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
        }
        if(!audioReady||closing)return false;
        Spec spec=new Spec{format=0x8010,channels=2,rate=48000};
        audio=SDL_OpenAudioDeviceStream(0xffffffff,ref spec,P.Zero,P.Zero);
        if(audio==P.Zero){audioReady=false;Console.WriteLine("AUDIO unavailable");return false;}
        Spec actual;int frames;
        if(SDL_GetAudioDeviceFormat(SDL_GetAudioStreamDevice(audio),out actual,out frames)!=0&&frames>0&&actual.rate>0)
            deviceUs=(int)Math.Min(100000,frames*1000000L/actual.rate);
        Console.WriteLine("AUDIO ready");return true;
    }
    static void SoundInput(string handle){
        P worker=P.Zero;
        try{
            using(var pipe=new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In,handle))
            using(var reader=new BinaryReader(pipe)){
                // Opening the first WASAPI device may take hundreds of milliseconds.
                // Tell the sender to begin capture only after this stream is prepared.
                // Pay the large managed playout JIT before asking Android
                // to start AudioRecord. Do not send a dummy audio packet.
                var flags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
                foreach(var name in new[]{"Play","PlayBlock"}){
                    var method=typeof(Viewer).GetMethod(name,flags);
                    if(method!=null)System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
                lock(soundGate)if(!OpenSound())return;
                if(nativeSound)worker=mc_pcm_worker();
                var data=new byte[19208];
                while(true){
                    int length=System.Net.IPAddress.NetworkToHostOrder(reader.ReadInt32());
                    if(length<=8||length>data.Length||(length&3)!=0)return;
                    for(int offset=0;offset<length;){
                        int n=pipe.Read(data,offset,length-offset);
                        if(n<=0)return;
                        offset+=n;
                    }
                    Play(data,length,true);
                }
            }
        }catch(Exception e){Console.Error.WriteLine("Audio pipe: "+e.Message);Console.WriteLine("AUDIO inline");}
        finally{if(worker!=P.Zero)mc_pcm_done(worker);}
    }
    static void Play(byte[] data,int length,bool stamped){
        lock(soundGate){
            if(closing||!audioReady)return;
            PlayBlock(data,length,stamped);
        }
    }
    static void PlayBlock(byte[] data,int length,bool stamped){
        long pts=stamped?Stamp(data):0;
        if(stamped){length-=8;Buffer.BlockCopy(data,8,data,0,length);}
        if(length<=0||length>19200||(length%4)!=0)return;
        if(!OpenSound())return;
        if(nativeSound){
            long currentAge;
            lock(capture)currentAge=capture.Age(pts,NowUs());
            if(mc_pcm_push(data,length/4,pts,currentAge)!=0){
                blocks++;
                Endpoint status;
                if(mc_pcm_read(out status)!=0 && status.Observed!=0){
                    clockStarted=playing=true;
                    if(!reportedAudio){reportedAudio=true;Console.WriteLine("AUDIO playing");}
                }
                return;
            }
            // Endpoint removed or changed. Keep the capture socket alive.
            nativeSound=false;clockStarted=playing=false;
            lock(sync)sync.Reset();
            if(!OpenSound())return;
        }
        int source=length;
        int queued=Math.Max(0,SDL_GetAudioStreamQueued(audio));
        long now=NowUs();
        int remaining;
        lock(capture)remaining=capture.AudioRoom(pts,now,deviceUs);
        // An expired block cannot be made current by adding to the queue. Allow
        // slightly late leading samples to be removed on a stereo boundary.
        if(remaining==0){
            long age;
            lock(capture)age=capture.Age(pts,now);
            long trim=(age+deviceUs-CaptureClock.AudioBudgetUs)*48/1000;
            if(trim>=length/4){expiredSound++;return;}
            if(trim>0){
                length-=(int)trim*4;source=length;
                Buffer.BlockCopy(data,(int)trim*4,data,0,length);
                pts+=trim*1000/48;
            }
        }
        float ratio;
        lock(sync)ratio=sync.Ratio(pts,now,queued,playing,remaining,length);
        blocks++;
        // A transient error of a few milliseconds should never clear
        // the whole stream. Smooth it before reaching the final deadline.
        bool over=queued/192.0>remaining/1000.0+6;
        if((sync.Refill||over)&&playing&&SDL_PauseAudioStreamDevice(audio)!=0){playing=false;refills++;}
        if(sync.Flush||over){
            clears++;SDL_ClearAudioStream(audio);queued=0;
            lock(sync)sync.Discontinuity();
            // A short ramp avoids a hard step following a forced catch-up.
            int fade=Math.Min(length/4,96);
            for(int i=0;i<fade*2;i++){
                int v=(short)(data[2*i]|data[2*i+1]<<8)*(i/2+1)/fade;
                data[2*i]=(byte)v;data[2*i+1]=(byte)(v>>8);
            }
        }
        length=sync.FitPcm(data,length,queued,remaining);
        if(length==0)return;
        if(Math.Abs(audioRate-ratio)>.00025f&&SDL_SetAudioStreamFrequencyRatio(audio,ratio)!=0)audioRate=ratio;
        if(SDL_PutAudioStreamData(audio,data,length)==0)return;
        if(!playing&&queued+length>=Math.Min(sync.StartBytes,Math.Max(length,remaining*192/1000))){
            playing=SDL_ResumeAudioStreamDevice(audio)!=0;
            if(playing&&!reportedAudio){reportedAudio=true;Console.WriteLine("AUDIO playing");}
        }
        lock(sync)sync.Submitted(pts,NowUs(),queued,source,length,playing,deviceUs);
        if(playing)clockStarted=true;
    }
    // Do not sleep through window events or put pressure on the independent audio reader.
    static bool WaitForPicture(long arrived,out bool skip){
        if(frameTime<=0){skip=Volatile.Read(ref videoBacklog)>0&&NowUs()-arrived>staleUs;return false;}
        long now=NowUs(),wait;
        skip=false;
        long left;
        lock(capture)left=capture.Remaining(frameTime,now,arrived);
        if(left<=0){
            skip=true;Expire(CaptureClock.RenderBudgetUs-left);return false;
        }
        bool clock;
        clock=Due(frameTime,now,out wait);
        if(clock&&nativeSound&&frameTime!=pacing.pts)mc_pcm_picture(frameTime,wait);
        if(!clock&&expectSound&&!clockStarted){
            if(primeUntil==0){
                primeUntil=now+Math.Min(42000,sync.StartBytes*1000L/192+8000);
                primeLimit=now+86000;
            }
            // PCM can already be in the ring, waiting for a large mixer
            // reserve. Avoid showing an unsynchronized frame then freezing.
            // The first device clock immediately supersedes this deadline.
            if(nativeSound&&Volatile.Read(ref blocks)>0)primeUntil=primeLimit;
            wait=primeUntil-now;
        }
        // Only compute one cadence target per PTS, even if window
        // events or the audio device wake us more than once per frame.
        if(clock || !expectSound || clockStarted || now>=primeUntil)
            wait=mc_schedule(ref pacing,frameTime,now,now+wait,frameRate,clock?1:0)-now;
        wait=Math.Min(wait,left-1500);
        if(wait>0){
            if(wait>3000)SDL_DelayNS((ulong)Math.Min(5000,wait-1200)*1000);
            else SDL_DelayPrecise((ulong)wait*1000);
            return true;
        }
        if(Volatile.Read(ref videoBacklog)>0)
            skip=clock?wait< -lateUs:now-arrived>staleUs;
        return false;
    }
    [STAThread] static int Main(string[] args){
        try{
            SetProcessDPIAware();Check(SDL_Init(0x20));
            SDL_SetHint("SDL_AUDIO_DEVICE_SAMPLE_FRAMES","240");
            int margin=0,correction=0;
            if(args.Length>=5){int.TryParse(args[3],out margin);int.TryParse(args[4],out correction);}
            extraMs=margin;offsetMs=correction;sync.Configure(margin,correction);
            long shift,rtt;
            if(args.Length>=7&&long.TryParse(args[5],out shift)&&long.TryParse(args[6],out rtt))
                capture.Set(shift,rtt,NowUs());
            expectSound=args.Length>2&&args[2]!="silent";
            if(args.Length<3||expectSound){
                audioReady=SDL_Init(0x10)!=0;
                if(!audioReady)Console.WriteLine("AUDIO unavailable");
                if(args.Length>2)new Thread(()=>SoundInput(args[2])){
                    IsBackground=true,Name="Audio input",Priority=ThreadPriority.AboveNormal
                }.Start();
            }
            SDL_SetHint("SDL_RENDER_DRIVER","direct3d11");
            SDL_SetHint("SDL_RENDER_DIRECT3D_THREADSAFE","1");
            full=args.Length>0&&args[0]=="1";
            borderless=args.Length>0&&args[0]=="2";
            Check(SDL_CreateWindowAndRenderer("MashiroCast",720,540,borderless?0x30UL:0x20UL,out window,out renderer));
            var graphics=SDL_GetPointerProperty(SDL_GetRendererProperties(renderer),"SDL.renderer.d3d11.device",P.Zero);
            DriverState(mc_rtx_open(graphics));
            if(graphics!=P.Zero&&limit_queue(graphics)!=0)Console.WriteLine("DXGI queue=1");
            if(args.Length>1&&args[1]=="1")SDL_SetWindowAlwaysOnTop(window,1);
            if(full)Check(SDL_SetWindowFullscreen(window,1));
            else if(borderless)CoverDesktop();
            SDL_SetRenderDrawColor(renderer,0,0,0,255);SDL_RenderClear(renderer);Present(false);
            reportTime=Environment.TickCount;
            // Only compressed packets queue behind the currently decoded frame.
            // 15 x 512 KiB retained plus at most 32 MiB for oversize access units.
            for(int i=0;i<(expectSound?15:4);i++)free.Add(new Unit());
            Thread.CurrentThread.Priority=ThreadPriority.AboveNormal;
            new Thread(Input){IsBackground=true,Name="Video input"}.Start();
            Console.WriteLine("VIDEO ready");
            var ev=Marshal.AllocHGlobal(160);bool last=false;
            long pendingAt=0;
            while(pendingAt!=0||!queue.IsCompleted){
                while(SDL_PollEvent(ev)!=0){
                    int kind=Marshal.ReadInt32(ev);
                    if(kind==0x100||kind==0x210)return 0;
                    if(kind>=0x200&&kind<0x300)dirty=true;
                    if(kind==0x403&&(SDL_GetModState()&0xc0)!=0)WheelZoom(ev);
                    if(kind==0x300&&(Marshal.ReadInt16(ev,32)&0xc0)!=0){
                        int key=Marshal.ReadInt32(ev,28);
                        if(key=='0'||key==0x40000062)ViewAction(2);
                        if(key=='1'||key==0x40000059)ViewAction(1);
                    }
                }
                var keys=SDL_GetKeyboardState(P.Zero);
                bool esc=Marshal.ReadByte(keys,41)!=0, toggle=Marshal.ReadByte(keys,68)!=0||esc;
                if(toggle&&!last){
                    if(esc&&!full&&!borderless)return 0;
                    if(esc&&borderless){
                        if(full)SDL_SetWindowFullscreen(window,0);
                        borderless=full=false;SDL_SetWindowBordered(window,1);
                    }else{
                        full=!full;SDL_SetWindowFullscreen(window,(byte)(full?1:0));
                    }
                    if(!full){if(borderless)CoverDesktop();else if(vw!=0)Fit();}
                    dirty=true;
                }
                last=toggle;
                Unit item;
                bool catchUp=false;
                if(pendingAt==0&&queue.TryTake(out item,8)){
                    try{
                        if(item.Generation!=Volatile.Read(ref formatGeneration)){
                            if(item.Kind==3||item.Kind==9)Interlocked.Decrement(ref videoBacklog);
                            continue;
                        }
                        switch(item.Kind){
                            case 1: currentGeneration=item.Generation;Reset(item.Data,item.Length);break;
                            case 2: Video(item.Data,item.Length,true);break;
                            case 3:case 9:
                                Interlocked.Decrement(ref videoBacklog);
#if TIMING
                                arrivedAt=item.Arrived;takenAt=NowUs();
#endif
                                Video(item.Data,item.Length,false,item.Kind==9?8:0);
#if TIMING
                                readyAt=NowUs();
#endif
                                if(fresh){
                                    pendingAt=item.Arrived;
                                    lock(capture)if(capture.Age(frameTime,NowUs())>60000)lateInput++;
                                }
                                break;
                        }
                    }finally{Recycle(item);}
                }
                if(pendingAt!=0){
                    if(currentGeneration!=Volatile.Read(ref formatGeneration))catchUp=true;
                    else if(WaitForPicture(pendingAt,out catchUp))continue;
                    pendingAt=0;
                    // Never drop compressed references, only skip a late presentation.
                    if(catchUp){fresh=dirty=false;discarded=true;}
                }
                if(dirty&&!catchUp)Draw();
                int delta=Environment.TickCount-reportTime;
                if(delta>=1000){
                    Console.WriteLine("PRESENT "+(int)Math.Round(presented*1000.0/delta)+" "+Hardware());
                    Endpoint reading;
                    if(nativeSound&&mc_pcm_read(out reading)!=0){
                        refills=reading.Gaps; // SINK reports expired samples separately from SDL blocks.
                        mc_pcm_timing(pcmTiming);
                        Console.WriteLine("SINK "+reading.Delay+" "+reading.Period+" "+reading.Missing+" "+reading.Dropped+
                            " "+reading.Overruns+" "+reading.Scan+" "+reading.Corrections+" "+mc_pcm_gap_us()+" "+String.Join(" ",pcmTiming)+" "+reading.Queued);
                    }
                    if(blocks!=0)Console.WriteLine("SOUND "+blocks+" "+refills+" "+clears+" "+sync.Shortened+" "+lockedFrames+
                        " "+(lockedFrames==0?0:phaseSum/lockedFrames)+" "+phaseMax);
                    Console.WriteLine("AGE "+ageCount+" "+(ageCount==0?0:ageSum/ageCount)+" "+ageMax+" "+expired+" "+expiredSound+" "+expiredPeak+" "+unclocked+" "+lateInput);
                    expired=ageCount=expiredPeak=unclocked=lateInput=0;ageMax=ageSum=0;
                    lockedFrames=0;phaseSum=phaseMax=0;
                    presented=0;reportTime=Environment.TickCount;
                }
            }
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return gpuState==-1||gpuState==-2?72:1;}
        finally{lock(soundGate){closing=true;if(openedEndpoint)mc_pcm_close();mc_rtx_close();SDL_Quit();}}
    }
}
