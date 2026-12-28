using System;
using System.Text;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;

// State injection is compiled only into the test executable.
partial class Receiver {
    internal void ShowShareForTest(){AskForScreen();}
    public string ActiveShare{get{return activeSettings;}}
    public void TestInterruptedShare(){
        sessionSettings=SavedSettings();activeSettings=sessionSettings.Share;
        route="系统共享";WaitForStream(generation,Guid.NewGuid().ToString("N"));
    }
    public void TestInterruptedAdb(bool locked=false,string serial="A1234"){
        sessionSettings=SavedSettings();sessionPlayback=playback;identity=serial;
        route="无线 ADB";RetryAdb(generation,locked);
    }
    public void TestExpiry(){retryUntil=Now()-1;}
    public string TestNonce {get{return shareNonce;}}
    // Exercise the real loopback TLS route without starting a player.
    public bool TestAdbSound(){
        string host="127.0.0.1";
        using(var dummy=new System.Diagnostics.Process())
        using(var offer=OfferSound(host,generation,new System.Diagnostics.ProcessStartInfo())){
            if(offer==null)return false;
            lock(this){adbRoute=offer;player=dummy;}
            try{
                Func<string,string> request=ticket=>{
                    using(var client=new TcpClient(host,ListeningPort))
                    using(var tls=new SslStream(client.GetStream(),false,(a,b,c,d)=>Hash(b.GetRawCertData())==pin)){
                        client.ReceiveTimeout=3000;
                        tls.AuthenticateAsClient("MashiroCast",null,System.Security.Authentication.SslProtocols.Tls12,false);
                        var reader=new StreamReader(tls);
                        var writer=new StreamWriter(tls,new UTF8Encoding(false)){AutoFlush=true};
                        if(!reader.ReadLine().StartsWith("MC1\t"))return "";
                        writer.WriteLine("ADBAUDIO1\t"+ticket);
                        return reader.ReadLine();
                    }
                };
                if(request("invalid")!="STOP")return false;
                lock(this)offer.Generation--;
                if(request(offer.Ticket)!="STOP")return false;
                lock(this)offer.Generation++;
                return request(offer.Ticket)=="PCM" && request(offer.Ticket)=="STOP";
            }finally{lock(this){adbRoute=null;player=null;}}
        }
    }
}
partial class Test {
    static PlayerDrop PlayerFrame(int kind,byte[] bytes){
        using(var ms=new MemoryStream())
        using(var writer=new BinaryWriter(ms)){
            if(kind<0)writer.Write(kind);
            writer.Write(bytes.Length);
            writer.Write(bytes);
            ms.Position=0;
            return PlayerDrop.Read(new BinaryReader(ms));
        }
    }
    static void DropInputTests(){
        string selection="你好 🌏\r\nline 2\r\n\r\nabc & ' <>";
        var text=PlayerFrame(PlayerDrop.Text,Encoding.UTF8.GetBytes(selection));
        Assert(text.IsText&&!text.IsImage&&text.Value=="你好 🌏\nline 2\n\nabc & ' <>","one Unicode selection keeps blank lines, punctuation and emoji");
        var location=Encoding.UTF8.GetBytes(@"C:\照片\真实文件.png");
        var looksLocal=PlayerFrame(PlayerDrop.Text,location);
        Assert(looksLocal.IsText&&!looksLocal.IsImage&&looksLocal.Value==Encoding.UTF8.GetString(location),"selected path remains literal text");
        var photo=PlayerFrame(PlayerDrop.Single,location);
        Assert(photo.IsImage&&!photo.IsText&&!PlayerFrame(0,location).IsImage&&!new PlayerDrop(photo.Value).IsImage,"only a single player image requests paste; batch and panel only copy");
        Assert(PlayerFrame(0,new byte[0]).Kind==0&&PlayerFrame(PlayerDrop.Error,new byte[0]).Kind==PlayerDrop.Error,"opening file panel and reporting invalid drop remain separate");
        int rejected=0;
        foreach(int length in new[]{-1,131073,Int32.MaxValue}){
            using(var ms=new MemoryStream())
            using(var writer=new BinaryWriter(ms)){
                writer.Write(PlayerDrop.Text);writer.Write(length);ms.Position=0;
                try{PlayerDrop.Read(new BinaryReader(ms));}catch(InvalidDataException){rejected++;}
            }
        }
        Assert(rejected==3,"invalid text lengths rejected before allocation");
        try{PlayerFrame(PlayerDrop.Text,Encoding.UTF8.GetBytes("x\0y"));Assert(false,"embedded nul");}
        catch(InvalidDataException){Assert(true,"embedded NUL rejected");}
        using(var src=new Bitmap(7,3,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        using(var bmp=new MemoryStream()){
            src.SetPixel(0,0,Color.Red);src.SetPixel(4,2,Color.Green);
            src.Save(bmp,System.Drawing.Imaging.ImageFormat.Bmp);
            byte[] body=new byte[bmp.Length-14];
            Array.Copy(bmp.ToArray(),14,body,0,body.Length);
            byte[] data=PlayerDrop.Png(PlayerFrame(PlayerDrop.Dib,body).Data);
            Assert(PlayerDrop.ImageExtension(data)==".png","raw DIB is encoded to lossless PNG");
            using(var stream=new MemoryStream(data))
            using(var image=new Bitmap(stream))
                Assert(image.Width==7&&image.Height==3&&image.GetPixel(0,0).ToArgb()==Color.Red.ToArgb()
                   &&image.GetPixel(4,2).ToArgb()==Color.Green.ToArgb(),"DIB stride, orientation and colors");
            Array.Copy(BitConverter.GetBytes(Int32.MaxValue),0,body,4,4);
            try{PlayerDrop.Png(body);Assert(false,"malformed bitmap");}
            catch(InvalidDataException){Assert(true,"oversize dimensions rejected before decoding");}
        }
    }
    static void Assert(bool ok,string text){if(!ok)throw new Exception(text);Console.WriteLine("PASS "+text);}
    [STAThread] static void Main(string[] args){
        Exception uiFailure=null;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(s,e)=>{if(uiFailure==null)uiFailure=e.Exception;};
        try{ string dir=Path.Combine("build",Guid.NewGuid().ToString());
        string engine=Path.GetFullPath(@"dist\MashiroCast\engine");
        if(args.Length==2&&args[0]=="--engine-exit"&&Environment.GetEnvironmentVariable("MC_TEST_ENGINE")=="1"){
            ExitWithoutCleanup(args[1]);return;
        }
        if(args.Length==0){
            DropInputTests();
            PairingTests(dir,engine);
            if(Environment.GetEnvironmentVariable("MC_TEST_ENGINE")=="1")LifetimeTests(dir,engine);
            var fileStart=new System.Diagnostics.ProcessStartInfo{UseShellExecute=false};
            fileStart.EnvironmentVariables["MC_FILE_ID"]="stale";
            fileStart.EnvironmentVariables["MC_FILE_PIPE"]="2";
            Assert(PhoneFiles.Prepare(StreamOptions.Levels[2],"demo",false,fileStart)==null
                && !fileStart.EnvironmentVariables.ContainsKey("MC_FILE_ID")
                && !fileStart.EnvironmentVariables.ContainsKey("MC_FILE_PIPE"),"control off scrubs inherited file capabilities");
            string controlled="1080,60,20,h264,0,1,0,0";
            using(var first=PhoneFiles.Prepare(controlled,"demo",false,fileStart)){
                string nonce=fileStart.EnvironmentVariables["MC_FILE_ID"];
                Assert(first!=null&&nonce.Length==32&&fileStart.EnvironmentVariables.ContainsKey("MC_FILE_PIPE"),"control on allows file drops with audio off");
                using(var second=PhoneFiles.Prepare(controlled,"demo",true,fileStart))
                    Assert(second!=null&&fileStart.EnvironmentVariables["MC_FILE_ID"]!=nonce,"USB reconnect gets a new file endpoint");
                first.Dispose();
                try{int next;first.List("",0,out next);Assert(false,"closed channel");}
                catch(IOException){Assert(first.Closed,"stale file channel cannot reconnect");}
            }
            Assert(PhoneFiles.LocalPath(@"C:\测试 1.png")&&!PhoneFiles.LocalPath(@"\\host\file")&&
                !PhoneFiles.LocalPath(@"C:\one.txt:stream")&&!PhoneFiles.LocalPath(@"\\?\C:\one.txt"),"drop accepts local names and refuses remote and alternate streams");
            Assert(PhoneFiles.SafeName("con.jpg")=="_con.jpg"&&PhoneFiles.SafeName("A:b?.png ")=="A_b_.png"&&
                PhoneFiles.SafeName("相机 1.png")=="相机 1.png","safe Windows download names");
            var graphics=new RtxStatus();
            Assert(graphics.Read("MC_RTX state=2 arch=400 code=0 calls=8")&&graphics.Detail.Contains("待确认"),"NVAPI request pending");
            Assert(graphics.Read("INFO: MC_RTX state=1 arch=400 code=0 calls=30")&&graphics.Detail.Contains("已开启"),"ADB driver confirmed");
            Assert(graphics.Read("MC_RTX state=0 arch=400 code=-3 calls=31")&&graphics.Detail.Contains("未开启")&&!graphics.Rejected,"driver decline keeps hardware rendering");
            Assert(!graphics.Read("INFO: MC_RTX state=1 broken")&&!graphics.Read(null),"ignore incomplete GPU records");
            Assert(graphics.Read("MC_RTX state=-1 arch=0 code=0 calls=0")&&graphics.Rejected,"hybrid GPU mismatch");
            Assert(graphics.Read("INFO: MC_RTX state=-2 arch=352 code=0 calls=0")&&graphics.Failure.Contains("30"),"pre-Ampere has actionable error");
            string previous=Path.Combine(dir,"previous");
            Directory.CreateDirectory(previous);
            byte[] state=Encoding.UTF8.GetBytes("1440,60,100,auto,0,1,1,0\n\n\n");
            File.WriteAllBytes(Path.Combine(previous,"state"),System.Security.Cryptography.ProtectedData.Protect(state,null,System.Security.Cryptography.DataProtectionScope.CurrentUser));
            using(var old=new Receiver(previous,engine)){
                Assert(old.config=="1440,60,100,auto,0,0,1,0"&&old.config==old.adbConfig,"migrate v0.8 without enabling control or hardware-only");
            }
        }
        using(var r=new Receiver(dir,engine)){
            r.Start(true);
            if(args.Length>0){
                Console.WriteLine("Emulator loopback ready");
                for(int i=0;i<480;i++){
                    lock(r){
                        if(r.pending!=""){Console.WriteLine("Approve "+r.candidate+" "+r.pending);r.Approve();}
                        if(i%10==0)Console.WriteLine(r.Online+" "+r.config+" "+r.status);
                        if(File.Exists("build/change")){File.Delete("build/change");r.config=StreamOptions.Levels[4];r.Save();}
                    }
                    Thread.Sleep(500);
                }
                return;
            }
            Assert(Playback.SoundPath("7200","14200","19900").Contains("近期峰值")&&
                   Playback.SoundPath("-1","0","0")==""&&Playback.SoundPath("29000","20000","11000")=="",
                   "capture-to-input and device lead only with valid observations");
            Assert(r.TestAdbSound(),"wireless audio TLS accepts once and rejects invalid or stale tickets");
            foreach(var v in StreamOptions.Levels)Assert(StreamOptions.Valid(v)&&StreamOptions.Args(v).Contains("--no-control"),"preset "+v);
            Assert(StreamOptions.Native("3200,60,50,h265,1,0,0,0")=="0,60,50,h265,1,0,0,0","50 Mbps survives migration");
            Assert(StreamOptions.Levels[4]=="0,60,100,auto,1,0,0,0","native 60 extreme profile");
            Assert(StreamOptions.Args(StreamOptions.Levels[4]).Contains("--max-fps=60")&&StreamOptions.Args(StreamOptions.Levels[4]).Contains("--video-bit-rate=100M"),"60 ceiling and bounded video");
            Assert(StreamOptions.Args("0,60,50,h265,2,0,0,0").Contains("--video-bit-rate=50M"),"50 Mbps scrcpy ceiling");
            using(var other=new Receiver(Path.Combine(dir,"alternate"),engine)){
                other.Start(true);
                Assert(other.ListeningPort!=Receiver.Port,"occupied socket automatically uses fallback");
                using(var probe=new UdpClient()){
                    probe.Client.ReceiveTimeout=2500;var discovery=Encoding.ASCII.GetBytes("MASHIRO/1");
                    probe.Send(discovery,discovery.Length,"127.0.0.1",other.ListeningPort);
                    IPEndPoint peer=null;
                    Assert(Encoding.UTF8.GetString(probe.Receive(ref peer)).StartsWith("MC1")&&peer.Port==other.ListeningPort,"UDP discovery follows TCP port");
                }
            }
            var av1=StreamOptions.Native("1920,60,20,av1,0,1,0,0");
            Assert(StreamOptions.Args(av1).Contains("--video-codec=av1") && av1=="0,60,20,av1,0,1,0,0","AV1 migration");
            Assert(StreamOptions.Args(StreamOptions.Levels[4]).Contains("frame-rate=60,max-bframes=0")&&StreamOptions.Args(StreamOptions.Levels[4]).Contains("--print-fps"),"low delay and hidden playback diagnostics");
            var tries=new System.Collections.Generic.List<string>(StreamOptions.Attempts("0,120,100,auto,1,0,0,0"));
            Assert(tries.Count==4&&tries[2].StartsWith("0,60,100,auto,")&&tries.TrueForAll(v=>v.StartsWith("0,")),"ADB retries at full resolution");
            Assert(StreamOptions.Args(StreamOptions.Levels[4]).Contains("--audio-codec=raw")&&StreamOptions.Args(StreamOptions.Levels[0]).Contains("--audio-codec=raw")&&StreamOptions.Args(av1).Contains("--no-audio"),"ADB raw PCM even at 8 Mbps");
            Assert(StreamOptions.Args(av1).Contains("--video-buffer=4")&&StreamOptions.Args(av1).Contains("--no-clipboard-autosync"),"ADB low latency and scoped control");
            foreach(bool wired in new[]{false,true}){
                string on=StreamOptions.Args(av1,wired),off=StreamOptions.Args("0,60,20,av1,0,0,0,0",wired);
                Assert(on.Contains("--prefer-text")&&on.Contains("--no-clipboard-autosync")&&!on.Contains("--no-control"),
                       (wired?"USB":"wireless")+" ADB uses Windows text commits without clipboard sync");
                Assert(off.Contains("--no-control")&&!off.Contains("--prefer-text"),
                       (wired?"USB":"wireless")+" ADB view only disables keyboard and paste");
            }
            var hint=new System.Collections.Generic.List<string>(StreamOptions.Attempts(StreamOptions.Levels[4],"h264"));
            Assert(hint.Count==2&&hint[0].Contains(",h264,")&&hint[1].Contains(",auto,"),"ADB prefers hardware advertised by phone");
            r.Locate=(host,port)=>null;
            string bothAudio=StreamOptions.Args("1080,60,20,h265,1,0,2,0");
            string pcAudio=StreamOptions.Args("1080,60,20,h265,2,0,2,0",true);
            Assert(bothAudio.Contains("--audio-source=playback --audio-dup")&&bothAudio.Contains("--audio-buffer=17"),"dual playback and wireless buffer");
            Assert(pcAudio.Contains("--audio-source=output")&&!pcAudio.Contains("--require-audio")&&pcAudio.Contains("--audio-output-buffer=5")&&!pcAudio.Contains("--audio-dup")&&pcAudio.Contains("--audio-buffer=13"),"PC only requests exclusive audio without blocking video");
            Assert(StreamOptions.Args("720,60,8,auto,0,0,0,0").Contains("--no-audio")&&!StreamOptions.Valid("720,60,8,auto,3,0,0,0"),"local only and invalid speaker mode");
            Assert(bothAudio.Contains("--video-buffer=22 ")&&pcAudio.Contains("--video-buffer=18 "),"ADB startup aligned with output buffer");
            Assert(r.playback.Extra==5&&r.playback.Offset==0,"stable reserve by default");
            Assert(StreamOptions.Args(StreamOptions.Levels[0],false,new Playback(0)).Contains("--audio-buffer=27 "),"auto reserve on weak Wi-Fi");
            Assert(!r.playback.Exclusive && !Playback.Parse("0 0").Exclusive,"old sessions keep the shared endpoint");
            var directOut=new Playback(0,-5,true);
            Assert(Playback.Parse(directOut.ToString()).Exclusive&&directOut.Arguments=="0 -5","exclusive save separates clock arguments");
            Assert(!Playback.Parse("0 0 surprise").Exclusive,"explicit exclusive token required");
            Assert(Playback.OutputInfo("INFO: MC_OUTPUT exclusive period=3000").Contains("独占")&&Playback.OutputInfo("MC_OUTPUT shared period=10000").Contains("共享"),"report actual device mode");
            Assert(Playback.OutputInfo("MC_OUTPUT exclusive period=-1")=="","ignore invalid device report");
            var headset=new Playback(5,15);
            var projector=new Playback(10,-15);
            Assert(headset.AudioMs(false,false)==17&&headset.VideoMs(false,false)==37,"headset correction delays only the picture");
            Assert(projector.AudioMs(true,false)==33&&projector.VideoMs(true,false)==23,"slow display delays only the audio");
            Assert(StreamOptions.Args(av1,true,headset).Contains("--video-buffer=4 "),"bounded cadence buffer without audio");
            r.SavePlayback(projector);
            using(var saved=new Receiver(dir,engine))Assert(saved.playback.ToString()=="10 -15","Windows output calibration persists");
            Assert(Playback.Parse("50 9").ToString()=="5 0"&&Playback.Parse("0 250").Offset==0,"invalid calibration ignored");
            r.SavePlayback(new Playback());
            Assert(Playback.Parse("40 -75").ToString()=="10 -20","migrate the old reserve and clamp the offset");
            foreach(int pad in new[]{0,5,10})foreach(int adjust in new[]{-20,0,20})foreach(bool usb in new[]{true,false}){
                var t=new Playback(pad,adjust);
                Assert(t.AudioMs(usb,true)<=54&&t.VideoMs(usb,true)<86,"bounded ADB audio and video waits");
            }
            var map=new CaptureClock();
            Assert(map.Remaining(1,200000,105000)<0&&!map.Ready,"legacy receivers use local queue age");
            Assert(!map.Set(0,600000,0)&&map.Set(1000000,4000,2000000),"clock negotiation");
            Assert(map.Age(955000,2000000)==45000&&map.Remaining(955000,2000000,1990000)==45000,"count transport time and RTT uncertainty");
            Assert(map.AudioRoom(955000,2000000,10000)==29000,"account for output device latency");
            Assert(map.Remaining(910000,2000000,1999000)==0&&map.AudioRoom(910000,2000000,10000)==0,"late packets cannot extend playout");
            Assert(!map.Set(1080000,160000,3000000)&&map.Age(1960000,3000000)==40000,"delayed probe does not move the clock");
            Assert(!map.Set(1080000,160000,22000000)&&map.Age(20960000,22000000)==40000,"long network outage cannot move the time base on a queued probe");
            Assert(map.Age(long.MaxValue,2000000)<0&&map.Age(0,0)<0,"ignore invalid timestamps");
            var narrow=new AudioSync();
            narrow.Configure(10,-20);
            narrow.Ratio(1000000,2000000,0,false,36000);
            Assert(narrow.TargetMs==24&&!narrow.Flush,"adapt start queue to time already spent in transit");
            narrow.Ratio(1010000,2010000,0,true,27000);
            Assert(narrow.TargetMs==15&&narrow.Refill,"recovery never expands beyond the remaining time budget");
            var mixed=new AudioSync();
            mixed.Configure(5,0);
            mixed.Ratio(1000000,2000000,0,false,70000,960);
            Assert(mixed.StartBytes<=18*192,"fast startup with steady 5 ms packets");
            mixed.Reset();mixed.Ratio(1000000,2000000,0,false,70000,4096);
            Assert(mixed.StartBytes>4096,"keep additional reserve for a long mixer period");
            for(int i=1;i<=200;i++)mixed.Ratio(1000000+i*21333,2000000+i*21333,4096,true,70000,4096);
            Assert(mixed.TargetMs>=21&&mixed.TargetMs<=24&&!mixed.Refill,"steady mixer batch retains a full callback");
            for(int i=1;i<=200;i++)mixed.Ratio(5266600+i*5000,6266600+i*5000,14*192,true,70000,960);
            Assert(mixed.TargetMs<=22,"queue recovers gradually after switching to shorter periods");
            var sync=new AudioSync();
            long wait;
            Assert(!sync.Due(800000,1000000,out wait),"absent audio never freezes projection");
            for(int i=0;i<5;i++)sync.Submitted(1000000+i*10000,2000000+i*10000,i*1920,1920,1920,i==4,10000);
            Assert(sync.Due(1030000,2040000,out wait)&&wait==40000,"video scheduled against the first audible sample");
            Assert(sync.Due(1030000,2085000,out wait)&&wait== -5000,"overdue picture has a signed deadline");
            Assert(!sync.Due(1030000,2300000,out wait),"dead device clock expires");
            sync.Reset();
            sync.Submitted(1000000,2000000,0,1920,1440,false,10000);
            sync.Submitted(1010000,2000000,720,1920,1920,true,10000);
            Assert(sync.Due(1005000,2000000,out wait)&&wait==10000,"interpolate source PTS after overlapped PCM");
            sync.Reset();
            sync.Ratio(1000000,1900000,1920);
            sync.Submitted(1000000,1900000,0,1920,1920,true,10000);
            sync.Ratio(1010000,1910000,0);
            Assert(!sync.Due(1010000,1910000,out wait)&&sync.Refill,"refill invalidates stale clock");
            sync.Submitted(1010000,1910000,0,1920,1920,false,10000);
            sync.Submitted(1020000,1920000,1920,1920,1920,true,10000);
            Assert(sync.Due(1020000,1920000,out wait)&&wait==20000,"re-anchor on resumed device");
            Assert(!sync.Due(long.MaxValue,1920000,out wait),"malformed video timestamp cannot stall the receiver");
            foreach(int correction in new[]{-20,-5,0,10,20}){
                sync.Configure(5,correction);
                Assert(sync.StartBytes==(17+Math.Max(0,-correction))*192,"negative offset reserved before playback "+correction);
                sync.Submitted(1000000,4000000,0,1920,1920,true,10000);
                Assert(sync.Due(1000000,4000000,out wait)&&wait==10000+correction*1000,"signed clock correction "+correction);
            }
            sync.Configure(0,0);
            // The same source clock with arbitrary network delay and periodically batched writes.
            foreach(int network in new[]{5000,44000,180000,390000}){
                sync.Reset();
                long max=0;
                for(int i=0;i<6000;i++){
                    long time=5000000L+(i/3)*30000;
                    int queueMs=30+(i%3)*10;
                    long pts=2000000L+10000*i;
                    sync.Submitted(pts,time+network,queueMs*192,1920,1920,true,10000);
                    if(i<6)continue;
                    if(!sync.Due(pts,time+network,out wait))throw new Exception("audio master expired");
                    max=Math.Max(max,Math.Abs(wait-(queueMs+10)*1000L));
                }
                Assert(max<=1,"60 s common-clock simulation, fixed transport delay "+network/1000+" ms");
            }
            sync.Reset();
            float ratio=1;
            for(int i=0;i<100;i++){
                sync.Picture(1000000+5000*i,2000000+5000*i);
                ratio=sync.Ratio(1027000+5000*i,2001000+5000*i,6*192);
            }
            Assert(sync.TargetMs>=24&&ratio<1&&ratio>=.994f,"slow audio ahead of picture");
            for(int i=0;i<1600;i++)ratio=sync.Ratio(1527000+5000*i,2501000+5000*i,49*192);
            Assert(sync.TargetMs==8&&ratio>1&&ratio<=1.004f,"stale picture ignored and backlog corrected");
            sync.Ratio(9527000,10501000,55*192);Assert(!sync.Flush,"ordinary audio burst retained");
            sync.Ratio(9537000,10511000,0);Assert(sync.Refill&&sync.TargetMs>=17,"underflow primes a larger safety margin");
            sync.Ratio(9547000,10521000,250*192);Assert(sync.Flush,"hard queue bound");
            sync.Ratio(9950000,10531000,26*192);Assert(!sync.Flush,"timestamp correction preserves queued audio");
            var samples=new byte[1920];
            for(int i=0;i<samples.Length;i+=4){samples[i+1]=0x40;samples[i+3]=0xc0;}
            byte[] originalPcm=(byte[])samples.Clone();
            for(int i=0;i<3;i++)Assert(sync.FitPcm(samples,1920,88*192)==1920&&System.Linq.Enumerable.SequenceEqual(originalPcm,samples),"short bursts retain every PCM byte "+i);
            int fitted=sync.FitPcm(samples,1920,88*192);
            Assert(fitted<1920&&fitted%4==0&&BitConverter.ToInt16(samples,904)==16384&&BitConverter.ToInt16(samples,906)==-16384,
                   "stereo overlap matching keeps polarity and frame boundaries");
            Assert(sync.FitPcm(samples,1920,101*192)>0&&sync.FitPcm(samples,1920,30*192)==1920,"bounded recovery without dropping a whole PCM block");
            sync.Reset();Assert(!sync.Flush&&sync.TargetMs==9,"new stream starts without drift");
            double queued=0;bool started=false;int stalls=0;long lastArrival=0;
            for(int i=0;i<6000;i++){
                long arrival=1000000+(i/3)*30000+(i%3)*150;
                if(started)queued=Math.Max(0,queued-(arrival-lastArrival)*ratio/1000.0);
                ratio=sync.Ratio(500000+i*10000,arrival,(int)(192*queued),started);
                if(sync.Refill||sync.Flush)stalls++;
                queued+=10;if(queued*192>=sync.StartBytes)started=true;
                lastArrival=arrival;
            }
            Assert(stalls==0&&started&&queued<100,"60 seconds of 30 ms audio bursts without simulated underflow or flush");
            sync.Reset();queued=0;started=false;stalls=0;
            for(int i=0;i<6000;i++){
                if(started)queued=Math.Max(0,queued-9.05*ratio);
                ratio=sync.Ratio(1000000+i*10000,2000000+i*9050,(int)(192*queued),started);
                if(sync.Refill||sync.Flush)stalls++;
                int n=sync.FitPcm(samples,1920,(int)(192*queued));
                if(n<=0)throw new Exception("skipped PCM");queued+=n/192.0;if(queued*192>=sync.StartBytes)started=true;
            }
            Assert(stalls==0&&sync.Shortened>0&&queued<100,"catch-up clock stays bounded with no block skips or queue resets");
            Assert(Receiver.Wired("USB:emulator-5582")&&!Receiver.Wired("192.168.0.1")&&Receiver.SafeSerial("abc-123_4")&&!Receiver.SafeSerial("-d")&&!Receiver.SafeSerial("foo bar"),"USB selector validation");
            Assert(Receiver.DelayFor(0)==500&&Receiver.DelayFor(1)==1000&&Receiver.DelayFor(6)==6000&&Receiver.DelayFor(100)==6000,"bounded exponential retry");
            Assert(StreamOptions.Args(av1,true).Contains(",mc-wired=1")&&!StreamOptions.Args(av1).Contains("mc-wired")&&StreamOptions.Args(av1,true).Contains("--hwdec=d3d11va"),"wired bypasses Wi-Fi signals only");
            Assert(StreamOptions.Args(av1,true).Contains("--no-power-on")&&StreamOptions.Args(StreamOptions.Levels[0]).Contains("--no-power-on"),"both ADB transports disable power-on");
            Assert(StreamOptions.Levels.Length==5,"five profiles");
            string[] presets={"720,30,8","720,60,20","1080,60,20","1440,60,100","0,60,100"};
            for(int n=0;n<5;n++){
                Assert(StreamOptions.Levels[n].StartsWith(presets[n]+",")&&StreamOptions.Native(StreamOptions.Levels[n])==StreamOptions.Levels[n],"profile saved "+n);
                string flags=StreamOptions.Args(StreamOptions.Levels[n]);
                Assert(flags.Contains("--no-downsize-on-error")&&flags.Contains("--hwdec=d3d11va")&&
                    (n==4?!flags.Contains("--max-size"):flags.Contains("--max-size="+presets[n].Split(',')[0])),"pixel profile "+n);
            }
            Assert(!StreamOptions.Valid("0,30,8,h264 --bad,0,1,0,0"),"reject non-enumerated option");
            Assert(Receiver.Endpoint("adb-abc\t_adb-tls-connect._tcp\t192.168.1.2:44321","192.168.1.2","connect")=="44321","mDNS port");
            using(var c=new TcpClient("127.0.0.1",Receiver.Port))
            using(var s=new SslStream(c.GetStream(),false,(a,b,d,e)=>true)){
                s.AuthenticateAsClient("MashiroCast",null,System.Security.Authentication.SslProtocols.Tls12,false);
                var reader=new StreamReader(s);
                var w=new StreamWriter(s,new UTF8Encoding(false));w.AutoFlush=true;
                Assert(reader.ReadLine().StartsWith("MC1"),"TLS hello");
                var prefix=new String('A',64)+"\t"+Convert.ToBase64String(Encoding.UTF8.GetBytes("我的手机"))+"\t";
                w.WriteLine(prefix+"START\t-");
                Assert(reader.ReadLine().StartsWith("WAIT")&&!r.busy,"before permission");
                lock(r)r.Approve();
                w.WriteLine(prefix+"SET\t"+StreamOptions.Levels[0]);
                Assert(reader.ReadLine().Contains(StreamOptions.Levels[0]),"phone to PC");
                foreach(string preset in StreamOptions.Levels){
                    w.WriteLine(prefix+"SET\t"+preset);
                    Assert(reader.ReadLine().Contains(preset),"sync "+preset);
                }
                w.WriteLine(prefix+"SET_ADB\t"+av1);
                var adb=reader.ReadLine().Split('\t');
                Assert(adb.Length==7&&adb[4]==av1&&adb[1]==StreamOptions.Levels[4],"ADB only AV1 sync");
                w.WriteLine(prefix+"SET_SHARE\t720,30,8,h264,0,1,0,0");
                var both=reader.ReadLine().Split('\t');
                Assert(both[1]=="720,30,8,h264,0,1,0,0"&&both[4]==av1,"independent hardware policy");
                foreach(string mode in new[]{"0","1","2","4"}){
                    string setting="1080,60,20,auto,0,1,0,0,"+mode;
                    w.WriteLine(prefix+"SET_SHARE\t"+setting);
                    Assert(reader.ReadLine().Split('\t')[1]==setting&&r.adbConfig==av1,"split stream sync "+mode);
                }
                w.WriteLine(prefix+"SET_SHARE\t"+av1+",3");
                Assert(reader.ReadLine()=="INVALID","reject invalid partition count");
                w.WriteLine(prefix+"SET_ADB\t"+av1+",2");
                Assert(reader.ReadLine()=="INVALID","ADB is single-stream only");
                w.WriteLine(prefix+"SET_ADB\tbad");
                Assert(reader.ReadLine()=="INVALID"&&r.adbConfig==av1,"invalid profile isolation");
                lock(r){r.config=StreamOptions.Levels[4];r.Save();}
                w.WriteLine(prefix+"GET\t-");
                Assert(reader.ReadLine().Contains(StreamOptions.Levels[4]),"PC to phone");
                w.WriteLine(prefix+"START\t-");
                var answer=reader.ReadLine();
                for(int i=0;i<50&&answer.Contains("STARTING");i++){
                    Thread.Sleep(20);w.WriteLine(prefix+"GET\t-");answer=reader.ReadLine();
                }
                Assert(answer.Contains("ASK-")&&r.busy&&!r.allowAdb,"ordinary casting requires Android consent only");
                w.WriteLine(prefix+"GET\tV2:h264");
                var route=reader.ReadLine().Split('\t');
                Assert(route[5]=="SHARE"&&route[6]=="1"&&route[4]==av1,"fallback uses shared audio only");
                w.WriteLine(prefix+"SET_SHARE\t720,30,8,h264,0,0,0,0");
                Assert(reader.ReadLine().Split('\t')[6]=="1","consent snapshot unaffected by edits");
                lock(r)r.StoreProfile(false,StreamOptions.Levels[4]);
                w.WriteLine(prefix+"STOP\t-");
                Assert(reader.ReadLine().Contains("IDLE")&&!r.running,"cancel pending projection");
                lock(r){
                    r.config="0,60,20,h264,0,1,0,0";r.Cast();
                    Assert(r.busy&&!r.allowAdb,"check authorized devices even with control enabled");
                    r.Stop();
                    r.config=StreamOptions.Levels[4];
                }
                string draftShare="720,30,8,h264,0,0,2,1,2",draftAdb="1080,90,100,h265,0,0,1,0";
                string prefsBefore=r.config+"|"+r.adbConfig;
                Assert(StreamOptions.Args(draftShare).Contains("--window-borderless")&&StreamOptions.Args(draftShare).Contains("--no-window-aspect-ratio-lock")&&!StreamOptions.Args(draftShare).Contains("--fullscreen"),"borderless uses desktop rectangle");
                Assert(StreamOptions.Args(draftAdb).Contains("--fullscreen")&&!StreamOptions.Args(av1).Contains("--fullscreen")&&!StreamOptions.Args(av1).Contains("--window-borderless"),"fullscreen and normal window flags");
                w.WriteLine(prefix+"START3\tV3:h264:"+draftShare+":"+draftAdb+",2");
                Assert(reader.ReadLine()=="INVALID"&&!r.busy,"reject invalid launch without changing state");
                r.SavePlayback(headset);
                w.WriteLine(prefix+"START3\tV3:h265:"+draftShare+":"+draftAdb);
                var phone=reader.ReadLine().Split('\t');
                for(int i=0;i<50&&phone[2]=="STARTING";i++){
                    Thread.Sleep(10);w.WriteLine(prefix+"GET\tV3:h264");phone=reader.ReadLine().Split('\t');
                }
                Assert(phone.Length==8&&phone[2].StartsWith("ASK-")&&phone[6]=="0"&&phone[7].Contains("未开启 ADB"),"fallback announcement and initiating audio policy");
                Assert(r.ActiveShare==draftShare&&r.sessionSettings.Adb==draftAdb&&r.sessionSettings.Hint=="h265","phone draft snapshots for both routes");
                Assert(prefsBefore==r.config+"|"+r.adbConfig,"one-off launch leaves saved profiles intact");
                w.WriteLine(prefix+"CLOCK5\tstale");Assert(reader.ReadLine()=="STOP","stale clock probe");
                w.WriteLine(prefix+"CLOCK5\t"+phone[2].Substring(4));Assert(reader.ReadLine().StartsWith("TIME5\t"),"clock probe for the active projection");
                r.SavePlayback(projector);
                Assert(r.sessionPlayback==headset,"phone launch keeps Windows calibration through fallback and edits");
                w.WriteLine(prefix+"SHARE_SOUND\tstale:1");reader.ReadLine();
                Assert(r.ActiveShare==draftShare,"reject stale audio choice");
                w.WriteLine(prefix+"SHARE_SOUND\t"+phone[2].Substring(4)+":1");reader.ReadLine();
                Assert(r.SessionProfile(false)==StreamOptions.WithAudio(draftShare,"1")&&prefsBefore==r.config+"|"+r.adbConfig,"temporary audio choice is bound to current consent");
                int warning=r.fallbackEvent;
                w.WriteLine(prefix+"GET\tV3:h264");reader.ReadLine();
                Assert(r.fallbackEvent==warning,"warning raised once per transition");
                w.WriteLine(prefix+"TOGGLE3\tV3:h264:"+draftShare+":"+draftAdb);
                Assert(reader.ReadLine().Contains("IDLE")&&r.sessionSettings==null,"tile stops without leaking session");
                lock(r){
                    r.Cast(false,new CastSettings(draftShare,draftAdb));
                    r.config=StreamOptions.Levels[0];r.adbConfig=StreamOptions.Levels[1];
                }
                for(int i=0;i<50;i++){
                    Thread.Sleep(10);w.WriteLine(prefix+"GET\tV3:h264");
                    if(reader.ReadLine().Contains("ASK-"))break;
                }
                Assert(r.ActiveShare==draftShare&&r.sessionSettings.Adb==draftAdb,"desktop draft survives concurrent sync and fallback");
                Assert(r.sessionPlayback==projector,"next desktop cast adopts new local calibration");
                r.SavePlayback(new Playback());
                w.WriteLine(prefix+"GET4\tV3:h265");
                var live=reader.ReadLine().Split('\t');
                Assert(live.Length==10&&live[1]==r.config&&live[4]==r.adbConfig&&live[8]==draftShare&&live[9]==draftAdb,"live details are separate from saved settings");
                w.WriteLine(prefix+"GET\tV3:h265");
                Assert(reader.ReadLine().Split('\t').Length==8,"old phone still receives original response");
                lock(r){r.Stop();r.config=StreamOptions.Levels[4];r.adbConfig=av1;}
                w.WriteLine(prefix+"SAVE_ADB\t"+StreamOptions.WithAudio(av1,"2"));
                var savedAudio=reader.ReadLine().Split('\t');
                Assert(savedAudio[4].Split(',')[4]=="2"&&savedAudio[1].Split(',')[4]=="2"&&savedAudio[1].StartsWith("0,60,100,auto"),"shared audio save preserves independent video");
                lock(r){r.StoreProfile(false,StreamOptions.Levels[4]);r.StoreProfile(true,av1);}
                lock(r)r.TestInterruptedShare();
                w.WriteLine(prefix+"GET\tV2");
                Assert(reader.ReadLine().Split('\t')[2]=="RETRY"&&r.busy&&!r.running,"lost share never re-prompts for consent");
                w.WriteLine(prefix+"STOP\t-");
                Assert(reader.ReadLine().Contains("IDLE")&&!r.busy,"cancel pending shared stream");
                int launches=0;
                lock(r){r.Locate=(host,port)=>{Interlocked.Increment(ref launches);return null;};r.TestInterruptedAdb();}
                w.WriteLine(prefix+"GET\tV2");
                Assert(reader.ReadLine().Split('\t')[2]=="RETRY","ADB retry on disconnect");
                w.WriteLine(prefix+"STOP\t-");
                Assert(reader.ReadLine().Contains("IDLE"),"ADB retry cancelled");
                Thread.Sleep(700);
                Assert(launches==0&&!r.running&&!r.busy,"cancelled backoff does not restart player");
                lock(r)r.TestInterruptedAdb(true);
                w.WriteLine(prefix+"GET4\tV2");var paused=reader.ReadLine().Split('\t');
                Assert(paused.Length==8&&paused[2]=="RETRY"&&paused[7].StartsWith("WAKE5-")&&r.AwaitingUnlock,"screen off waits for fresh unlock challenge");
                string challenge=paused[7].Substring(6);
                w.WriteLine(prefix+"RESUME5\tstale");
                Assert(reader.ReadLine()=="STOP"&&r.AwaitingUnlock&&launches==0,"unrelated wake cannot resume");
                w.WriteLine(prefix+"STOP\t-");reader.ReadLine();
                w.WriteLine(prefix+"RESUME5\t"+challenge);
                Assert(reader.ReadLine()=="STOP"&&!r.AwaitingUnlock&&!r.busy,"cancel overrides a delayed unlock");
                lock(r)r.TestInterruptedAdb(true);
                w.WriteLine(prefix+"GET4\tV3:h264");paused=reader.ReadLine().Split('\t');
                string currentWake=paused[7].Substring(6);
                Assert(currentWake!=challenge&&paused.Length==10&&paused[9]==r.sessionSettings.Adb,"paused foreground holds original stream snapshot with new challenge");
                lock(r)r.TestExpiry();
                w.WriteLine(prefix+"RESUME5\t"+currentWake);
                Assert(reader.ReadLine()=="STOP"&&!r.busy&&launches==0,"late unlock cannot revive expired cast");
                lock(r)r.TestInterruptedAdb(true,"");
                Assert(!r.busy&&!r.AwaitingUnlock,"unknown ADB device cannot auto-resume");
                lock(r)r.TestInterruptedAdb(true);
                w.WriteLine(prefix+"GET4\tV2");currentWake=reader.ReadLine().Split('\t')[7].Substring(6);
                var retained=r.sessionSettings;
                w.WriteLine(prefix+"RESUME5\t"+currentWake);
                Assert(reader.ReadLine()=="OK"&&r.busy&&!r.AwaitingUnlock&&r.sessionSettings==retained,"valid unlock resumes original session only");
                w.WriteLine(prefix+"RESUME5\t"+currentWake);
                Assert(reader.ReadLine()=="STOP","duplicate unlock cannot launch twice");
                for(int i=0;i<25&&launches==0;i++)Thread.Sleep(10);
                Assert(launches==1,"one reconnect attempt per unlock");
                r.DesktopState(false,true);r.DesktopState(true,true);r.DesktopState(true,false);
                w.WriteLine(prefix+"START\t-");
                Assert(reader.ReadLine().Contains("IDLE")&&r.DesktopBlocked&&!r.busy&&!r.running,"PC resume while locked blocks new capture");
                r.DesktopState(false,false);Thread.Sleep(600);
                Assert(!r.DesktopBlocked&&!r.busy&&launches==1,"unlock does not auto-start after PC lock or suspend");
                lock(r)r.TestInterruptedShare();
                string oldNonce=r.TestNonce;
                w.WriteLine(prefix+"END5\t"+oldNonce+":lock");
                Assert(reader.ReadLine()=="OK"&&!r.busy&&r.status.Contains("锁屏"),"phone lock cancels a disconnected projection");
                lock(r)r.TestInterruptedShare();
                w.WriteLine(prefix+"END5\t"+oldNonce+":lock");
                Assert(reader.ReadLine()=="OK"&&r.busy&&oldNonce!=r.TestNonce,"late projection close cannot end newer consent");
                lock(r)r.Stop();
                w.WriteLine(new String('B',64)+prefix.Substring(64)+"STOP\t-");
                Assert(reader.ReadLine()=="BUSY","unknown token refused");
            }
            using(var app=new App(r)){
                app.StartPosition=FormStartPosition.Manual;app.Location=new Point(-10000,-10000);app.Show();Application.DoEvents();
                using(var bmp=new Bitmap(app.Width,app.Height)){app.DrawToBitmap(bmp,new Rectangle(0,0,app.Width,app.Height));bmp.Save("build/window.png");}
                string originalRoute=r.route;
                bool originalRunning=r.running,originalBusy=r.busy;
                r.route="无线 ADB";r.running=true;r.busy=false;
                Assert(!app.FileButtonReady(),"ADB without control hides the file panel");
                using(var controlSession=PhoneFiles.Prepare("1080,60,20,h264,1,1,0,0","demo",false,new System.Diagnostics.ProcessStartInfo{UseShellExecute=false})){
                    r.files=controlSession;
                    Assert(app.FileButtonReady(),"controlled ADB shows the file panel");
                    r.route="系统共享";
                    Assert(!app.FileButtonReady(),"system projection cannot expose files even with stale ADB state");
                    r.route="USB ADB";
                    Assert(app.FileButtonReady(),"controlled USB shows the same file entry");
                    app.FileEventForTest(controlSession);
                    r.files=null;controlSession.Dispose();
                    Application.DoEvents();
                    Assert(!app.HasFilePanel&&!app.FileButtonReady(),"queued action after disconnect cannot reopen a previous phone");
                }
                r.route=originalRoute;r.running=originalRunning;r.busy=originalBusy;
                string oldStatus=r.status;
                r.busy=true;r.status="正在连接…";
                Assert(app.TestBorder(),"connection perimeter appears during handshake");
                foreach(Control child in app.Controls)if(child is Label){
                    if(child.Text==Environment.MachineName)child.Text="工作电脑";
                    if(child.Text.StartsWith("本机 IP"))child.Text="本机 IP   192.168.1.10";
                }
                int frames=Environment.GetEnvironmentVariable("MC_CAPTURE_MOTION")=="1"?48:1;
                Directory.CreateDirectory("build/motion");
                for(int phase=0;phase<frames;phase++){
                    app.previewPhase=phase/96.0;
                    using(var image=new Bitmap(app.Width,app.Height)){
                        app.DrawToBitmap(image,new Rectangle(0,0,app.Width,app.Height));
                        image.Save("build/motion/frame"+phase.ToString("D2")+".png");
                    }
                }
                app.previewPhase=null;
                r.running=true;
                Assert(!app.TestBorder()&&app.BorderReleased,"connected state releases perimeter graphics and timer");
                r.running=false;
                Assert(app.TestBorder(),"reconnecting restores perimeter");
                app.Hide();
                Assert(!app.TestBorder()&&app.BorderReleased,"tray mode stops perimeter timer");
                app.Show();r.busy=false;r.status=oldStatus;
                Assert(!app.TestBorder()&&app.BorderReleased,"cancelled handshake clears border");
                using(var clockDialog=new System.Windows.Forms.Timer{Interval=220}){
                    clockDialog.Tick+=(sender,e)=>{
                        var d=Form.ActiveForm as SurfaceDialog;
                        if(d==null)foreach(Form open in Application.OpenForms)if(open is SurfaceDialog){d=(SurfaceDialog)open;break;}
                        if(d==null)return;
                        clockDialog.Stop();
                        using(var img=new Bitmap(d.Width,d.Height)){d.DrawToBitmap(img,d.ClientRectangle);img.Save("build/sync.png");}
                        foreach(Control toggle in d.Controls)if(toggle is Slider)((Slider)toggle).Checked=true;
                        foreach(Control card in d.Controls)foreach(Control field in card.Controls)
                            if(field is OptionWheel)((OptionWheel)field).ScrollBy(-120);
                        ((Button)d.AcceptButton).PerformClick();
                    };
                    clockDialog.Start();app.PlaybackSettings();
                    Assert(r.playback.Offset==5&&r.playback.Extra==10&&r.playback.Exclusive,"sync dialog wheels, exclusive selection, save and close");
                    r.SavePlayback(new Playback());
                }
                var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var more=app.Controls.Find("wheel1",true)[0];
                Assert(!more.Visible&&app.Controls.Find("wheel4",true)[0].Visible,"home keeps only the audio choice beside the quality slider");
                var soundSetting=app.Controls.Find("wheel4",true)[0];
                var help=soundSetting.Parent.Controls.OfType<Label>().Single(b=>b.Text=="仅电脑播放需连接 ADB");
                Assert(help.Visible&&help.Top>=soundSetting.Bottom&&help.Bottom<=help.Parent.Height,"computer-only ADB requirement visible before choosing audio");
                using(var bmp=new Bitmap(app.Width,app.Height)){app.DrawToBitmap(bmp,new Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save("build/home.png");}
                var showMore=more.Parent.Parent.Controls.OfType<Button>().Single(b=>b.Text=="更多设置");
                showMore.PerformClick();
                using(var image=new Bitmap(app.Width,app.Height)){app.DrawToBitmap(image,new Rectangle(0,0,image.Width,image.Height));image.Save("build/advanced.png");}
                Assert(more.Visible&&!soundSetting.Visible&&!help.Visible,"advanced settings expand in place");
                var wheel=(OptionWheel)more;
                var type=wheel.GetType();
                int forms=Application.OpenForms.Count;
                wheel.ScrollBy(-60);Assert(wheel.Value==2,"partial wheel delta accumulated");
                type.GetMethod("OnMouseWheel",flags).Invoke(wheel,new object[]{new MouseEventArgs(MouseButtons.None,0,0,0,-60)});
                Assert(wheel.Value==3&&app.Snapshot().Share.Split(',')[1]=="90","direct wheel updates launch snapshot");
                type.GetMethod("OnKeyDown",flags).Invoke(wheel,new object[]{new KeyEventArgs(Keys.End)});
                Assert(wheel.Value==4,"wheel keyboard upper bound");
                wheel.ScrollBy(-120);
                Assert(wheel.Value==0&&app.Snapshot().Share.Split(',')[1]=="30","120 wraps forward to 30 FPS");
                wheel.ScrollBy(120);
                Assert(wheel.Value==4&&app.Snapshot().Share.Split(',')[1]=="120","30 wraps backward to 120 FPS");
                wheel.ScrollBy(240);
                Thread.Sleep(200);Application.DoEvents();
                foreach(string ev in new[]{"OnMouseDown","OnMouseMove","OnMouseUp"})
                    type.GetMethod(ev,flags).Invoke(wheel,new object[]{new MouseEventArgs(MouseButtons.Left,1,50,ev=="OnMouseDown"?40:68,0)});
                Assert(wheel.Value==1&&app.Snapshot().Share.Split(',')[1]=="45","dragging down selects previous frame rate");
                foreach(int k in new[]{2,3,4,6,8}){
                    var field=(OptionWheel)app.Controls.Find("wheel"+k,true)[0];
                    int before=field.Value;
                    field.ScrollBy(before==0?-120:120);
                    var snapshot=app.Snapshot();
                    Assert(before!=field.Value&&StreamOptions.Valid(snapshot.Share)&&
                           (k!=4||snapshot.Share.Split(',')[4]==snapshot.Adb.Split(',')[4]),"inline option "+k);
                }
                Assert(Application.OpenForms.Count==forms&&r.config==StreamOptions.Levels[4],"no modal or implicit save during inline editing");
                var editingSnapshot=app.Snapshot();
                string originalShare=r.config,originalAdb=r.adbConfig;
                var session=new CastSettings("720,30,8,av1,0,0,1,1,4","1440,90,100,h265,0,0,2,0");
                r.busy=true;r.sessionSettings=session;r.route="USB ADB";r.NotifySession();Application.DoEvents();
                Assert(wheel.Live&&wheel.Moving,"active selection is tinted and animates");
                var audioWheel=(OptionWheel)app.Controls.Find("wheel4",true)[0];
                Assert(wheel.Value==3&&audioWheel.Value==0&&!wheel.Enabled&&app.Snapshot().Adb==session.Adb,"ADB follows live settings before timer including sound");
                foreach(Control child in app.Controls)if(child is Pill&&child.Text=="设置下次投屏")((Pill)child).PerformClick();
                Assert(wheel.Enabled&&app.Snapshot().Share==editingSnapshot.Share,"edit next session without disturbing current stream");
                foreach(Control child in app.Controls)if(child is Pill&&child.Text=="返回本次")((Pill)child).PerformClick();
                Assert(!wheel.Enabled&&wheel.Value==3,"live panel can be reopened");
                r.route="系统共享";r.ShowShareForTest();Application.DoEvents();
                Assert(wheel.Value==0&&((OptionWheel)app.Controls.Find("wheel8",true)[0]).Value==3,"share fallback reflects initiator split and FPS");
                r.Stop();Application.DoEvents();
                Assert(wheel.Enabled&&app.Snapshot().Share==editingSnapshot.Share&&r.config==originalShare&&r.adbConfig==originalAdb,"disconnect preserves unsaved draft and saved profiles");
                foreach(var key in new[]{"ADB","自动"}){
                    foreach(Control child in app.Controls)if(child is Pill&&child.Text==key)((Pill)child).PerformClick();
                    Application.DoEvents();
                    Assert(app.Controls.Find("wheel8",true)[0].Visible==(key=="自动"),"partition availability on "+key);
                }
                Assert(app.Snapshot().Share==editingSnapshot.Share,"switching profiles keeps wheel drafts");
                foreach(Control child in app.Controls)if(child is Pill&&child.Text=="撤销更改")((Pill)child).PerformClick();
                Assert(app.Snapshot().Share==r.config,"undo restores all inline selections");
                var original=r.SavedSettings();
                var commit=app.Controls.OfType<Pill>().Single(b=>b.Text=="已保存");
                foreach(string ev in new[]{"OnMouseDown","OnMouseUp"})
                    type.GetMethod(ev,flags).Invoke(wheel,new object[]{new MouseEventArgs(MouseButtons.Left,1,wheel.Width-12,20,0)});
                Assert(wheel.Value==4&&app.Snapshot().Share.Split(',')[1]=="120","clicking a frame rate edits the shared-screen profile");
                app.Controls.OfType<Pill>().Single(b=>b.Text=="ADB").PerformClick();
                wheel.ScrollBy(120);
                var both=app.Snapshot();
                Assert(commit.Enabled&&commit.Text=="保存设置"&&both.Adb!=original.Adb&&both.Share!=original.Share,"two edited profiles pending one explicit save");
                commit.PerformClick();
                Assert(r.config==both.Share&&r.adbConfig==both.Adb&&!commit.Enabled,"one save commits both profiles");
                r.busy=true;r.sessionSettings=session;r.route="USB ADB";r.NotifySession();Application.DoEvents();
                commit.PerformClick();wheel.ScrollBy(-120);
                var nextCast=app.Snapshot();commit.PerformClick();
                Assert(r.adbConfig==nextCast.Adb&&r.adbConfig!=both.Adb&&r.sessionSettings==session&&r.SessionProfile(true)==session.Adb,"saving next settings leaves active stream untouched");
                r.Stop();Application.DoEvents();
                Assert(wheel.Enabled&&commit.Text=="已保存"&&!app.Controls.OfType<Pill>().Any(b=>b.Visible&&b.Text=="返回本次"),"ending a session exits next-session editing");
                r.StoreDrafts(original);r.NotifySession();Application.DoEvents();
                app.Controls.OfType<Pill>().Single(b=>b.Text=="自动").PerformClick();
                for(int i=0;i<24;i++){
                    using(var pop=new SurfaceDialog("测试",328,226)){
                        pop.StartPosition=FormStartPosition.Manual;pop.Location=new Point(-10000,-10000);
                        if(i%4<2){
                            pop.Show(app);
                            if(i%4==1)Application.DoEvents();
                        }else{
                            bool ok=i%4==2;
                            pop.Shown+=(s,e)=>pop.DialogResult=ok?DialogResult.OK:DialogResult.Cancel;
                            if(pop.ShowDialog(app)!=(ok?DialogResult.OK:DialogResult.Cancel))throw new Exception("dialog result");
                        }
                    }
                    Thread.Sleep(22);Application.DoEvents();
                    if(uiFailure!=null)throw new Exception("late dialog callback",uiFailure);
                }
                Thread.Sleep(180);Application.DoEvents();
                Assert(app.Font.FontFamily.Name=="Mashiro Rounded","bundled rounded font loaded");
                Assert(uiFailure==null,"rapid dialog disposal, confirm and cancel during animated entry");
                foreach(float factor in new[]{1.25f,1.2f}){
                    app.Scale(new SizeF(factor,factor));
                    Application.DoEvents();
                    foreach(int k in new[]{1,2,3,4,6,8}){
                        var w=app.Controls.Find("wheel"+k,true)[0];
                        using(var testFont=new Font(w.Font.FontFamily,w.Height*.177f,FontStyle.Bold,GraphicsUnit.Pixel))
                        if(w.Left<0||w.Right>w.Parent.Width||w.Bottom>w.Parent.Height||
                           TextRenderer.MeasureText("全屏窗口化",testFont).Width>w.Width)
                            throw new Exception("scaled wheel overflow "+k+" "+w.Bounds+" parent "+w.Parent.Bounds);
                    }
                    Assert(true,"wheel bounds at "+(factor>1.22f?"125%":"150%")+" layout scale");
                }
                using(var signal=new AutoResetEvent(false)){
                    app.EnableTray(signal);
                    app.Close();Application.DoEvents();
                    Assert(!app.Visible&&!app.IsDisposed,"X hides to tray");
                    signal.Set();
                    for(int i=0;i<40&&!app.Visible;i++){Thread.Sleep(20);Application.DoEvents();}
                    Assert(app.Visible,"second invocation activates existing window");
                    app.Close();Application.DoEvents();app.ExitFromTray();Application.DoEvents();
                    Assert(app.IsDisposed,"explicit tray exit closes the window");
                }
                using(var setup=new Setup(r)){
                    setup.StartPosition=FormStartPosition.Manual;setup.Location=new Point(-10000,-10000);setup.Show();Application.DoEvents();
                    using(var bmp=new Bitmap(setup.Width,setup.Height)){setup.DrawToBitmap(bmp,new Rectangle(0,0,setup.Width,setup.Height));bmp.Save("build/setup.png");}
                }
            }
        }
        Application.DoEvents();
        if(uiFailure!=null)throw new Exception("UI thread failure",uiFailure);
        for(int i=0;i<4;i++)using(var reopen=new Receiver(dir,engine)){
            reopen.Start(true);
            Assert(reopen.ListeningPort==Receiver.Port,"immediate restart "+i);
        }
        string people=Path.Combine(dir,"devices");
        string alice=new string('A',64)+"\t"+Convert.ToBase64String(Encoding.UTF8.GetBytes("手机 A"))+"\t";
        string bob=new string('B',64)+"\t"+Convert.ToBase64String(Encoding.UTF8.GetBytes("手机 B"))+"\t";
        string hostA="192.168.1.2",hostB="192.168.1.3",poll="GET\tV3:h265";
        using(var many=new Receiver(people,engine)){
            many.Handle(alice+poll,hostA);many.Approve();
            Assert(many.Handle(bob+poll,hostB).StartsWith("WAIT")&&many.name=="手机 A","second phone may request without changing active phone");
            many.running=true;
            Assert(!many.SelectPhone(many.pendingKey,true)&&many.Handle(bob+"STOP\t-",hostB)=="OCCUPIED"&&many.running,"new phone cannot interrupt a cast");
            many.running=false;many.Approve();
            Assert(many.name=="手机 B"&&many.Phones().Length==2,"explicit approval selects B and keeps A");
            Assert(many.Handle(alice+"SAVE_SHARE\t"+StreamOptions.Levels[0],hostA)=="STANDBY"&&many.config!=StreamOptions.Levels[0],"inactive phone cannot overwrite settings");
            many.busy=true;
            Assert(many.Handle(alice+"CLAIM\tV3:h265",hostA)=="OCCUPIED"&&many.name=="手机 B","trusted peer cannot take over a busy connection");
            many.busy=false;
            Assert(many.Handle(alice+"CLAIM\tV3:h265",hostA).StartsWith("OK")&&many.name=="手机 A","explicit switch back without re-pairing");
        }
        using(var many=new Receiver(people,engine)){
            Assert(many.Phones().Length==2&&!many.Online,"paired list persisted without phantom presence");
            Assert(many.Handle(bob+poll,hostB)=="STANDBY"&&many.Handle(bob+"CLAIM\tV3:h265",hostB).StartsWith("OK"),"reconnect paired B after restart");
            many.Forget();
            Assert(many.Phones().Length==1&&many.Handle(alice+poll,hostA)=="STANDBY"&&many.Handle(bob+poll,hostB).StartsWith("WAIT"),"forget B only");
        }
        using(var restored=new Receiver(dir,engine)){
            restored.Start(true);
            Assert(restored.config==StreamOptions.Levels[4]&&restored.name=="我的手机"&&restored.adbConfig=="0,60,20,av1,0,1,0,0","both profiles survive restart");
            restored.Forget();
            Assert(restored.adbConfig.Split(',')[5]=="0","forget clears remote control");
        }
    }catch(Exception e){Console.WriteLine(e.GetType()+" "+e.Message+" "+e.InnerException);Environment.ExitCode=1;}}
}



