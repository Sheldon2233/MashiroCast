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

// Test only: same-host Stopwatch uses a shared QPC clock in the sender and playback processes.
class Latency {
    [System.Runtime.InteropServices.DllImport("winmm")]static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm")]static extern uint timeEndPeriod(uint ms);
    public static readonly List<long> Presented=new List<long>();
    static bool audio;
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
    static byte[][] Frames(int count){
        var src=File.ReadAllBytes("build/clip"+(count==1?"3200":count==2?"1600":"grid")+".h264");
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
        var sent=new long[360];long freq=Stopwatch.Frequency;
        using(var r=new Receiver(Path.Combine("build",Guid.NewGuid().ToString()),Path.GetFullPath("build/latency"))){
            r.Start(true);r.Locate=(ip,port)=>null;
            r.config="0,"+rate+",100,auto,0,0,0,0";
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
            using(var c=new TcpClient("127.0.0.1",Receiver.Port))
            using(var s=new SslStream(c.GetStream(),false,(a,b,d,e)=>true)){
                c.NoDelay=true;c.SendBufferSize=256*1024;
                s.AuthenticateAsClient("MashiroCast",null,System.Security.Authentication.SslProtocols.Tls12,false);
                var reader=new StreamReader(s);
                var w=new StreamWriter(s,new UTF8Encoding(false)){AutoFlush=true};
                reader.ReadLine();w.WriteLine(token+"DISPLAY\t"+nonce);
                if(!reader.ReadLine().StartsWith("STREAM"))throw new IOException("No stream");
                lock(Presented)Presented.Clear();
                var fmt=Packet(1,new byte[]{1,1,(byte)rate,(byte)(count-1)});
                s.Write(fmt,0,fmt.Length);
                byte[] silence=Packet(10,new byte[968]);
                if(audio){
                    for(int sample=0;sample<12;sample++){
                        Stamp(silence,940000+sample*5000);s.Write(silence,0,silence.Length);Thread.Sleep(5);
                    }
                }
                Stamp(units[0],1000000);s.Write(units[0],0,units[0].Length);
                if(!SpinWait.SpinUntil(()=>{lock(Presented)return Presented.Count==1;},6000))throw new IOException("No first frame");
                lock(Presented)Presented.Clear();
                var clock=Stopwatch.GetTimestamp();int packetIndex=0;
                for(int i=0;i<sent.Length;i++){
                    long target=clock+freq*i/rate;
                    while(audio&&clock+freq*packetIndex/200<=target){
                        WaitTo(clock+freq*packetIndex/200,freq);
                        Stamp(silence,1000000L+packetIndex*5000);packetIndex++;
                        s.Write(silence,0,silence.Length);
                    }
                    WaitTo(target,freq);
                    var data=units[i%180];Stamp(data,1000000L+1000000L*i/rate);
                    sent[i]=Stopwatch.GetTimestamp();s.Write(data,0,data.Length);
                }
                if(!SpinWait.SpinUntil(()=>{lock(Presented)return Presented.Count==sent.Length;},5000))throw new IOException("Lost frames: "+Presented.Count);
                var ms=Presented.Select((p,i)=>(p-sent[i])*1000.0/freq).OrderBy(x=>x).ToArray();
                Console.WriteLine("{0} {1} frames, {2:0.00} fps, p50 {3:0.00} ms, p95 {4:0.00} ms, max {5:0.00} ms",
                    rate+" Hz "+count+" streams",sent.Length,(sent.Length-1)*1.0*freq/(Presented.Last()-Presented.First()),ms[180],ms[341],ms.Last());
                var inputGaps=sent.Skip(1).Select((p,i)=>(p-sent[i])*1000.0/freq).OrderBy(x=>x).ToArray();
                Console.WriteLine("input gap p95 {0:0.00} ms, intervals over 1.5x {1}",inputGaps[341],inputGaps.Count(g=>g>1500.0/rate));
                var gaps=Presented.Skip(1).Select((p,i)=>(p-Presented[i])*1000.0/freq).OrderBy(x=>x).ToArray();
                Console.WriteLine("gap p95 {0:0.00} ms, intervals over 1.5x {1}",gaps[341],gaps.Count(g=>g>1500.0/rate));
            }
        }
    }
    public static int Main(string[] args){
        audio=args.Contains("audio");
        bool precise=timeBeginPeriod(1)==0;
        try{
            if(args.Length!=0&&args[0]=="fast"){foreach(int hz in new[]{60,90,120})Measure(1,hz);}
            else {Measure(1,60);Measure(2,60);Measure(4,60);}
            return 0;
        }
        catch(Exception bad){Console.Error.WriteLine(bad);return 1;}
        finally{if(precise)timeEndPeriod(1);}
    }
}
