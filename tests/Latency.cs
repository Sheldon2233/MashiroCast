using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;

partial class Receiver {
    public bool SoundPrepared(){lock(this)return soundReady!=null&&soundReady.Task.IsCompleted&&soundReady.Task.Result;}
}

// Test only: same-host Stopwatch uses a shared QPC clock in the sender and playback processes.
class Latency {
    [System.Runtime.InteropServices.DllImport("winmm")]static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm")]static extern uint timeEndPeriod(uint ms);
    public static readonly List<long> Presented=new List<long>();
    public static readonly List<long> Heard=new List<long>();
    static readonly List<long[]> Trace=new List<long[]>();
    public static void Record(string line){
        long[] row=line.Split(' ').Skip(1).Select(long.Parse).ToArray();
        lock(Presented){Trace.Add(row);Presented.Add(row[0]);}
    }
    static void Breakdown(long[] sent,long freq){
        lock(Presented){
            if(Trace.Count!=sent.Length)throw new IOException("Missing timing records");
            // Consecutive intervals add to the time from simulated capture to
            // Present. NVAPI occurs afterwards and is reported separately.
            string[] names={"source","TLS+pipe","queue","decode+upload","sync+pace","draw","present","NVAPI-after"};
            for(int k=0;k<names.Length;k++){
                var d=Trace.Select((p,i)=>(k==0?ToUs(sent[i],freq)-p[1]:k==1?p[2]-ToUs(sent[i],freq):p[k+1]-p[k])/1000.0).OrderBy(v=>v).ToArray();
                if(d.First()<0)throw new IOException("Non-monotonic trace: "+names[k]);
                Console.WriteLine("STAGE {0} ms mean {1:0.000} p50 {2:0.000} p95 {3:0.000} max {4:0.000}",
                    names[k],d.Average(),d[d.Length/2],d[(int)Math.Ceiling(d.Length*.95)-1],d.Last());
            }
        }
    }
    static bool audio,quick,exclusive,separate,stable,longRun;
    static int stallMs,workers;
    static volatile bool finish;
    static int audioFaults;
    public static void SignalAudioFault(){Interlocked.Exchange(ref audioFaults,1);}
    public static void SampleOutput(string line) {
        string[] f=line.Split(' ');
        if(f.Length<8)throw new IOException("Invalid device counters");
        if(f[3]!="0"||f[4]!="0"||f[5]!="0")SignalAudioFault();
    }
    // Use the same separate TLS connection and anonymous pipe as the APK.
    static SslStream AudioSocket(int port,string token,string nonce){
        var client=new TcpClient("127.0.0.1",port){ NoDelay=true, SendTimeout=2000, ReceiveTimeout=3000 };
        var stream=new SslStream(client.GetStream(),false,(a,b,d,e)=>true);
        try{
            stream.AuthenticateAsClient("MashiroCast",null,System.Security.Authentication.SslProtocols.Tls12,false);
            var input=new StreamReader(stream);
            var writer=new StreamWriter(stream,new UTF8Encoding(false)){AutoFlush=true};
            input.ReadLine();
            writer.WriteLine(token+"AUDIO4\t"+nonce);
            if(input.ReadLine()!="PCM")throw new IOException("PCM socket not ready");
            return stream;
        }catch{stream.Dispose();client.Close();throw;}
    }
    static int transitMs,jitterMs,mixerFrames;
    static bool rotate;
    static long ToUs(long ticks,long freq){return ticks/freq*1000000+(ticks%freq)*1000000/freq;}
    static void Stamp(byte[] packet,long us){
        Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(us)),0,packet,5,8);
    }
    static void WaitTo(long tick,long freq){
        while(Stopwatch.GetTimestamp()<tick){
            if((tick-Stopwatch.GetTimestamp())*1000/freq>2)Thread.Sleep(1);
            else Thread.SpinWait(32);
        }
    }
    static byte[] Packet(int kind,byte[] data){
        var result=new byte[data.Length+5];
        result[0]=(byte)kind;
        Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(data.Length)),0,result,1,4);
        Buffer.BlockCopy(data,0,result,5,data.Length);
        return result;
    }
    static byte[][] Frames(int count,bool landscape=false){
        var src=File.ReadAllBytes("build/clip"+(landscape?"wide":count==1?"3200":count==2?"1600":"grid")+".h264");
        var start=new List<int>();
        for(int i=0;i<src.Length-4;i++)
            if(src[i]==0&&src[i+1]==0&&src[i+2]==0&&src[i+3]==1&&src[i+4]==9)start.Add(i);
        if(start.Count!=180)throw new IOException("Expected 180 access units");
        start.Add(src.Length);
        return Enumerable.Range(0,180).Select(i=>{
            int n=start[i+1]-start[i];
            int prefix=(count-1)*4;
            byte[] data=new byte[prefix+n*count];
            for(int k=0;k<count;k++){
                if(k<count-1)Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(n)),0,data,4*k,4);
                Buffer.BlockCopy(src,start[i],data,prefix+n*k,n);
            }
            byte[] timed=new byte[data.Length+8];Buffer.BlockCopy(data,0,timed,8,data.Length);
            return Packet(9,timed);
        }).ToArray();
    }
    static void Measure(int count,int rate){
        var units=Frames(count);
        var wide=rotate?Frames(1,true):null;
        var sent=new long[longRun?1080:360];long freq=Stopwatch.Frequency;
        using(var r=new Receiver(Path.Combine("build",Guid.NewGuid().ToString()),Path.GetFullPath("build/latency"))){
            r.SavePlayback(new Playback(stable?10:quick?0:5,0,exclusive));
            Console.WriteLine("Starting loopback");r.Start(true);r.Locate=(ip,port)=>null;
            r.config="0,"+rate+",100,auto,"+(audio?"1":"0")+",0,0,0";
            string token=new string('A',64)+"\tVGVzdA==\t";
            lock(r){r.Handle(token+"GET\t-","127.0.0.1");r.Approve();r.Cast();}
            string nonce="";
            for(int i=0;i<200&&nonce=="";i++){
                Thread.Sleep(10);
                lock(r){
                    var state=r.Handle(token+"GET\t-","127.0.0.1").Split('\t')[2];
                    if(state.StartsWith("ASK-"))nonce=state.Substring(4);
                }
            }
            if(nonce=="")throw new IOException("Missing nonce");
            using(var c=new TcpClient("127.0.0.1",r.ListeningPort))
            using(var s=new SslStream(c.GetStream(),false,(a,b,d,e)=>true)){
                c.NoDelay=true;c.SendBufferSize=256*1024;c.SendTimeout=4000;c.ReceiveTimeout=6000;
                s.AuthenticateAsClient("MashiroCast",null,System.Security.Authentication.SslProtocols.Tls12,false);
                var reader=new StreamReader(s);
                var w=new StreamWriter(s,new UTF8Encoding(false)){AutoFlush=true};
                reader.ReadLine();w.WriteLine(token+"DISPLAY\t"+nonce+":0:0");
                if(!reader.ReadLine().StartsWith("STREAM"))throw new IOException("No stream");
                lock(Presented){Presented.Clear();Trace.Clear();}
                lock(Heard)Heard.Clear();
                var fmt=Packet(1,new byte[]{1,1,(byte)rate,(byte)(count-1)});
                s.Write(fmt,0,fmt.Length);
                int samples=mixerFrames>0?mixerFrames:240;
                byte[] silence=Packet(10,new byte[8+samples*4]);
                if(audio){
                    // The viewer opens WASAPI before the independent capture pipe is ready.
                    if(!SpinWait.SpinUntil(()=>r.SoundPrepared(),3000))throw new IOException("No audio device");
                    // Warm the decoder BEFORE starting a continuous PCM timeline.
                    // Sending audio and then waiting for the first frame starves the device.
                }
                Stamp(units[0],0);s.Write(units[0],0,units[0].Length);
                if(!SpinWait.SpinUntil(()=>{lock(Presented)return Presented.Count==1;},6000))throw new IOException("No first frame");
                lock(Presented){Presented.Clear();Trace.Clear();}
                // The first post-warmup I-frame simulates a stalled channel. Decode it
                // for prediction but never present it, even if the queue is empty.
                Stamp(units[0],ToUs(Stopwatch.GetTimestamp(),freq)-140000);
                s.Write(units[0],0,units[0].Length);Thread.Sleep(80);
                lock(Presented)if(Presented.Count!=0)throw new IOException("Stale picture rendered");
                Console.WriteLine("Preparing audio transport");
                using(var pcmSocket=separate?AudioSocket(r.ListeningPort,token,nonce):null){
                long clock=Stopwatch.GetTimestamp()+(separate?freq/20:0);int packetIndex=0;
                long endLoad=clock+freq*(sent.Length-1)/rate+(rotate?freq*(sent.Length/60-1)*60/1000:0);
                for(int i=0;i<workers;i++){
                    new Thread(()=>{while(!finish&&Stopwatch.GetTimestamp()<endLoad)Thread.SpinWait(8000);})
                        {IsBackground=true,Name="bounded CPU load"}.Start();
                }
                long epoch=ToUs(clock,freq)-transitMs*1000;
                Console.WriteLine("Clocked timeline, artificial transit {0} ms, 140 ms stale picture suppressed, PCM {1}",transitMs,!audio?"off":stable?"stable":quick?"fast":"balanced");
                // With a real mixer batch the first sample predates delivery by
                // the duration of one batch. Keep audio running across rotations.
                Action<long> sendPcmUntil=until=>{
                    while(audio&&clock+freq*packetIndex*samples/48000<=until){
                        bool stall=stallMs>0 && packetIndex%37==6;
                        WaitTo(clock+freq*packetIndex*samples/48000+(stall?stallMs*freq/1000:0),freq);
                        Stamp(silence,epoch+((long)packetIndex*samples-mixerFrames)*1000/48);
                        packetIndex++;
                        if(separate)pcmSocket.Write(silence,1,silence.Length-1);
                        else s.Write(silence,0,silence.Length);
                    }
                };
                Exception audioFailure=null;
                Thread producer=null;
                if(separate){
                    long until=clock+freq*(sent.Length-1)/rate+(rotate?freq*(sent.Length/60-1)*60/1000:0)+freq/12;
                    producer=new Thread(()=>{
                        try{sendPcmUntil(until);}catch(Exception ex){audioFailure=ex;}
                    }){Priority=ThreadPriority.AboveNormal,IsBackground=true,Name="PCM test source"};
                    producer.Start();
                }
                for(int i=0;i<sent.Length;i++){
                    // A simulated source pauses video alone for 60 ms before
                    // each format change. The first new picture must be an IDR.
                    long freeze=rotate?i/60*60L:0;
                    long target=clock+freq*i/rate+freeze*freq/1000;
                    if(!separate)sendPcmUntil(target);
                    // Deterministic two-level delivery jitter, preserving source stamps.
                    WaitTo(target+(i%2)*jitterMs*freq/1000,freq);
                    if(rotate&&i>0&&i%60==0)s.Write(fmt,0,fmt.Length);
                    var data=(rotate&&i/60%2==1?wide:units)[i%180];
                    Stamp(data,epoch+1000000L*i/rate+freeze*1000);
                    sent[i]=Stopwatch.GetTimestamp();s.Write(data,0,data.Length);
                }
                if(separate){
                    if(!producer.Join(3000))throw new IOException("PCM producer stalled");
                    if(audioFailure!=null)throw new IOException("PCM producer",audioFailure);
                }else if(audio)sendPcmUntil(Stopwatch.GetTimestamp()+freq/12);
                if(!SpinWait.SpinUntil(()=>{lock(Presented)return Presented.Count==sent.Length;},5000))throw new IOException("Lost frames: "+Presented.Count);
                if(audio){
                    double[] pcm;
                    lock(Heard)pcm=Heard.Select(t=>t/1000.0).OrderBy(t=>t).ToArray();
                    if(longRun){
                        lock(Heard){
                            var tail=Heard.Skip(Heard.Count*2/3).Select(t=>t/1000.0).OrderBy(t=>t).ToArray();
                            if(tail.Length>0)Console.WriteLine("Last third PCM p50 {0:0.00} ms, p95 {1:0.00} ms",
                                    tail[tail.Length/2],tail[(int)Math.Ceiling(tail.Length*.95)-1]);
                        }
                    }
                    if(pcm.Length<100)throw new IOException("Missing audio clock samples");
                    Console.WriteLine("PCM clock {0} samples p50 {1:0.00} ms, p95 {2:0.00} ms, max {3:0.00} ms",
                        pcm.Length,pcm[pcm.Length/2],pcm[(int)Math.Ceiling(pcm.Length*.95)-1],pcm.Last());
                    if(pcm.First()<0||pcm.Last()>=100)throw new IOException("Audio playout deadline missed");
                    string stats=r.soundStats;
                    Console.WriteLine("Final audio counters "+stats);
                    if(stats.Length==0||stats.Split(' ')[4]=="0")throw new IOException("No synchronized output");
                }
                Breakdown(sent,freq);
                var ms=Presented.Select((p,i)=>(ToUs(p,freq)-epoch-1000000L*i/rate-(rotate?i/60*60000L:0))/1000.0).OrderBy(x=>x).ToArray();
                Console.WriteLine("{0} {1} frames, {2:0.00} fps, p50 {3:0.00} ms, p95 {4:0.00} ms, max {5:0.00} ms",
                    rate+" Hz "+count+" streams",sent.Length,(sent.Length-1)*1.0*freq/(Presented.Last()-Presented.First()),ms[ms.Length/2],ms[(int)Math.Ceiling(ms.Length*.95)-1],ms.Last());
                if(ms.Last()>=100.0)throw new IOException("Presentation deadline missed");
                if(rotate)Console.WriteLine((sent.Length/60-1)+" format changes, scheduled 60 ms video pauses included in intervals below");
                var inputGaps=sent.Skip(1).Select((p,i)=>(p-sent[i])*1000.0/freq).OrderBy(x=>x).ToArray();
                Console.WriteLine("input gap p95 {0:0.00} ms, intervals over 1.5x {1}",inputGaps[(int)Math.Ceiling(inputGaps.Length*.95)-1],inputGaps.Count(g=>g>1500.0/rate));
                var intervals=Presented.Skip(1).Select((p,i)=>(p-Presented[i])*1000.0/freq).ToArray();
                var gaps=intervals.OrderBy(x=>x).ToArray();
                Console.WriteLine("longest interval after frame {0}, shortest {1:0.00} ms",1+Array.IndexOf(intervals,gaps.Last()),gaps[0]);
                Console.WriteLine("interval ms p05 {0:0.00} p50 {1:0.00} p95 {2:0.00} p99 {3:0.00} max {4:0.00}, mean abs error {5:0.000}",
                    gaps[(int)Math.Ceiling(gaps.Length*.05)-1],gaps[gaps.Length/2],gaps[(int)Math.Ceiling(gaps.Length*.95)-1],gaps[(int)Math.Ceiling(gaps.Length*.99)-1],gaps.Last(),gaps.Average(g=>Math.Abs(g-1000.0/rate)));
                Console.WriteLine("gap p95 {0:0.00} ms, intervals over 1.5x {1}",gaps[(int)Math.Ceiling(gaps.Length*.95)-1],gaps.Count(g=>g>1500.0/rate));
                }
            }
        }
    }
    public static int Main(string[] args){
        longRun=args.Contains("long");stable=args.Contains("stable");exclusive=args.Contains("exclusive");audio=args.Contains("audio");quick=args.Contains("quick");rotate=args.Contains("rotate");
        foreach(string a in args)if(a.StartsWith("mixer="))mixerFrames=int.Parse(a.Substring(6));
        foreach(string a in args)if(a.StartsWith("delay="))transitMs=int.Parse(a.Substring(6));
        foreach(string a in args)if(a.StartsWith("jitter="))jitterMs=int.Parse(a.Substring(7));
        separate=args.Contains("separate");
        foreach(string a in args)if(a.StartsWith("stall="))stallMs=int.Parse(a.Substring(6));
        foreach(string a in args)if(a.StartsWith("workers="))workers=Math.Min(Environment.ProcessorCount-2,int.Parse(a.Substring(8)));
        if(separate&&!audio)throw new ArgumentException("Separate audio requires a PCM source");
        Console.WriteLine("Loopback independent PCM={0}, periodic stall={1} ms, CPU workers={2}",separate,stallMs,workers);
        new Thread(()=>{Thread.Sleep(60000);if(!finish)Environment.Exit(124);}){IsBackground=true}.Start();
        bool precise=timeBeginPeriod(1)==0;
        try{
            if(longRun||rotate||args.Contains("single"))Measure(1,60);
            else if(args.Contains("fast")){foreach(int hz in new[]{60,90,120})Measure(1,hz);}
            else {Measure(1,60);Measure(2,60);Measure(4,60);}
            if(audioFaults!=0){
                Console.WriteLine("Audio underrun, clipping or device xrun detected");
                if(args.Contains("strict"))return 2;
            }
            return 0;
        }
        catch(Exception bad){Console.Error.WriteLine(bad);return 1;}
        finally{finish=true;if(precise)timeEndPeriod(1);}
    }
}
