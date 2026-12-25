using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.Threading;
using P=System.IntPtr;

// Separate x64 process, using the exact FFmpeg 63 / avutil 61 and SDL3 DLLs supplied with the desktop package.
class Viewer {
    const string AV="avcodec-63.dll", U="avutil-61.dll", S="SDL3.dll";
    [DllImport("VideoDevice.dll")] static extern void attach(P context,P device);
    [DllImport("VideoDevice.dll")] static extern int is_d3d11(P frame);
    [DllImport("VideoDevice.dll")] static extern int is_nv12(P frame);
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
    [DllImport(AV)] static extern int avcodec_open2(P ctx,P codec,P options);
    [DllImport(AV)] static extern void avcodec_free_context(ref P ctx);
    [DllImport(AV)] static extern P av_packet_alloc();
    [DllImport(AV)] static extern int av_packet_from_data(P pkt,P data,int size);
    [DllImport(AV)] static extern void av_packet_unref(P pkt);
    [DllImport(AV)] static extern int avcodec_send_packet(P ctx,P pkt);
    [DllImport(AV)] static extern int avcodec_receive_frame(P ctx,P frame);
    [DllImport(U)] static extern P av_frame_alloc();
    [DllImport(U)] static extern void av_frame_unref(P frame);
    [DllImport(U)] static extern P av_mallocz(UIntPtr size);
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
    [DllImport(S)] static extern void SDL_DestroyTexture(P tex);
    [DllImport(S)] static extern byte SDL_UpdateYUVTexture(P tex,P rect,P y,int py,P u,int pu,P v,int pv);
    [DllImport(S)] static extern byte SDL_SetRenderDrawColor(P r,byte red,byte green,byte blue,byte alpha);
    [DllImport(S)] static extern byte SDL_RenderClear(P r);
    [DllImport(S)] static extern byte SDL_RenderTexture(P r,P tex,P source,ref Rect dest);
    [DllImport(S)] static extern byte SDL_RenderPresent(P r);
    [DllImport(S)] static extern byte SDL_PollEvent(P evt);
    [DllImport(S)] static extern P SDL_GetKeyboardState(P keys);
    [DllImport(S)] static extern P SDL_GetError();
    [DllImport(S)] static extern void SDL_Quit();
    [DllImport(S)] static extern P SDL_OpenAudioDeviceStream(uint id,ref Spec spec,P cb,P userdata);
    [DllImport(S)] static extern byte SDL_ResumeAudioStreamDevice(P audio);
    [DllImport(S)] static extern byte SDL_SetAudioStreamFrequencyRatio(P stream,float ratio);
    [DllImport(S)] static extern int SDL_GetAudioStreamQueued(P audio);
    [DllImport(S)] static extern byte SDL_PutAudioStreamData(P audio,byte[] data,int len);
    [DllImport(S)] static extern byte SDL_ClearAudioStream(P audio);
    [DllImport("user32")] static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] struct Spec {public int format,channels,rate;}
    [StructLayout(LayoutKind.Sequential)] struct Rect {public float x,y,w,h;}
    static P window,renderer,audio;
    static readonly AudioSync sync=new AudioSync();
    static long frameTime;
    static float audioRate=1;
    static bool playing;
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
        public int Kind,Length;
        public byte[] Data=new byte[4096];
        public long Arrived;
        public void Ensure(int length){
            if(length<=Data.Length)return;
            int cap=Data.Length;
            while(cap<length)cap*=2;
            Data=new byte[cap];
        }
    }
    static readonly BlockingCollection<Unit> queue=new BlockingCollection<Unit>(3);
    static readonly BlockingCollection<Unit> free=new BlockingCollection<Unit>(4);
    static int videoBacklog;
    static long staleTicks;
    static void Check(byte ok){if(ok==0)throw new IOException(Marshal.PtrToStringAnsi(SDL_GetError()));}
    static void Input(){
        try{
            using(var input=new BinaryReader(Console.OpenStandardInput())){
                while(true){
                    int kind=input.ReadByte();
                    int length=System.Net.IPAddress.NetworkToHostOrder(input.ReadInt32());
                    if(kind<1||(kind>4&&kind!=9&&kind!=10)||length<1||length>16777216||kind>=9&&length<=8)break;
                    var unit=free.Take();
                    unit.Kind=kind;unit.Length=length;unit.Ensure(length);
                    int offset=0;
                    while(offset<length){
                        int n=input.Read(unit.Data,offset,length-offset);
                        if(n<=0)throw new EndOfStreamException();
                        offset+=n;
                    }
                    unit.Arrived=System.Diagnostics.Stopwatch.GetTimestamp();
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
        bool av1,hw,nvidia,wasNv12,shared,softwareAV1;
        int failures;
        public byte[] header;
        public string Device {get{return hw?(nvidia?(shared?"NVIDIA-GPU":"NVIDIA-D3D11"):"D3D11"):"CPU";}}
        public void Dispose(){
            if(ctx!=P.Zero)avcodec_free_context(ref ctx);
            av_frame_free(ref frame);av_frame_free(ref staging);av_packet_free(ref packet);
            if(texture!=P.Zero)SDL_DestroyTexture(texture);
        }
        public Decoder(byte[] id){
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
                        if(share_device(reference,graphics)!=0&&av_hwdevice_ctx_init(reference)==0){
                            attach(ctx,reference);nvidia=shared=true;
                        }else av_buffer_unref(ref reference);
                    }
                }
                P options=P.Zero;
                if(!shared)
                try{
                    if(av_dict_set(ref options,"vendor_id","0x10de",0)==0 &&
                       av_hwdevice_ctx_create(out device,type,P.Zero,options,0)==0){
                        nvidia=true;attach(ctx,device);
                    }else if(av_hwdevice_ctx_create(out device,type,P.Zero,P.Zero,0)==0)attach(ctx,device);
                }finally{av_dict_free(ref options);}
            }
            if(avcodec_open2(ctx,codec,P.Zero)<0){
                if(av1){UseDav1d();return;}
                shared=nvidia=false;
                avcodec_free_context(ref ctx);
                ctx=avcodec_alloc_context3(codec);
                if(avcodec_open2(ctx,codec,P.Zero)<0)throw new IOException("decoder");
            }
        }
        void UseDav1d(){
            avcodec_free_context(ref ctx);
            softwareAV1=true;shared=nvidia=hw=false;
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
            var src=av_mallocz((UIntPtr)(length+64));
            if(src==P.Zero)throw new OutOfMemoryException();
            if(pre!=0)Marshal.Copy(header,skip,src,pre);
            header=null;
            Marshal.Copy(data,offset,P.Add(src,pre),size);
            if(av_packet_from_data(packet,src,length)<0)throw new IOException("packet");
            int rc=avcodec_send_packet(ctx,packet);
            if(rc<0&&av1&&!softwareAV1){
                UseDav1d();
                rc=avcodec_send_packet(ctx,packet);
            }
            av_packet_unref(packet);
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
                if(hw&&shared){
                    int x=Marshal.ReadInt32(frame,104),y=Marshal.ReadInt32(frame,108);
                    if(x<1||y<1||x>16384||y>16384)throw new IOException("Invalid NV12 dimensions");
                    if(width!=x||height!=y||!wasNv12){
                        if(texture!=P.Zero)SDL_DestroyTexture(texture);
                        texture=SDL_CreateTexture(renderer,0x3231564eu,0,x,y);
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
                if(width!=w||height!=h||nv12!=wasNv12){
                    wasNv12=nv12;
                    if(texture!=P.Zero)SDL_DestroyTexture(texture);
                    texture=SDL_CreateTexture(renderer,nv12?0x3231564eu:0x56555949u,1,w,h);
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
        sync.Reset();frameTime=0;
        int hz=len>=3?Math.Max(30,(int)id[2]):60;
        staleTicks=System.Diagnostics.Stopwatch.Frequency*2/hz;
        split=len>=4?id[3]:0;
        if(split>3)throw new IOException("Layout");
        for(int i=0;i<tileCount;i++){
            if(i!=0){lanes[i].Dispose();lanes[i]=null;}
            decoders[i].Dispose();decoders[i]=null;
        }
        tileCount=split==0?1:split==3?4:2;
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
            if(!full&&!borderless)Fit();
            Console.WriteLine("SIZE "+vw+"x"+vh);
        }
        frameTime=prefix==8?Stamp(data):0;
        fresh=dirty=true;
    }
    static void CoverDesktop(){
        var b=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        Check(SDL_SetWindowSize(window,b.Width,b.Height));
        Check(SDL_SetWindowPosition(window,b.X,b.Y));
    }
    static void Fit(){
        var area=System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
        double k=Math.Min(1,Math.Min(area.Width*.84/vw,area.Height*.84/vh));
        int w=(int)(vw*k),h=(int)(vh*k);
        SDL_SetWindowSize(window,w,h);SDL_SetWindowPosition(window,area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2);
    }
#if TESTVIEW
    [DllImport(S)] static extern P SDL_RenderReadPixels(P renderer,P rect);
    [DllImport(S)] static extern byte SDL_SaveBMP(P surface,string file);
    [DllImport(S)] static extern void SDL_DestroySurface(P surface);
    static int count,stable,prev,stamp;
#endif
    static void Draw(){
        if(vw==0||vh==0)return;
        int w,h;Check(SDL_GetRenderOutputSize(renderer,out w,out h));if(w<=0||h<=0)return;
        float k=Math.Min((float)w/vw,(float)h/vh);
        var dest=new Rect{x=(float)Math.Floor((w-vw*k)/2+.01),y=(float)Math.Floor((h-vh*k)/2+.01),w=(float)Math.Round(vw*k),h=(float)Math.Round(vh*k)};
        Check(SDL_RenderClear(renderer));
        int cols=split>=2?2:1,rows=tileCount/cols;
        for(int i=0;i<tileCount;i++){
            int col=i%cols,row=i/cols;
            float left=(float)Math.Floor(col*dest.w/cols),top=(float)Math.Floor(row*dest.h/rows);
            Rect area=new Rect{x=dest.x+left,y=dest.y+top,w=(float)Math.Floor((col+1)*dest.w/cols)-left,h=(float)Math.Floor((row+1)*dest.h/rows)-top};
            Check(SDL_RenderTexture(renderer,decoders[i].texture,P.Zero,ref area));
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
        if(fresh&&frameTime>0)sync.Picture(frameTime,NowUs());
        if(SDL_RenderPresent(renderer)!=0&&fresh)presented++;
        fresh=false;dirty=false;
    }
    static void Play(byte[] data,int length,bool stamped){
        long pts=stamped?Stamp(data):0;
        if(stamped){length-=8;Buffer.BlockCopy(data,8,data,0,length);}
        if(length<=0||length>19200||(length%4)!=0)return;
        if(audio==P.Zero){
            if(SDL_Init(0x10)==0)return;
            Spec spec=new Spec{format=0x8010,channels=2,rate=48000};
            audio=SDL_OpenAudioDeviceStream(0xffffffff,ref spec,P.Zero,P.Zero);
            if(audio==P.Zero)return;
        }
        int queued=SDL_GetAudioStreamQueued(audio);
        float ratio=sync.Ratio(pts,NowUs(),queued);
        if(sync.Flush){SDL_ClearAudioStream(audio);queued=0;}
        if(Math.Abs(audioRate-ratio)>.00025f&&SDL_SetAudioStreamFrequencyRatio(audio,ratio)!=0)audioRate=ratio;
        if(SDL_PutAudioStreamData(audio,data,length)!=0&&!playing&&queued+length>=1920)
            playing=SDL_ResumeAudioStreamDevice(audio)!=0;
    }
    [STAThread] static int Main(string[] args){
        try{
            SetProcessDPIAware();Check(SDL_Init(0x20));
            SDL_SetHint("SDL_AUDIO_DEVICE_SAMPLE_FRAMES","240");
            SDL_SetHint("SDL_RENDER_DRIVER","direct3d11");
            SDL_SetHint("SDL_RENDER_DIRECT3D_THREADSAFE","1");
            full=args.Length>0&&args[0]=="1";
            borderless=args.Length>0&&args[0]=="2";
            Check(SDL_CreateWindowAndRenderer("MashiroCast",720,540,borderless?0x30UL:0x20UL,out window,out renderer));
            if(args.Length>1&&args[1]=="1")SDL_SetWindowAlwaysOnTop(window,1);
            if(full)Check(SDL_SetWindowFullscreen(window,1));
            else if(borderless)CoverDesktop();
            SDL_SetRenderDrawColor(renderer,0,0,0,255);SDL_RenderClear(renderer);SDL_RenderPresent(renderer);
            reportTime=Environment.TickCount;
            for(int i=0;i<4;i++)free.Add(new Unit());
            Thread.CurrentThread.Priority=ThreadPriority.AboveNormal;
            new Thread(Input){IsBackground=true,Name="Video input"}.Start();
            var ev=Marshal.AllocHGlobal(160);bool last=false;
            while(!queue.IsCompleted){
                while(SDL_PollEvent(ev)!=0){
                    int kind=Marshal.ReadInt32(ev);
                    if(kind==0x100||kind==0x210)return 0;
                    if(kind>=0x200&&kind<0x300)dirty=true;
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
                if(queue.TryTake(out item,8)){
                    try{
                        switch(item.Kind){
                            case 1: Reset(item.Data,item.Length);break;
                            case 2: Video(item.Data,item.Length,true);break;
                            case 3:case 9:
                                int waiting=Interlocked.Decrement(ref videoBacklog);
                                Video(item.Data,item.Length,false,item.Kind==9?8:0);
                                // Never discard compressed reference frames. Coalesce only overdue presentations.
                                catchUp=waiting>0&&System.Diagnostics.Stopwatch.GetTimestamp()-item.Arrived>staleTicks;
                                break;
                            case 4:case 10: Play(item.Data,item.Length,item.Kind==10);break;
                        }
                    }finally{free.Add(item);}
                }
                if(dirty&&!catchUp)Draw();
                int delta=Environment.TickCount-reportTime;
                if(delta>=1000){
                    Console.WriteLine("PRESENT "+(int)Math.Round(presented*1000.0/delta)+" "+Hardware());
                    presented=0;reportTime=Environment.TickCount;
                }
            }
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
        finally{SDL_Quit();}
    }
}
