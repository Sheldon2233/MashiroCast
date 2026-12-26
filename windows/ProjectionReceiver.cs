using System;
using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.Net.Sockets;
using System.Net.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

partial class Receiver {
    public string detail="";
    internal string soundStats="";
    string request="",shareNonce="",activeSettings;
    TcpClient media,soundSocket;
    AnonymousPipeServerStream soundPipe;
    string soundNonce;
    TaskCompletionSource<bool> soundReady;
    // One short-lived route per wireless scrcpy attempt. Pass the secret
    // inside the inherited pipe, never on argv, in settings or in logs.
    sealed class AdbRoute : IDisposable {
        internal readonly string Host,Ticket;
        internal readonly AnonymousPipeServerStream Pipe;
        internal TcpClient Client;
        internal int Generation;
        internal bool Used;
        internal AdbRoute(string host,string address,int port,string pin,int id){
            Host=host;Generation=id;
            var random=new byte[32];
            using(var rng=System.Security.Cryptography.RandomNumberGenerator.Create())rng.GetBytes(random);
            Ticket=Convert.ToBase64String(random);
            var descriptor=Encoding.ASCII.GetBytes(address+","+port+","+pin+","+Ticket);
            Pipe=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable,16384);
            try{
                Pipe.WriteByte((byte)descriptor.Length);
                Pipe.Write(descriptor,0,descriptor.Length);
            }catch{Pipe.Dispose();throw;}
        }
        public void Dispose(){
            if(Client!=null)Client.Close();
            Pipe.Dispose();
        }
    }
    AdbRoute adbRoute;
    AdbRoute OfferSound(string host,int id,ProcessStartInfo start){
        System.Net.IPAddress address;
        if(ListeningPort==0||!System.Net.IPAddress.TryParse(host,out address)||
           address.AddressFamily!=AddressFamily.InterNetwork||!Local(address)||
           (!localTest&&System.Net.IPAddress.IsLoopback(address)))return null;
        try{
            // Route selection only. No datagram is sent to the phone.
            using(var route=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)){
                route.Connect(address,ListeningPort);
                string local=((System.Net.IPEndPoint)route.LocalEndPoint).Address.ToString();
                var offer=new AdbRoute(host,local,ListeningPort,pin,id);
                start.EnvironmentVariables["MC_AUDIO_PIPE"]=offer.Pipe.GetClientHandleAsString();
                return offer;
            }
        }catch(SocketException){return null;}catch(IOException){return null;}
    }
    void ReceiveAdbSound(string line,string host,TcpClient socket,SslStream ssl,StreamWriter response){
        AdbRoute offer;
        lock(this){
            offer=adbRoute;
            if(offer==null||offer.Generation!=generation||player==null||offer.Host!=host||
               offer.Used||line!="ADBAUDIO1\t"+offer.Ticket)offer=null;
            else {offer.Used=true;offer.Client=socket;}
        }
        if(offer==null){response.WriteLine("STOP");return;}
        try{
            socket.ReceiveTimeout=16000;
            response.WriteLine("PCM");
            PumpSound(ssl,offer.Pipe,true);
        }finally{
            // The primary never stopped. Closing this pipe only releases
            // the optional duplicate reader in the companion process.
            offer.Pipe.Dispose();
            lock(this)if(adbRoute==offer)adbRoute=null;
        }
    }
    void CloseSound(){
        if(adbRoute!=null){if(adbRoute.Client!=null)adbRoute.Client.Close();adbRoute=null;}
        if(soundReady!=null)soundReady.TrySetResult(false);
        soundNonce=null;soundPipe=null;soundReady=null;
        if(soundSocket!=null){soundSocket.Close();soundSocket=null;}
    }
    // Separate TLS connection. Only the paired phone with the current accepted
    // display nonce may send PCM to this process. Keep one fixed-size buffer.
    [System.Runtime.InteropServices.DllImport("avrt.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr AvSetMmThreadCharacteristicsW(string task,ref uint index);
    [System.Runtime.InteropServices.DllImport("avrt.dll")]
    static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    void ReceiveSound(string line,TcpClient socket,SslStream ssl,StreamWriter response){
        string[] fields=line.Split('\t');
        AnonymousPipeServerStream pipe;
        Task<bool> ready;
        lock(this){
            if(fields.Length!=4||fields[2]!="AUDIO4"||fields[3]!=soundNonce||soundPipe==null||
               soundSocket!=null||media==null||Hash(Encoding.ASCII.GetBytes(fields[0]))!=trusted){
                response.WriteLine("STOP");return;
            }
            soundSocket=socket;pipe=soundPipe;ready=soundReady.Task;
        }
        try{
            if(!ready.Wait(2200)||!ready.Result){response.WriteLine("STOP");return;}
            socket.ReceiveTimeout=6000;response.WriteLine("PCM");
            PumpSound(ssl,pipe,false);
        }finally{lock(this)if(soundSocket==socket)soundSocket=null;}
    }
    void PumpSound(SslStream ssl,AnonymousPipeServerStream pipe,bool adb){
        var thread=System.Threading.Thread.CurrentThread;
        var previous=thread.Priority;
        uint task=0;
        IntPtr worker=IntPtr.Zero;
        try{
            thread.Priority=System.Threading.ThreadPriority.AboveNormal;
            worker=AvSetMmThreadCharacteristicsW("Audio",ref task);
            var block=new byte[adb?4116:19212];
            while(!quit){
                int header=adb?20:4;
                ReadFull(ssl,block,header);
                int length=System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt32(block,header-4));
                if(length<=(adb?0:8)||length>block.Length-header||(length&3)!=0)break;
                ReadFull(ssl,block,length,header);
                pipe.Write(block,0,length+header);
            }
        }finally{
            if(worker!=IntPtr.Zero)AvRevertMmThreadCharacteristics(worker);
            thread.Priority=previous;
        }
    }
    StreamWriter mediaResponse;
    public bool allowAdb;
    void AskForScreen(){
        detail="";activeSettings=sessionSettings.Share;resuming=false;shareDeadline=0;
        busy=true;setup=false;
        int id=++generation;
        request=shareNonce=Guid.NewGuid().ToString("N");
        status="请在手机上确认屏幕共享";NotifySession();
        Task.Delay(90000).ContinueWith(t=>{lock(this){
            if(generation==id&&request!=""){Stop();status="共享确认已超时";}
        }});
    }
    static void ReadFull(Stream stream,byte[] data,int len,int offset=0){
        len+=offset;
        while(offset<len){
            int n=stream.Read(data,offset,len-offset);
            if(n<=0)throw new EndOfStreamException();
            offset+=n;
        }
    }
    void ReceiveDisplay(string line,string host,TcpClient socket,SslStream ssl,StreamWriter response){
        string[] a=line.Split('\t');
        int id;
        string profile;
        Playback sync;
        string timeArgs="",timing="",roundTrip="";
        int congestion=0;
        long ping=0;
        lock(this){
            if(a.Length!=4||a[2]!="DISPLAY"||Hash(Encoding.ASCII.GetBytes(a[0]))!=trusted)return;
            string[] stamp=a[3].Split(':');
            if(stamp.Length!=1){
                long shift,rtt;
                if(stamp.Length!=3||!long.TryParse(stamp[1],out shift)||!long.TryParse(stamp[2],out rtt)||
                    shift< -1000000000000000L||shift>1000000000000000L||rtt<0||rtt>500000)return;
                timeArgs=" "+shift+" "+rtt;a[3]=stamp[0];
                roundTrip=" · 起始往返 "+(rtt/1000.0).ToString("0.0")+" ms";
            }
            if(media!=null){response.WriteLine("WAIT");return;}
            if(DesktopBlocked||request==""||request!=a[3]||(resuming&&Now()>=shareDeadline)){response.WriteLine("STOP");return;}
            if(host!=ip){ip=host;Save();}
            mediaResponse=response;
            id=generation;request="";soundStats="";profile=activeSettings;sync=sessionPlayback;media=socket;
            status="正在等待手机画面…";socket.ReceiveTimeout=16000;
        }
        string size="",decoder="",encoder="",outputTime="",outputMode="";int shown=0;
        var rtx=new RtxStatus();
        bool rendered=false,unsupported=false,pressure=false;
        string error="";bool lost=false,explicitStop=false;
        try{
            string[] v=profile.Split(',');
            using(var pcm=v[4]=="1"?new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable,16384):null)
            using(var gpu=localTest?null:new GpuPreference(Path.Combine(engine,"viewer.exe")))
            using(var p=new Process{EnableRaisingEvents=true}){
                var start=Info("viewer",v[6]+" "+v[7]+" "+(pcm==null?"silent":pcm.GetClientHandleAsString())+" "+sync.Arguments+timeArgs);
                sync.ApplyOutput(start);
                start.RedirectStandardInput=true;start.RedirectStandardOutput=true;p.StartInfo=start;
                var videoReady=new TaskCompletionSource<bool>();
                p.Exited+=(s,e)=>{videoReady.TrySetResult(false);try{if(!lost)response.WriteLine("STOP");}catch{}finally{socket.Close();}};
                p.OutputDataReceived+=(s,e)=>{
                    if(e.Data==null)return;
                    if(e.Data=="VIDEO ready"){videoReady.TrySetResult(true);return;}
                    lock(this){
                        if(id!=generation)return;
                        if(rtx.Read(e.Data))return;
                        if(e.Data.StartsWith("AGE ")){
                            var f=e.Data.Split(' ');
                            int count,mean,max,drops,late;
                            if(f.Length==9&&int.TryParse(f[8],out late)&&int.TryParse(f[1],out count)&&int.TryParse(f[2],out mean)&&int.TryParse(f[3],out max)&&int.TryParse(f[4],out drops)){
                                System.Threading.Interlocked.Exchange(ref congestion,drops>1?2:drops>0||late>=3?1:0);
                                timing=count>0?" · 采集至提交均值/峰值约 "+(mean/1000)+"/"+(max/1000)+" ms":"";
                                if(drops>0)timing+=" · 过期画面 "+drops;
                                if(f[5]!="0")timing+=" · 累计过期音频块 "+f[5];
                            }
                        }
                        if(e.Data.StartsWith("MC_OUTPUT "))outputMode=Playback.OutputInfo(e.Data);
                        if(e.Data.StartsWith("SINK ")){
                            var n=e.Data.Split(' ');long delay;
                            if(n.Length>=8&&long.TryParse(n[1],out delay)&&delay>=0)
                                outputTime=" · 采集至声卡约 "+(delay/1000.0).ToString("0.0")+" ms · 缺样 "+n[3]+" · 过期采样 "+n[4]+Playback.PeakGap(n.Length>8?n[8]:"")+
                                    (n.Length>=12?Playback.SoundPath(n[9],n[10],n[11]):"");
                        }
                        if(e.Data.StartsWith("SOUND "))soundStats=e.Data.Substring(6);
                        if(soundReady!=null&&e.Data.StartsWith("AUDIO "))soundReady.TrySetResult(e.Data=="AUDIO ready");
                        if(e.Data=="AUDIO unavailable"){
                            audioNotice="电脑音频设备不可用";activeSettings=StreamOptions.WithAudio(profile,"0");NotifySession();
                        }
                        if(e.Data.StartsWith("PRESENT ")){
                            var stats=e.Data.Split(' ');
                            if(stats.Length==3){int.TryParse(stats[1],out shown);decoder=stats[2];if(rendered)Sample(shown);}
                        }
                        if(e.Data.StartsWith("SIZE ")){size=e.Data.Substring(5);streamSize=size;streamFormat=encoder;rendered=true;resuming=false;shareDeadline=0;running=true;busy=false;status="正在投屏";NotifySession();}
                    }
                };
                lock(this){
                    if(generation!=id)return;
                    player=p;p.Start();
                    if(pcm!=null){
                        pcm.DisposeLocalCopyOfClientHandle();
                        soundPipe=pcm;soundNonce=a[3];soundReady=new TaskCompletionSource<bool>();
                    }
                }
                var errors=p.StandardError.ReadToEndAsync();p.BeginOutputReadLine();
                try{
                    // Start capture once the host can consume it. Before this
                    // handshake the first GOP could queue behind SDL startup.
                    if(timeArgs!=""&&videoReady.Task.Wait(1000)&&!videoReady.Task.Result)return;
                    lock(this)if(generation!=id)return;
                    response.WriteLine("STREAM\t"+profile);
                    var head=new byte[5];var data=new byte[65536];
                    var input=p.StandardInput.BaseStream;
                    int started=Environment.TickCount;
                    while(!quit){
                        ReadFull(ssl,head,5);
                        lock(this)if(!rendered&&Environment.TickCount-started>15000)break;
                        int len=head[1]<<24|head[2]<<16|head[3]<<8|head[4];
                        if(head[0]==8){explicitStop=true;break;}
                        if(head[0]==12){
                            if(timeArgs==""||len!=16)break;
                            ReadFull(ssl,data,16,5);
                            long now=ClockUs(),echo=System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt64(data,5));
                            long remote=System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt64(data,13));
                            if(ping==0||echo!=ping||now<echo||now-echo>500000||remote<=0||remote>1000000000000000L)continue;
                            ping=0;
                            Buffer.BlockCopy(head,0,data,0,5);
                            Buffer.BlockCopy(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(echo+(now-echo)/2-remote)),0,data,5,8);
                            Buffer.BlockCopy(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(now-echo)),0,data,13,8);
                            input.Write(data,0,21);input.Flush();continue;
                        }
                        if(head[0]==11&&len==1){
                            ReadFull(ssl,data,1);
                            lock(this)if(id==generation){
                                audioNotice="手机音频采集不可用，已保留画面";
                                activeSettings=StreamOptions.WithAudio(profile,"0");NotifySession();
                            }
                            continue;
                        }
                        if(head[0]==7){pressure=true;break;}
                        if(head[0]==6){unsupported=true;break;}
                        if(head[0]<1||(head[0]>5&&head[0]!=9&&head[0]!=10)||len<1||len>16777216)break;
                        if((head[0]==9||head[0]==10)&&len<=8)break;
                        if(len+5>data.Length)data=new byte[len+5];
                        bool stats=head[0]==5;
                        if(!stats)Buffer.BlockCopy(head,0,data,0,5);
                        ReadFull(ssl,data,len,stats?0:5);
                        if(head[0]==1&&len>=2){
                            if(data[5]<1||data[5]>3){unsupported=true;break;}
                            encoder=(len>=4&&data[8]==3?"四路 ":len>=4&&data[8]!=0?"双路 ":"")+(data[5]==1?"H.264":data[5]==2?"H.265":"AV1")+(data[6]==1?" 硬编":" 软编")+(len>=3&&data[7]<int.Parse(v[1])?"（已回退 "+data[7]+"）":"");
                            lock(this)if(id==generation)streamFormat=encoder;
                        }
                        if(head[0]==5){
                            if(len>64)break;
                            if(timeArgs!=""){
                                ping=ClockUs();
                                response.WriteLine("TIME5\t"+ping+"\t"+System.Threading.Interlocked.Exchange(ref congestion,0));
                            }else response.WriteLine("PING");
                            var m=Regex.Match(Encoding.ASCII.GetString(data,0,len),@"^(\d{1,5}) (\d{1,8}) (-?\d{1,3}) ([01]) (\d{1,4})$");
                            if(m.Success)lock(this){
                                if(id!=generation)return;
                                string radio=m.Groups[3].Value=="0"?"链路反馈":m.Groups[3].Value+" dBm";
                                if(rendered)detail=size+" · "+encoder+" · "+decoder+rtx.Detail+" · 编码 "+m.Groups[5].Value+" / 播放 "+shown+" FPS"+Recent()+roundTrip+timing+outputMode+outputTime
                                    +(soundStats==""?"":" · 音频块/补缓冲/重置/缩短/同步帧/调度平均与峰值偏差(μs) "+soundStats.Replace(" ","/"));
                                if(rendered)status=radio+" · "+(m.Groups[4].Value=="1"?"限速":"目标 "+(int.Parse(m.Groups[1].Value)/10.0).ToString("0.#"))+" · 实发 "+(int.Parse(m.Groups[2].Value)/10.0).ToString("0.#")+" Mbps";
                            }
                            continue;
                        }
                        // Process.StandardInput wraps a buffered FileStream. A small
                        // P-frame on an idle screen must not await the next frame.
                        input.Write(data,0,len+5);
                        input.Flush();
                    }
                }catch(IOException){
                    lost=!p.HasExited&&!explicitStop&&!pressure&&!unsupported;
                    throw;
                }finally{
                    try{p.StandardInput.Close();}catch{}
                    if(!p.WaitForExit(1000))p.Kill();
                    if(p.HasExited)p.WaitForExit(); // drain async driver status before reporting startup failure
                    if(errors.Wait(500))error=errors.Result;
                }
            }
        }catch(Exception e){Debug.WriteLine(e.Message);}
        finally{
            lock(this){
                if(id==generation){
                    CloseSound();mediaResponse=null;media=null;player=null;busy=running=false;resuming=false;NotifySession();
                    status=rtx.Failure??(pressure?"手机温度或内存压力过高，已停止投屏":unsupported?
                        (profile.Split(',')[5]=="1"?"当前设置无可用硬编，请降低档位或关闭「仅用硬编」":"此尺寸无法编码，请尝试其他档位"):
                        rendered?"共享已结束":"未收到画面，请尝试 H.264 或重新授权");
                    if(lost&&!rtx.Rejected)WaitForStream(id,a[3]);
                    else{shareNonce="";sessionSettings=null;}
                    if(error!="")File.WriteAllText(Path.Combine(dir,"viewer-error.log"),error);
                }
            }
        }
    }
}
