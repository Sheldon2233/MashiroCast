using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// This correction belongs to the Windows output device, not the phone or the initiator.
sealed class Playback {
    public readonly int Extra,Offset;
    public readonly bool Exclusive;
    public const int DefaultExtra=5;
    public Playback(int extra=DefaultExtra,int offset=0,bool exclusive=false){
        if((extra!=0&&extra!=5&&extra!=10)||offset< -20||offset>20||offset%5!=0)throw new ArgumentOutOfRangeException();
        Extra=extra;Offset=offset;Exclusive=exclusive;
    }
    public int AudioMs(bool usb,bool weak){return Math.Min(54,(usb?8:weak?27:12)+Extra+Math.Max(0,-Offset));}
    public int VideoMs(bool usb,bool weak){return AudioMs(usb,weak)+5+Offset;}
    public string Label {get{return "音画同步  ·  "+(Offset==0?(Extra==0?"极速":Extra==5?"均衡":"稳定"):(Offset>0?"+":"")+Offset+" ms");}}
    public string Arguments {get{return Extra+" "+Offset;}}
    public override string ToString(){return Arguments+(Exclusive?" exclusive":"");}
    public void ApplyOutput(ProcessStartInfo start){
        start.EnvironmentVariables["MASHIROCAST_EXCLUSIVE"]=Exclusive?"1":"0";
    }
    public static string PeakGap(string value){
        int gap;
        return int.TryParse(value,out gap)&&gap>0?" · 最长到包间隔 "+(gap/1000.0).ToString("0.0")+" ms":"";
    }
    // Independent observations. Do not derive a fictitious network time
    // by subtracting measurements from different hardware callbacks.
    public static string SoundPath(string age,string peak,string lead){
        long a,p,l;
        if(!long.TryParse(age,out a)||!long.TryParse(peak,out p)||!long.TryParse(lead,out l)||
           a<0||p<a||l<0)return "";
        return string.Format(" · 音频采集至到包 {0:0.0} ms（近期峰值 {1:0.0} ms） · 声卡提前量 {2:0.0} ms",
                             a/1000.0,p/1000.0,l/1000.0);
    }
    public static string OutputInfo(string line){
        var m=Regex.Match(line,@"MC_OUTPUT (exclusive|shared) period=(\d{3,5})$");
        if(!m.Success)return "";
        return (m.Groups[1].Value=="exclusive"?" · 声卡独占 ":" · 声卡共享 ")+(int.Parse(m.Groups[2].Value)/1000.0).ToString("0.#")+" ms";
    }
    public static Playback Parse(string raw){
        int extra,offset;string[] pair=raw.Split(' ');
        bool direct=pair.Length==3&&pair[2]=="exclusive";
        if((pair.Length!=2&&!direct)||!int.TryParse(pair[0],out extra)||!int.TryParse(pair[1],out offset)||
            offset< -200||offset>200||offset%5!=0)return new Playback();
        // Preserve the selected tier from 0.17. Never import a 200 ms wait.
        if(extra==20||extra==40)extra/=4;
        return extra==0||extra==5||extra==10?new Playback(extra,Math.Max(-20,Math.Min(20,offset)),direct):new Playback();
    }
}

static class StreamOptions {
    public static string[] Levels={"720,30,8,h264,1,0,0,0","720,60,20,h264,1,0,0,0","1080,60,20,h264,1,0,0,0",
        "1440,60,100,auto,1,0,0,0","0,60,100,auto,1,0,0,0"};
    public static string[][] Choices={
        "0 720 1080 1440".Split(' '),"30 45 60 90 120".Split(' '),
        "8 20 50 100".Split(' '),"h264 h265 av1 auto".Split(' '),
        "0 1 2".Split(' '),"0 1".Split(' '),"0 1 2".Split(' '),"0 1".Split(' ')};
    // Zero means native. 1440 selects a 1440x2560 canvas. Other values select the short edge.
    public static string Native(string s){
        string[] a=s.Split(',');
        if(a.Length!=8&&a.Length!=9)return s;
        if(a[0]!="720"&&a[0]!="1080"&&a[0]!="1440")a[0]="0";
        if("4 8 12 16 20 25 30 40 50 60 80 100".Split(' ').Contains(a[2])){
            int old=int.Parse(a[2]);a[2]=old<20?"8":old<50?"20":old<100?"50":"100";
        }
        return string.Join(",",a);
    }
    public static bool Valid(string s){
        var v=s.Split(',');
        return (v.Length==8||v.Length==9&&new[]{"0","1","2","4"}.Contains(v[8])) && v.Take(8).Select((x,i)=>Choices[i].Contains(x)).All(x=>x);
    }
    public static string WithAudio(string profile,string sound){
        var v=profile.Split(',');v[4]=sound;return string.Join(",",v);
    }
    public static string WithoutSwitch(string value){
        string[] fields=value.Split(',');fields[5]="0";return string.Join(",",fields);
    }
    public const string DefaultShare="1080,60,20,auto,1,0,0,0";
    public static System.Collections.Generic.IEnumerable<string> Attempts(string config,string preferred="h265"){
        if(!Valid(config))throw new ArgumentException();
        string[] v=config.Split(',');
        bool auto=v[3]=="auto";
        string[] order=preferred=="h264"?new[]{"h264","auto"}:preferred=="av1"?new[]{"av1","auto","h264"}:new[]{"auto","h264"};
        for(;;){
            if(auto){
                foreach(string codec in order){v[3]=codec;yield return string.Join(",",v);}
            }else yield return string.Join(",",v);
            if(int.Parse(v[1])<=60)yield break;
            v[1]="60";
        }
    }
    public static string WindowArgs(string mode){
        if(mode=="1")return " --fullscreen";
        if(mode!="2")return "";
        var b=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        return " --window-borderless --no-window-aspect-ratio-lock --render-fit=letterbox --window-x=0 --window-y=0 --window-width="+b.Width+" --window-height="+b.Height;
    }
    public static string Args(string config,bool usb=false,Playback sync=null){
        if(!Valid(config)) throw new ArgumentException();
        var v=config.Split(',');
        sync=sync??new Playback();
        int video=v[4]=="0"?4:sync.VideoMs(usb,v[2]=="8");
        return " --window-title=MashiroCast --no-power-on --print-fps --video-buffer="+video+" --hwdec=d3d11va --render-driver=direct3d11"+(v[0]=="0"?"":" --max-size="+v[0])+" --no-downsize-on-error --max-fps="+v[1]+" --video-bit-rate="+v[2]+"M --video-codec="+(v[3]=="auto"?"h265":v[3])+" --video-codec-options=frame-rate="+v[1]+",max-bframes=0,mc-clock=1"+(usb?",mc-wired=1":"")+
        (v[4]=="0"?" --no-audio":(v[4]=="1"?" --audio-source=playback --audio-dup":" --audio-source=output")+
            " --audio-output-buffer=5 --audio-buffer="+sync.AudioMs(usb,v[2]=="8")+" --audio-codec=raw")+(v[5]=="0"?" --no-control":" --no-clipboard-autosync --prefer-text")+WindowArgs(v[6])+(v[7]=="1"?" --always-on-top":"");
    }
}
// Freeze both routes at the start gesture, including unsaved edits. No preference writes.
sealed class CastSettings {
    public readonly string Share,Adb,Hint;
    public readonly bool RequireAdb;
    public CastSettings(string share,string adb,string hint=null,bool requireAdb=false){
        if(!StreamOptions.Valid(share)||!StreamOptions.Valid(adb)||adb.Split(',').Length!=8)
            throw new ArgumentException("Invalid stream settings");
        Share=share;Adb=adb;Hint=hint;RequireAdb=requireAdb;
    }
}
partial class Receiver : IDisposable {
    internal PhoneFiles files;
    internal event Action<PhoneFiles,PlayerDrop> PlayerFile;
    internal CastSettings sessionSettings;
    internal event Action SessionChanged;
    internal string streamSize="",streamFormat="",activeAdb,audioNotice="";
    internal string SessionProfile(bool adb){
        if(sessionSettings==null)return null;
        return adb?(activeAdb??sessionSettings.Adb):(route=="系统共享"&&activeSettings!=null?activeSettings:sessionSettings.Share);
    }
    internal void NotifySession(){
        var notify=SessionChanged;
        if(notify!=null)notify();
    }
    public string fallbackNotice="";
    public int fallbackEvent;
    public CastSettings SavedSettings(){return new CastSettings(config,adbConfig);}

#if ISOLATED_TEST
    public const int Port=42761;
#else
    public const int Port=42751;
#endif
    internal int ListeningPort{get;private set;}
    // Clients probe the same small port set. TCP and discovery UDP must move together.
    void BindEndpoints(IPAddress address){
        foreach(int offset in new[]{0,2,3,4}){
            int port=Port+offset;
            var listener=new TcpListener(address,port);
            try{
                listener.Start(8);
                udp=new UdpClient(new IPEndPoint(address,port));
                tcp=listener;ListeningPort=port;return;
            }catch(SocketException e){
                listener.Stop();
                if(e.SocketErrorCode!=SocketError.AddressAlreadyInUse&&e.SocketErrorCode!=SocketError.AccessDenied)throw;
            }
        }
        throw new IOException("投屏端口都在使用中，请检查是否有旧版投屏程序仍在运行。");
    }
    public string adbConfig=StreamOptions.Levels[4];
    public string Profile(bool adb){return adb?adbConfig:config;}
    public void StoreProfile(bool adb,string profile,bool commonAudio=false){
        if(!StreamOptions.Valid(profile)||adb&&profile.Split(',').Length!=8)throw new ArgumentException("Invalid settings");
        if(adb)adbConfig=profile;else config=profile;
        if(commonAudio){
            string sound=profile.Split(',')[4];
            config=StreamOptions.WithAudio(config,sound);adbConfig=StreamOptions.WithAudio(adbConfig,sound);
        }
        Save();
    }
    internal void StoreDrafts(CastSettings draft){
        string previousShare=config,previousAdb=adbConfig;
        try{config=draft.Share;adbConfig=draft.Adb;Save();}
        catch{config=previousShare;adbConfig=previousAdb;throw;}
    }
    string hardwareChoice="h265";
    public string config=StreamOptions.DefaultShare, name="", ip="", pending="", candidate="", status="等待手机打开 MashiroCast";
    public string trusted="", pendingKey="", pendingIP="";
    public DateTime seen, offered;
    // Only the selected phone can send commands. Other sessions may advertise presence.
    public sealed class Phone {
        public string Id,Name,Host,Code;
        public DateTime Last;
        public bool Paired;
        public bool Here {get{return (DateTime.UtcNow-Last).TotalSeconds<5;}}
    }
    readonly Dictionary<string,Phone> phones=new Dictionary<string,Phone>();
    public Phone[] Phones(){
        return phones.Values.Where(p=>p.Paired||p.Here).OrderByDescending(p=>p.Here)
            .ThenByDescending(p=>p.Id==trusted).ThenBy(p=>p.Name).ToArray();
    }
    void Remember(){
        if(trusted!="")phones[trusted]=new Phone{Id=trusted,Name=name,Host=ip,Paired=true,Last=seen,Code=""};
    }
    public bool SelectPhone(string id,bool approve){
        Phone p;
        if(running||busy||!phones.TryGetValue(id,out p)||!p.Here||(!p.Paired&&!approve))return false;
        if(id!=trusted){
            if(trusted!="")CancelPairing();
            NeedsAdbPort=false;hardwareChoice="h265";
            adbConfig=StreamOptions.WithoutSwitch(adbConfig);
        }
        trusted=id;name=p.Name;ip=p.Host;seen=p.Last;
        p.Paired=true;pending=pendingKey=candidate=pendingIP="";
        status="已配对，随时可以投屏";Save();return true;
    }
    string Advertise(string token,string phone,string host,string secret,string verb){
        Phone p;
        if(!phones.TryGetValue(token,out p)){
            foreach(var old in phones.Values.Where(x=>!x.Paired&&!x.Here).ToArray())phones.Remove(old.Id);
            if((verb!="GET"&&trusted!="")||phones.Count>=64)return "BUSY";
            phones[token]=p=new Phone{Id=token,Code=Hash(Encoding.ASCII.GetBytes(pin+secret)).Substring(0,8)};
        }
        p.Name=phone;p.Host=host;p.Last=DateTime.UtcNow;
        if(p.Paired)return busy||running?"OCCUPIED":"STANDBY";
        if(running||busy)return "OCCUPIED";
        if(pendingKey==token||pendingKey==""||(DateTime.UtcNow-offered).TotalSeconds>=5){
            offered=p.Last;candidate=p.Name;pendingIP=p.Host;pendingKey=p.Id;pending=p.Code;
        }
        return "WAIT\t"+p.Code;
    }
    public bool busy, running;
    public readonly string dir, engine;
    readonly EngineProcesses processes=new EngineProcesses();
    volatile bool quit;
    TcpListener tcp;
    UdpClient udp;
    X509Certificate2 cert;
    string pin;
    Process player;
    int generation;
    internal Playback playback=new Playback(),sessionPlayback=new Playback();
    public void SavePlayback(Playback value){
        lock(this){
            string file=Path.Combine(dir,"playback");
            File.WriteAllText(file+".tmp",value.ToString(),Encoding.ASCII);
            if(File.Exists(file))File.Replace(file+".tmp",file,null);else File.Move(file+".tmp",file);
            playback=value;
        }
    }
    public Receiver(string path,string bin){
        dir=path;engine=bin;
        Directory.CreateDirectory(dir);
        try{
            string file=Path.Combine(dir,"playback");
            if(File.Exists(file)&&new FileInfo(file).Length<48)playback=Playback.Parse(File.ReadAllText(file));
        }catch(IOException){}catch(UnauthorizedAccessException){}
        if(File.Exists(Path.Combine(dir,"state"))){
            var a=Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(dir,"state")),null,DataProtectionScope.CurrentUser)).Split('\n');
            if(StreamOptions.Valid(StreamOptions.Native(a[0])))config=StreamOptions.Native(a[0]);
            if(a.Length>=5&&StreamOptions.Valid(a[4])&&a[4].Split(',').Length==8)adbConfig=a[4];
            else adbConfig=config=StreamOptions.WithoutSwitch(config);
            trusted=a[1];name=a[2];ip=a[3];
            for(int i=5;i<a.Length;i++){
                string[] row=a[i].Split('\t');
                if(row.Length==3&&Regex.IsMatch(row[0],"^[A-F0-9]{64}$"))
                    phones[row[0]]=new Phone{Id=row[0],Name=row[1],Host=row[2],Paired=true,Code=""};
            }
            Remember();
        }
    }
    public void Save(){
        string f=Path.Combine(dir,"state");
        Remember();
        var rows=new List<string>{config,trusted,name,ip,adbConfig};
        rows.AddRange(phones.Values.Where(p=>p.Paired&&p.Id!=trusted).Select(p=>p.Id+"\t"+p.Name+"\t"+p.Host));
        File.WriteAllBytes(f+".tmp",ProtectedData.Protect(Encoding.UTF8.GetBytes(String.Join("\n",rows)),null,DataProtectionScope.CurrentUser));
        if(File.Exists(f))File.Replace(f+".tmp",f,null);else File.Move(f+".tmp",f);
    }
    static string Hash(byte[] b){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(b)).Replace("-","");}
    public void Start(bool local=false){
        var f=Path.Combine(dir,"identity");
        if(!File.Exists(f)){
            using(var key=RSA.Create()){
                key.KeySize=2048;
                var req=new CertificateRequest("CN=MashiroCast",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using(var c=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10)))
                    File.WriteAllBytes(f,ProtectedData.Protect(c.Export(X509ContentType.Pfx),null,DataProtectionScope.CurrentUser));
            }
        }
        cert=new X509Certificate2(ProtectedData.Unprotect(File.ReadAllBytes(f),null,DataProtectionScope.CurrentUser),"",X509KeyStorageFlags.DefaultKeySet);
        pin=Hash(cert.RawData);
        var addr=local?IPAddress.Loopback:IPAddress.Any;
        BindEndpoints(addr);
        Task.Run(()=>Discover());
        Task.Run(()=>Accept(tcp));
        localTest=local;if(!local)StartCable();
    }
    public static bool Local(IPAddress a){
        var b=a.GetAddressBytes();
        return IPAddress.IsLoopback(a)||b[0]==10||(b[0]==192&&b[1]==168)||(b[0]==172&&b[1]>=16&&b[1]<=31);
    }
    void Discover(){
        while(!quit)try{
            IPEndPoint src=null;byte[] data=udp.Receive(ref src);
            if(!Local(src.Address)||Encoding.ASCII.GetString(data)!="MASHIRO/1")continue;
            byte[] r=Encoding.UTF8.GetBytes("MC1\t"+Environment.MachineName+"\t"+pin);
            udp.Send(r,r.Length,src);
        }catch(SocketException){}catch(ObjectDisposedException){break;}
    }
    SemaphoreSlim slots=new SemaphoreSlim(8);
    void Accept(TcpListener listener){
        while(!quit)try{
            var client=listener.AcceptTcpClient();
            if(!Local(((IPEndPoint)client.Client.RemoteEndPoint).Address)||!slots.Wait(0)){client.Close();continue;}
            Task.Run(()=>{try{Serve(client);}catch(Exception e){Debug.WriteLine(e.Message);}finally{client.Close();slots.Release();}});
        }catch(SocketException){}catch(ObjectDisposedException){break;}
    }
    void Serve(TcpClient c){
        c.NoDelay=true;c.ReceiveTimeout=6000;c.SendTimeout=5000;
        string host=((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
        if(((IPEndPoint)c.Client.LocalEndPoint).Port==UsbPort){
            string id=cableSerial;if(!SafeSerial(id))return;
            host="USB:"+id;
        }
        using(var s=new SslStream(c.GetStream(),false)){
            s.AuthenticateAsServer(cert,false,SslProtocols.Tls12,false);
            using(var reader=new StreamReader(s,Encoding.UTF8,false,1024,true))
            using(var w=new StreamWriter(s,new UTF8Encoding(false),1024,true)){
                w.AutoFlush=true;
                w.WriteLine("MC1\t"+Environment.MachineName);
                while(!quit){
                    var line=new StringBuilder();
                    int b;while((b=reader.Read())!=-1&&b!='\n'){if(line.Length>=1024)return;if(b!='\r')line.Append((char)b);}
                    if(b<0)return;
                    if(line.ToString().StartsWith("ADBAUDIO1\t",StringComparison.Ordinal)){
                        ReceiveAdbSound(line.ToString(),host,c,s,w);return;
                    }
                    if(line.ToString().Contains("\tAUDIO4\t")){
                        ReceiveSound(line.ToString(),c,s,w);return;
                    }
                    if(line.ToString().Contains("\tDISPLAY\t")){
                        ReceiveDisplay(line.ToString(),host,c,s,w);return;
                    }
                    string answer;
                    lock(this)answer=Handle(line.ToString(),host);
                    w.WriteLine(answer);
                    if(answer=="BUSY")return;
                }
            }
        }
    }
    static long ClockUs(){
        long t=Stopwatch.GetTimestamp(),f=Stopwatch.Frequency;
        return (t/f)*1000000+(t%f)*1000000/f;
    }
    public bool Online {get{return trusted!="" && (DateTime.UtcNow-seen).TotalSeconds<5;}}
    public string Handle(string line,string host){
        var a=line.Split('\t');
        if(a.Length!=4||!Regex.IsMatch(a[0],"^[A-F0-9]{64}$"))return "BUSY";
        bool follow=a[2]=="GET4";
        if(follow)a[2]="GET";
        var phone=Regex.Replace(Encoding.UTF8.GetString(Convert.FromBase64String(a[1])),@"[\p{C}]","").Trim();
        if(phone.Length==0||phone.Length>80)return "BUSY";
        var token=Hash(Encoding.ASCII.GetBytes(a[0]));
        if(trusted!=token){
            Phone other;
            if(a[2]=="CLAIM"&&!busy&&!running&&phones.TryGetValue(token,out other)&&other.Paired){
                other.Name=phone;other.Host=host;other.Last=DateTime.UtcNow;
                if(!SelectPhone(token,false))return "BUSY";
            }else return Advertise(token,phone,host,a[0],a[2]);
        }
        // Session-scoped replies never select another phone or stop a new cast.
        if(a[2]=="END5"){
            if(shareNonce!=""&&(a[3]==shareNonce||a[3]==shareNonce+":lock"||a[3]==shareNonce+":check")){
                bool locked=a[3].EndsWith(":lock");
                Stop();status=locked?"手机已锁屏，请解锁后重新共享":
                    a[3].EndsWith(":check")?"手机系统未返回锁屏状态，请重试":"共享已结束";
                NotifySession();
            }
            return "OK";
        }
        if(a[2]=="RESUME5"&&(!AwaitingUnlock||wakeChallenge!=a[3]))return "STOP";
        if(!Online&&!running&&!busy&&status=="等待手机打开 MashiroCast")status="已配对，随时可以投屏";
        seen=DateTime.UtcNow;
        phones[trusted].Last=seen;
        if(ip!=host||name!=phone){if(ip!=host){if(!running&&!busy)status="已配对，随时可以投屏";}ip=host;name=phone;Save();}
        bool common=a[2]=="SAVE_ADB"||a[2]=="SAVE_SHARE";
        bool setting=common||a[2]=="SET_ADB"||a[2]=="SET_SHARE";
        bool v3=a[3].StartsWith("V3:")&&!setting;
        CastSettings incoming=null;
        if(v3){
            var fields=a[3].Split(':');
            if(fields.Length<2||!(fields[1]=="h264"||fields[1]=="h265"||fields[1]=="av1"))return "INVALID";
            if(a[2]=="START3"||a[2]=="TOGGLE3"){
                bool adbOnly=fields.Length==5&&fields[4]=="ADB";
                if(fields.Length!=4&&!adbOnly)return "INVALID";
                try{incoming=new CastSettings(fields[2],fields[3],fields[1],adbOnly);}
                catch(ArgumentException){return "INVALID";}
            }else if(fields.Length!=2)return "INVALID";
            hardwareChoice=fields[1];
        }
        bool modern=v3||setting||a[3]=="V2"||a[3].StartsWith("V2:");
        if(a[3].StartsWith("V2:")&&!setting){
            string codec=a[3].Substring(3);
            hardwareChoice=codec=="h264"||codec=="av1"?codec:"h265";
        }
        switch(a[2]){
            case "SAVE_ADB":case "SAVE_SHARE":case "SET_ADB":case "SET_SHARE":
                if(!StreamOptions.Valid(a[3])||a[2].EndsWith("_ADB")&&a[3].Split(',').Length!=8)return "INVALID";
                StoreProfile(a[2].EndsWith("_ADB"),a[3],common);break;
            case "SET":
                string legacy=StreamOptions.Native(a[3]);
                if(StreamOptions.Valid(legacy))StoreProfile(false,StreamOptions.WithoutSwitch(legacy));
                break;
            case "START3":case "TOGGLE3":
                if(incoming==null)return "INVALID";
                if(!running&&!busy)Cast(false,incoming);
                else if(a[2]=="TOGGLE3")Stop();
                break;
            case "START":if(!running&&!busy)Cast();break;
            case "RESUME5":return UnlockPhone(a[3]);
            case "CLOCK5":
                if(request.Length==0||a[3]!=request||media!=null)return "STOP";
                return "TIME5\t"+ClockUs();
            case "SHARE_SOUND":
                if(request!=""&&route=="系统共享"&&(a[3]==request+":0"||a[3]==request+":1")){
                    string chosen=a[3].Substring(request.Length+1);
                    activeSettings=StreamOptions.WithAudio(activeSettings,chosen);
                    audioNotice=sessionSettings!=null&&sessionSettings.Share.Split(',')[4]=="2"?
                        (chosen=="1"?"本次双端播放":"本次仅手机播放"):"";
                    NotifySession();
                }
                break;
            case "STOP":Stop();break;
            case "TOGGLE":if(running||busy)Stop();else Cast();break;
        }
        string channel=busy||running?(route=="无线 ADB"?"ADB":route=="USB ADB"?"USB":route=="系统共享"?"SHARE":"AUTO"):"AUTO";
        string extra=modern?"\t"+adbConfig+"\t"+channel+"\t"+(request!=""?activeSettings:config).Split(',')[4]:"";
        if(v3||follow)extra+="\t"+(follow&&AwaitingUnlock?"WAKE5-"+wakeChallenge:request!=""?fallbackNotice:"");
        if(follow&&v3){
            // Keep the durable settings in the original slots. The last fields are for display only.
            bool active=(busy||running)&&sessionSettings!=null;
            extra+="\t"+(active?SessionProfile(false):"")+"\t"+(active?SessionProfile(true):"");
        }
        if(a[2]=="SHARE_SOUND"&&request!=""&&a[3]==request+":1")extra+="\tAUDIO4";
        return "OK\t"+config+"\t"+(resuming||retryUntil!=0?"RETRY":request!=""?"ASK-"+request:running?"LIVE":busy?"STARTING":"IDLE")+"\t"+(running&&detail!=""?detail+"  /  ":"")+status+extra;
    }
    public void Approve(){
        if(pendingKey==""||(DateTime.UtcNow-offered).TotalSeconds>5)return;
        SelectPhone(pendingKey,true);
    }
    public void Forget(){
        phones.Remove(trusted);Stop();seen=DateTime.MinValue;recentUntil=0;NeedsAdbPort=false;hardwareChoice="h265";adbConfig=StreamOptions.WithoutSwitch(adbConfig);trusted=name=ip=pending=pendingKey="";Save();status="等待手机打开 MashiroCast";
    }
    public void Stop(){
        CancelPairing();
        if(files!=null){files.Dispose();files=null;}
        generation++;sessionSettings=null;activeAdb=activeSettings=null;
        fallbackNotice=audioNotice=streamSize=streamFormat=soundStats=detail="";
        ClearRetry();shareDeadline=0;resuming=false;identity=shareNonce=request="";
        route="自动选择投屏方式";busy=running=false;
        CloseSound();
        if(media!=null){
            var current=media;var reply=mediaResponse;media=null;mediaResponse=null;
            Task.Run(()=>{try{if(reply!=null)reply.WriteLine("STOP");}catch{}finally{current.Close();}});
        }
        if(player!=null)try{player.Kill();}catch{}
        player=null;status="已停止投屏";NotifySession();
    }
    ProcessStartInfo Info(string file,string args){
        var start=new ProcessStartInfo(Path.Combine(engine,file+".exe"),args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=engine,RedirectStandardError=true};
        if(file=="adb"||file=="scrcpy")processes.Configure(start,quit);
        return start;
    }
    string Adb(string args){
        var p=Info("adb",args);p.RedirectStandardInput=true;p.RedirectStandardOutput=true;
        using(var proc=new Process{StartInfo=p}){
            processes.Start(proc);
            var stdout=proc.StandardOutput.ReadToEndAsync();var stderr=proc.StandardError.ReadToEndAsync();
            proc.StandardInput.Close();
            if(!proc.WaitForExit(3000)){proc.Kill();throw new IOException("无线调试超时，请检查手机");}
            return stdout.Result+stderr.Result;
        }
    }
    string Find(string host,string port,CancellationToken cancel=default(CancellationToken)){
        Func<string,string> run=args=>cancel.CanBeCanceled?PairCommand(args,null,cancel,null):Adb(args);
        if(Wired(host)){
            string serial=host.Substring(4);
            return SafeSerial(serial)&&serial==cableSerial&&run("-s "+serial+" get-state").Trim()=="device"?serial:null;
        }
        if(!PhoneAddress(host))return null;
        var list=run("devices -l");
        var match=Regex.Match(list,@"(?m)^"+Regex.Escape(host)+@":([0-9]+)\s+device\b");
        if(match.Success&&PortOK(match.Groups[1].Value)&&(port==""||port==match.Groups[1].Value))
            return host+":"+match.Groups[1].Value;
        if(port==""){
            var services=MdnsServices(run);
            port=Endpoint(services,host,"connect");
            if(port==""){
                string service=WirelessSerial(list,host,run);
                if(service!=null)return service;
            }
            if(port==""&&!cancel.CanBeCanceled){
                // A freshly started adb daemon can still be resolving paired neighbors.
                lock(this)if(recentAddress==host&&Now()<recentUntil)port=recentPort;
                if(port==""){
                    Thread.Sleep(550);
                    services=MdnsServices(run);
                    port=Endpoint(services,host,"connect");
                }
            }
            if(port=="")return null;
            string online=OnlineService(list,services,host,port);
            if(online!=null)return online;
        }
        if(!PortOK(port))return null;
        var target=host+":"+port;
        try{
            run("connect "+target);
            if(run("-s "+target+" get-state").Trim()=="device")return target;
        }catch(IOException){}catch(TimeoutException){}
        // Auto-connect can win the race and register only the service serial,
        // even after an explicit connect to the current IP and port.
        var refreshed=run("devices -l");
        return WirelessSerial(refreshed,host,run);
    }
    readonly System.Collections.Generic.Queue<int> recent=new System.Collections.Generic.Queue<int>(10);
    void Sample(int fps){
        if(recent.Count>=10)recent.Dequeue();
        recent.Enqueue(fps);
    }
    string Recent(){return recent.Count<2?"":" · 近 "+recent.Count+" 次均值 "+recent.Average().ToString("0.#")+" FPS";}
    public string route="自动选择投屏方式";
    internal Func<string,string,string> Locate=null;
    internal bool NeedsAdbPort;
    // stdout and stderr can deliver lines concurrently. A definite lock always
    // takes precedence, even if another callback reported an API error first.
    internal sealed class ScreenReport {
        internal bool Locked;
        internal string Failure;
        internal void Read(string line){
            if(line==null||!line.Contains("MC_SCREEN "))return;
            lock(this){
                if(line.Contains("MC_SCREEN locked"))Locked=true;
                if(line.Contains("MC_SCREEN unavailable")){
                    var stage=Regex.Match(line,@"MC_SCREEN unavailable ((?:context|power|keyguard|device|display)\.[a-zA-Z0-9_.]{1,72})(?:\s|$)");
                    Failure=stage.Success?stage.Groups[1].Value:"unknown";
                }
            }
        }
    }
    // Called with the receiver locked, after the player and both log readers exit.
    bool ScreenStopped(int id,ScreenReport report,bool hadVideo,bool retry){
        if(id!=generation||quit||DesktopBlocked||sessionSettings==null)return true;
        if(report.Locked){
            if(hadVideo||retry)RetryAdb(id,true);
            else{Stop();status="手机已锁屏，请解锁后连接";NotifySession();}
            return true;
        }
        if(report.Failure==null)return false;
        // Keep only one diagnostic, never the full player log or the phone's identity.
        try{File.WriteAllText(Path.Combine(dir,"screen-guard.log"),"MC_SCREEN unavailable "+report.Failure);}
        catch(IOException){}catch(UnauthorizedAccessException){}
        if(!sessionSettings.RequireAdb&&!retry&&!hadVideo){
            Share(id,true,true);
        }else{
            Stop();
            status=hadVideo||retry?"无法核实屏幕状态，已停止投屏":"ADB 无法检查屏幕，请改用自动";
            NotifySession();
        }
        return true;
    }
    void Share(int id,bool foundAdb,bool checkFailed=false){
        lock(this){
            if(id!=generation)return;
            if(sessionSettings!=null&&sessionSettings.RequireAdb){
                Stop();NeedsAdbPort=!foundAdb&&!Wired(ip);
                status=foundAdb?"ADB 已连接，串流启动失败":
                    Wired(ip)?"USB 调试未连接，请确认授权":"ADB 未连接，请查连接端口";
                NotifySession();return;
            }
            recent.Clear();player=null;running=false;streamSize=streamFormat=audioNotice="";route="系统共享";
            fallbackNotice=foundAdb?"ADB 串流启动失败，已切换到系统共享":"手机未开启 ADB 或未授权此电脑，已切换到系统共享";
            if(sessionSettings.Share.Split(',')[4]=="2")fallbackNotice=foundAdb?
                "ADB 串流未启动，系统共享时手机仍会出声":"ADB 未开启或未授权，系统共享时手机仍会出声";
            if(checkFailed)fallbackNotice=sessionSettings.Share.Split(',')[4]=="2"?
                "ADB 无法检查屏幕，系统共享时手机仍会出声":"ADB 无法检查屏幕，请在手机上确认系统共享";
            fallbackEvent++;
            AskForScreen();
        }
    }
    public void Cast(bool retry=false,CastSettings snapshot=null){
        if(quit||DesktopBlocked||busy||running||trusted==""||retry&&(retryUntil==0||AwaitingUnlock||RetryExpired()))return;
        CancelPairing();
        if(!retry){
            soundStats=audioNotice="";sessionPlayback=playback;sessionSettings=snapshot??SavedSettings();
            ClearRetry();identity="";priorPort="";fallbackNotice="";
        }
        if(sessionSettings==null)return;
        NeedsAdbPort=false;
        bool adbOnly=sessionSettings.RequireAdb;
        Playback sync=sessionPlayback;
        bool foundAdb=false;
        streamSize=streamFormat="";activeAdb=null;
        recent.Clear();detail="";int id=++generation;string host=ip,selected=sessionSettings.Adb,preferred=sessionSettings.Hint??(sessionSettings.Adb==adbConfig?hardwareChoice:"h265");
        if(retry&&SafeSerial(cableSerial)&&cableSerial==identity)host="USB:"+identity;
        busy=true;if(!retry){route=adbOnly?(Wired(host)?"USB ADB":"无线 ADB"):"自动选择投屏方式";status="正在检查已授权的设备…";}NotifySession();
        Task.Run(()=>{
            try{
                var serial=Locate==null?Find(host,""):Locate(host,"");
                if(serial==null&&adbOnly&&!retry&&!Wired(host)&&Locate==null){
                    for(int i=0;i<3&&serial==null;i++){
                        Thread.Sleep(380*(i+1));
                        lock(this){
                            if(generation!=id)return;
                            if(ip!=host){Stop();status="手机地址已变化，请重新连接";return;}
                            status="等待无线 ADB 上线…";
                        }
                        serial=Find(host,"");
                    }
                }
                if(serial==null&&retry&&Locate==null&&!Wired(host)&&priorHost==host&&PortOK(priorPort)&&identity!="")
                    serial=Find(host,priorPort);
                if(serial==null){
                    lock(this)if(retry)RetryAdb(id);else Share(id,foundAdb);
                    return;
                }
                foundAdb=true;bool wired=Wired(host);
                string verified=DeviceIdentity(serial);
                lock(this){
                    if(id!=generation)return;
                    if(retry&&(identity==""||verified!=identity)){
                        if(verified!=""){Stop();status="设备已变化，请重新连接";}else RetryAdb(id);
                        return;
                    }
                    if(retry&&RetryExpired())return;
                    priorHost=host;
                    priorPort=!wired&&serial.StartsWith(host+":",StringComparison.Ordinal)?serial.Substring(host.Length+1):"";
                    identity=verified;route=wired?"USB ADB":"无线 ADB";status="正在连接手机…";NotifySession();
                }
                var attempts=new Queue<string>(StreamOptions.Attempts(selected,preferred));
                bool silentRetry=false;
                while(attempts.Count>0){
                    string candidate=attempts.Dequeue();
                    string settings=silentRetry?StreamOptions.WithAudio(candidate,"0"):candidate;
                    bool desktop=settings.Split(',')[6]=="2",hasSound=settings.Split(',')[4]!="0";
                    var start=Info("scrcpy","--serial="+serial+StreamOptions.Args(settings,wired,sync));
                    sync.ApplyOutput(start);
                    start.EnvironmentVariables["MC_AV_OFFSET_MS"]=sync.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    start.EnvironmentVariables["MC_VIDEO_HZ"]=settings.Split(',')[1];
                    if(!hasSound)start.EnvironmentVariables["MC_NO_AUDIO"]="1";
                    else start.EnvironmentVariables["MC_AUDIO_EXTRA"]=(settings.Split(',')[2]=="8"&&!wired?15:sync.Extra).ToString();
                    start.EnvironmentVariables["ADB"]=Path.Combine(engine,"adb.exe");
                    start.RedirectStandardOutput=true;
                    start.EnvironmentVariables.Remove("MC_AUDIO_PIPE");
                    using(var offer=hasSound&&!wired&&int.Parse(settings.Split(',')[2])>=50?OfferSound(host,id,start):null)
                    using(var transfer=PhoneFiles.Prepare(settings,serial,wired,start))
                    using(var gpu=localTest?null:new GpuPreference(start.FileName))
                    using(var p=new Process{StartInfo=start}){
                        var errors=new StringBuilder();
                        var rtx=new RtxStatus();
                        bool noSound=false;
                        var screen=new ScreenReport();
                        string ageDetail="",roundTrip="",audioTime="",outputMode="",backupStats="";
                        Action<string> audioEvent=line=>{
                            screen.Read(line);
                            if(line!=null&&line.Contains("MC_RTX "))lock(this){if(rtx.Read(line))return;}
                            if(line==null||!hasSound)return;
                            bool unavailable=line.Contains("MC_AUDIO unavailable")||line.Contains("Demuxer 'audio': stream explicitly disabled")
                                ||line.Contains("Audio disabled")||line.Contains("Audio recording error")||line.Contains("Audio encoder error")
                                ||line.Contains("Could not open audio")||line.Contains("Could not initialize audio")||line.Contains("Audio socket send timeout");
                            bool backup=line.Contains("MC_AUDIO playback");
                            if(!unavailable&&!backup)return;
                            lock(this)if(id==generation&&player==p){
                                noSound=unavailable;
                                activeAdb=noSound?StreamOptions.WithAudio(settings,"0"):settings;
                                audioNotice=noSound?"电脑未收到音频，已保留画面":"已切换到备用音频通道";
                                NotifySession();
                            }
                        };
                        p.ErrorDataReceived+=(sender,ev)=>{
                            if(ev.Data==null)return;
                            audioEvent(ev.Data);
                            if(errors.Length<8192)errors.AppendLine(ev.Data);
                        };
                        p.OutputDataReceived+=(sender,eventArgs)=>{
                            var line=eventArgs.Data;
                            if(line==null)return;
                            audioEvent(line);
                            if(line.Contains("MC_OUTPUT ")){outputMode=Playback.OutputInfo(line);return;}
                            if(line.Contains("MC_LANE ")){
                                var lane=Regex.Match(line,@"MC_LANE first=(\d+) received=(\d+)");
                                if(lane.Success)backupStats=" · 备用包抢先 "+lane.Groups[1].Value+" / "+lane.Groups[2].Value;
                                return;
                            }
                            if(line.Contains("MC_SINK ")){
                                var t=Regex.Match(line,@"delay=(\d+) period=\d+ missing=(\d+) dropped=(\d+)");
                                if(t.Success)audioTime=" · 采集至声卡约 "+(long.Parse(t.Groups[1].Value)/1000.0).ToString("0.0")+" ms · 缺样 "+t.Groups[2].Value+" · 过期采样 "+t.Groups[3].Value+Playback.PeakGap(Regex.Match(line,@" gap=(\d+)").Groups[1].Value);
                                var path=Regex.Match(line,@" age=(\d+) peakAge=(\d+) lead=(\d+)");
                                if(t.Success&&path.Success)audioTime+=Playback.SoundPath(path.Groups[1].Value,path.Groups[2].Value,path.Groups[3].Value);
                                return;
                            }
                            if(line.Contains("MC_CLOCK ")){
                                var probe=Regex.Match(line,@"best rtt=(\d+)us");
                                if(probe.Success)roundTrip=" · 起始往返 "+(long.Parse(probe.Groups[1].Value)/1000.0).ToString("0.0")+" ms";
                                return;
                            }
                            if(line.Contains("MC_AGE ")){
                                var age=Regex.Match(line,@"MC_AGE shown=(\d+) mean=(\d+)us peak=(\d+)us expired=(\d+)");
                                if(age.Success)lock(this)if(id==generation&&player==p){
                                    ageDetail=age.Groups[1].Value=="0"?"":" · 采集至渲染均值/峰值约 "+
                                        int.Parse(age.Groups[2].Value)/1000+"/"+int.Parse(age.Groups[3].Value)/1000+" ms";
                                    if(age.Groups[4].Value!="0")ageDetail+=" · 过期画面 "+age.Groups[4].Value;
                                }
                                return;
                            }
                            if(desktop&&line.StartsWith("INFO: Texture"))RestoreBorderless(p,id);
                            if(line.Contains("MC_RATE ")||line.StartsWith("INFO: Texture")){
                                lock(this)if(id==generation&&player==p){
                                    var texture=Regex.Match(line,@"^INFO: Texture(?: \([^)]+\))?:? (\d{2,5})x(\d{2,5})");
                                    if(texture.Success)streamSize=texture.Groups[1].Value+" × "+texture.Groups[2].Value;
                                    if(!running){
                                        activeAdb=noSound?StreamOptions.WithAudio(settings,"0"):settings;
                                        string codec=settings.Split(',')[3];
                                        streamFormat=codec=="av1"?"AV1":codec=="h264"?"H.264":"H.265";
                                        if(retry&&RetryExpired())return;
                                        busy=false;running=true;ClearRetry();status="正在投屏";NotifySession();
                                        detail=route+rtx.Detail+" · "+(settings.Split(',')[1]==selected.Split(',')[1]?"已连接":"已降低帧率上限");
                                    }
                                }
                            }
                            var sample=Regex.Match(line,@"^INFO: (\d{1,4}) fps\b");
                            if(sample.Success)lock(this)if(id==generation&&running&&player==p){
                                int rate=int.Parse(sample.Groups[1].Value);Sample(rate);
                                detail=route+rtx.Detail+" · 播放 "+rate+" FPS"+Recent()+roundTrip+ageDetail+outputMode+audioTime+backupStats;
                            }
                            if(!line.Contains("MC_RATE "))return;
                            var match=Regex.Match(line,@"MC_RATE (\d{1,5}) (\d{1,8}) (-?\d{1,3}) (-?\d{1,5}) ([01])");
                            if(!match.Success)return;
                            string signal=match.Groups[3].Value;
                            string radio=wired?"USB":signal=="0"?"链路反馈":signal+" dBm";
                            string target=(int.Parse(match.Groups[1].Value)/10.0).ToString("0.#");
                            string measured=(int.Parse(match.Groups[2].Value)/10.0).ToString("0.#");
                            lock(this)if(id==generation&&running)status=radio+" · "+(match.Groups[5].Value=="1"?"限速":"目标 "+target)+" · 实发 "+measured+" Mbps";
                        };
                        lock(this){
                            if(id!=generation)return;
                            processes.Start(p);player=p;
                            if(transfer!=null){
                                transfer.Drop+=(source,path)=>{
                                    var notify=PlayerFile;
                                    if(notify!=null)notify(source,path);
                                };
                                transfer.Start();
                            }
                            files=transfer;
                            if(offer!=null)offer.Pipe.DisposeLocalCopyOfClientHandle();
                            adbRoute=offer;
                            p.BeginOutputReadLine();p.BeginErrorReadLine();
                        }
                        if(!p.WaitForExit(10000))lock(this){if(id==generation&&!running&&!p.HasExited)p.Kill();}
                        p.WaitForExit();
                        lock(this){
                            if(id!=generation)return;
                            files=null;
                            if(adbRoute==offer)adbRoute=null;
                            player=null;bool hadVideo=running;running=false;
                            if(rtx.Rejected){
                                busy=false;ClearRetry();sessionSettings=null;activeAdb=null;
                                status=rtx.Failure;NotifySession();return;
                            }
                            if(ScreenStopped(id,screen,hadVideo,retry))return;
                            if(p.ExitCode==2&&(hadVideo||retry)){RetryAdb(id);return;}
                            if(p.ExitCode==0){Stop();status="投屏已结束";return;}
                            if(noSound&&!silentRetry){
                                silentRetry=true;
                                attempts=new Queue<string>(new[]{candidate}.Concat(attempts));
                                busy=true;status="音频不可用，正在恢复画面…";NotifySession();continue;
                            }
                            busy=true;status="正在重试视频编码…";
                            File.WriteAllText(Path.Combine(dir,"scrcpy-error.log"),errors.ToString());
                            if(hadVideo){RetryAdb(id);return;}
                        }
                    }
                }
            }catch(Exception ex){Debug.WriteLine(ex.Message);}
            lock(this)if(retry||id==generation&&running)RetryAdb(id);else Share(id,foundAdb);
        });
    }
    public void Dispose(){
        quit=true;
        try{
            if(cable!=null)cable.Stop();
            if(tcp!=null)tcp.Stop();
            if(udp!=null)udp.Close();
            lock(this)Stop();
            // WatchCable removes only its own reverse mapping before ADB exits.
            if(monitor!=null)monitor.Wait(800);
        }finally{processes.Dispose();}
    }
}




