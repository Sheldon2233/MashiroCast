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

static class StreamOptions {
    public static string[] Levels={"720,30,8,h264,1,0,0,0","720,60,20,h264,1,0,0,0","1080,60,20,h264,1,0,0,0",
        "1440,60,100,auto,1,0,0,0","0,60,100,auto,1,0,0,0"};
    public static string[][] Choices={
        "0 720 1080 1440".Split(' '),"30 45 60 90 120".Split(' '),
        "8 20 100".Split(' '),"h264 h265 av1 auto".Split(' '),
        "0 1 2".Split(' '),"0 1".Split(' '),"0 1 2".Split(' '),"0 1".Split(' ')};
    // Zero means native. 1440 selects a 1440x2560 canvas. Other values select the short edge.
    public static string Native(string s){
        string[] a=s.Split(',');
        if(a.Length!=8&&a.Length!=9)return s;
        if(a[0]!="720"&&a[0]!="1080"&&a[0]!="1440")a[0]="0";
        if("4 8 12 16 20 25 30 40 50 60 80 100".Split(' ').Contains(a[2])){
            int old=int.Parse(a[2]);a[2]=old<20?"8":old<100?"20":"100";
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
    public static string Args(string config,bool usb=false){
        if(!Valid(config)) throw new ArgumentException();
        var v=config.Split(',');
        return " --window-title=MashiroCast --print-fps --video-buffer=0 --hwdec=d3d11va --render-driver=direct3d11"+(v[0]=="0"?"":" --max-size="+v[0])+" --no-downsize-on-error --max-fps="+v[1]+" --video-bit-rate="+v[2]+"M --video-codec="+(v[3]=="auto"?"h265":v[3])+" --video-codec-options=frame-rate="+v[1]+",max-bframes=0"+(usb?",mc-wired=1":"")+
        (v[4]=="0"?" --no-audio":(v[4]=="1"?" --audio-source=playback --audio-dup":" --audio-source=output --require-audio")+
            " --audio-output-buffer=5 --audio-buffer="+(usb?"15":v[2]=="8"?"30":"20")+" --audio-codec="+(v[2]=="8"?"opus":"raw"))+(v[5]=="0"?" --no-control":" --no-clipboard-autosync")+WindowArgs(v[6])+(v[7]=="1"?" --always-on-top":"");
    }
}
// Freeze both routes at the start gesture, including unsaved edits. No preference writes.
sealed class CastSettings {
    public readonly string Share,Adb,Hint;
    public CastSettings(string share,string adb,string hint=null){
        if(!StreamOptions.Valid(share)||!StreamOptions.Valid(adb)||adb.Split(',').Length!=8)
            throw new ArgumentException("Invalid stream settings");
        Share=share;Adb=adb;Hint=hint;
    }
}
partial class Receiver : IDisposable {
    internal CastSettings sessionSettings;
    public string fallbackNotice="";
    public int fallbackEvent;
    public CastSettings SavedSettings(){return new CastSettings(config,adbConfig);}

#if ISOLATED_TEST
    public const int Port=42761;
#else
    public const int Port=42751;
#endif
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
            allowAdb=false;manual="";hardwareChoice="h265";setup=false;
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
    public bool busy, setup, running;
    public string manual="";
    public readonly string dir, engine;
    volatile bool quit;
    TcpListener tcp;
    UdpClient udp;
    X509Certificate2 cert;
    string pin;
    Process player;
    int generation;
    public Receiver(string path,string bin){
        dir=path;engine=bin;
        Directory.CreateDirectory(dir);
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
        tcp=new TcpListener(addr,Port);tcp.Start(8);
        udp=new UdpClient(new IPEndPoint(addr,Port));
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
    public bool Online {get{return trusted!="" && (DateTime.UtcNow-seen).TotalSeconds<5;}}
    public string Handle(string line,string host){
        var a=line.Split('\t');
        if(a.Length!=4||!Regex.IsMatch(a[0],"^[A-F0-9]{64}$"))return "BUSY";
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
        if(!Online&&!running&&!busy&&status=="等待手机打开 MashiroCast")status="已配对，随时可以投屏";
        seen=DateTime.UtcNow;
        phones[trusted].Last=seen;
        if(ip!=host||name!=phone){if(ip!=host){manual="";if(!running&&!busy)status="已配对，随时可以投屏";}ip=host;name=phone;Save();}
        bool common=a[2]=="SAVE_ADB"||a[2]=="SAVE_SHARE";
        bool setting=common||a[2]=="SET_ADB"||a[2]=="SET_SHARE";
        bool v3=a[3].StartsWith("V3:")&&!setting;
        CastSettings incoming=null;
        if(v3){
            var fields=a[3].Split(':');
            if(fields.Length<2||!(fields[1]=="h264"||fields[1]=="h265"||fields[1]=="av1"))return "INVALID";
            if(a[2]=="START3"||a[2]=="TOGGLE3"){
                if(fields.Length!=4)return "INVALID";
                try{incoming=new CastSettings(fields[2],fields[3],fields[1]);}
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
            case "STOP":Stop();break;
            case "TOGGLE":if(running||busy)Stop();else Cast();break;
        }
        string channel=busy||running?(route=="无线 ADB"?"ADB":route=="USB ADB"?"USB":route=="系统共享"?"SHARE":"AUTO"):"AUTO";
        string extra=modern?"\t"+adbConfig+"\t"+channel+"\t"+(request!=""?activeSettings:config).Split(',')[4]:"";
        if(v3)extra+="\t"+(request!=""?fallbackNotice:"");
        return "OK\t"+config+"\t"+(resuming||retryUntil!=0?"RETRY":request!=""?"ASK-"+request:running?"LIVE":busy?"STARTING":setup?"PAIR":"IDLE")+"\t"+(running&&detail!=""?detail+"  /  ":"")+status+extra;
    }
    public void Approve(){
        if(pendingKey==""||(DateTime.UtcNow-offered).TotalSeconds>5)return;
        SelectPhone(pendingKey,true);
    }
    public void Forget(){
        phones.Remove(trusted);Stop();seen=DateTime.MinValue;allowAdb=false;hardwareChoice="h265";adbConfig=StreamOptions.WithoutSwitch(adbConfig);trusted=name=ip=pending=pendingKey=manual="";setup=false;Save();status="等待手机打开 MashiroCast";
    }
    public void Stop(){
        generation++;sessionSettings=null;fallbackNotice="";retryUntil=shareDeadline=0;resuming=false;identity="";route="自动选择投屏方式";detail="";busy=running=false;request="";if(media!=null){
            var current=media;var reply=mediaResponse;media=null;
            Task.Run(()=>{try{if(reply!=null)reply.WriteLine("STOP");}catch{}finally{current.Close();}});
        }
        if(player!=null)try{player.Kill();}catch{}
        player=null;status="已停止投屏";
    }
    ProcessStartInfo Info(string file,string args){
        return new ProcessStartInfo(Path.Combine(engine,file+".exe"),args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=engine,RedirectStandardError=true};
    }
    string Adb(string args,string input=null){
        var p=Info("adb",args);p.RedirectStandardInput=true;p.RedirectStandardOutput=true;
        using(var proc=Process.Start(p)){
            var stdout=proc.StandardOutput.ReadToEndAsync();var stderr=proc.StandardError.ReadToEndAsync();
            if(input!=null)proc.StandardInput.WriteLine(input);proc.StandardInput.Close();
            if(!proc.WaitForExit(args.StartsWith("pair ")?12000:3000)){proc.Kill();throw new IOException("无线调试超时，请检查手机");}
            return stdout.Result+stderr.Result;
        }
    }
    public static bool PortOK(string s){ushort n;return Regex.IsMatch(s,"^[0-9]{1,5}$")&&UInt16.TryParse(s,out n)&&n>0;}
    public static string Endpoint(string list,string host,string type){
        foreach(string line in list.Split('\n')){
            if(!line.Contains("_adb-tls-"+type+"._tcp"))continue;
            var m=Regex.Match(line,@"(?:^|\s)"+Regex.Escape(host)+@":(\d+)(?:\s|$)");
            if(m.Success&&PortOK(m.Groups[1].Value))return m.Groups[1].Value;
        }
        return "";
    }
    public void Pair(string port,string code,CastSettings snapshot=null){
        if(!allowAdb||busy||running||trusted==""||!Regex.IsMatch(code,"^[0-9]{6}$")||(port!=""&&!PortOK(port)))return;
        snapshot=snapshot??SavedSettings();int id=++generation;string host=ip;busy=true;status="正在配对无线调试…";
        Task.Run(()=>{
            try{
                if(port=="")port=Endpoint(Adb("mdns services"),host,"pairing");
                if(port=="")throw new IOException("请填写手机配对弹窗中的端口");
                var result=Adb("pair "+host+":"+port,code);
                if(!result.Contains("Successfully paired"))throw new IOException("配对失败，请核对配对端口和新配对码");
                Thread.Sleep(1400);
                lock(this){if(id!=generation)return;busy=false;setup=false;Cast(false,snapshot);}
            }catch(Exception e){Failed(id,e.Message,true);}
        });
    }
    void Failed(int id,string msg,bool pair){
        lock(this){if(id!=generation)return;player=null;busy=running=false;setup=pair;status=msg.Replace('\n',' ').Replace('\r',' ').Replace('\t',' ');}
    }
    string Find(string host,string port){
        if(Wired(host)){
            string serial=host.Substring(4);
            return SafeSerial(serial)&&serial==cableSerial&&Adb("-s "+serial+" get-state").Trim()=="device"?serial:null;
        }
        var list=Adb("devices -l");
        var match=Regex.Match(list,@"(?m)^"+Regex.Escape(host)+@":(\d+)\s+device\b");
        if(match.Success&&port=="")return host+":"+match.Groups[1].Value;
        if(port==""){
            var services=Adb("mdns services");
            port=Endpoint(services,host,"connect");
            if(port==""){
                // A freshly started adb daemon can still be resolving paired neighbors.
                Thread.Sleep(550);
                services=Adb("mdns services");
                port=Endpoint(services,host,"connect");
                if(port=="")return null;
            }
            foreach(string row in services.Split('\n')){
                if(Endpoint(row,host,"connect")!=port)continue;
                var service=row.Trim().Split(' ','\t')[0]+"._adb-tls-connect._tcp";
                if(Regex.IsMatch(service,@"^[a-zA-Z0-9._-]+$")&&Regex.IsMatch(list,@"(?m)^"+Regex.Escape(service)+@"\s+device\b"))return service;
            }
        }
        if(!PortOK(port))return null;
        var target=host+":"+port;
        Adb("connect "+target);
        return Adb("-s "+target+" get-state").Trim()=="device"?target:null;
    }
    readonly System.Collections.Generic.Queue<int> recent=new System.Collections.Generic.Queue<int>(10);
    void Sample(int fps){
        if(recent.Count>=10)recent.Dequeue();
        recent.Enqueue(fps);
    }
    string Recent(){return recent.Count<2?"":" · 近 "+recent.Count+" 次均值 "+recent.Average().ToString("0.#")+" FPS";}
    public string route="自动选择投屏方式";
    internal Func<string,string,string> Locate=null;
    void Share(int id,bool foundAdb){
        lock(this){
            if(id!=generation)return;
            recent.Clear();player=null;running=false;route="系统共享";
            fallbackNotice=foundAdb?"ADB 串流启动失败，已切换到系统共享":"手机未开启 ADB 或未授权此电脑，已切换到系统共享";
            fallbackEvent++;
            AskForScreen();
        }
    }
    public void Cast(bool retry=false,CastSettings snapshot=null){
        if(busy||running||trusted=="")return;
        if(!retry){
            sessionSettings=snapshot??SavedSettings();
            retryUntil=0;identity="";priorPort="";fallbackNotice="";
        }
        if(sessionSettings==null)return;
        bool foundAdb=false;
        recent.Clear();detail="";int id=++generation;string host=ip,selected=sessionSettings.Adb,preferred=sessionSettings.Hint??(sessionSettings.Adb==adbConfig?hardwareChoice:"h265"),port=manual;manual="";
        if(retry&&SafeSerial(cableSerial)&&cableSerial==identity)host="USB:"+identity;
        busy=true;setup=false;if(!retry){route="自动选择投屏方式";status="正在检查已授权的设备…";}
        Task.Run(()=>{
            try{
                var serial=Locate==null?Find(host,port):Locate(host,port);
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
                    if(retry&&((identity!=""&&verified!=identity)||(identity==""&&(!Online||host!=priorHost)))){RetryAdb(id);return;}
                    if(retry&&Now()>=retryUntil){Stop();status="重连超时，请重新连接";return;}
                    priorHost=host;
                    priorPort=!wired&&serial.StartsWith(host+":",StringComparison.Ordinal)?serial.Substring(host.Length+1):"";
                    identity=verified;route=wired?"USB ADB":"无线 ADB";status="正在连接手机…";
                }
                foreach(string settings in StreamOptions.Attempts(selected,preferred)){
                    bool desktop=settings.Split(',')[6]=="2";
                    var start=Info("scrcpy","--serial="+serial+StreamOptions.Args(settings,wired));
                    start.EnvironmentVariables["ADB"]=Path.Combine(engine,"adb.exe");
                    start.RedirectStandardOutput=true;
                    using(var gpu=localTest?null:new GpuPreference(start.FileName))
                    using(var p=new Process{StartInfo=start}){
                        p.OutputDataReceived+=(sender,eventArgs)=>{
                            var line=eventArgs.Data;
                            if(line==null)return;
                            if(desktop&&line.StartsWith("INFO: Texture"))RestoreBorderless(p,id);
                            if(line.Contains("MC_RATE ")||line.StartsWith("INFO: Texture")){
                                lock(this)if(id==generation&&player==p&&!running){
                                    busy=false;running=true;retryUntil=0;status="正在投屏";
                                    detail=route+" · "+(settings.Split(',')[1]==selected.Split(',')[1]?"已连接":"已降低帧率上限");
                                }
                            }
                            var sample=Regex.Match(line,@"^INFO: (\d{1,4}) fps\b");
                            if(sample.Success)lock(this)if(id==generation&&running&&player==p){
                                int rate=int.Parse(sample.Groups[1].Value);Sample(rate);
                                detail=route+" · 播放 "+rate+" FPS"+Recent();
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
                        lock(this){if(id!=generation)return;p.Start();player=p;p.BeginOutputReadLine();}
                        var errors=p.StandardError.ReadToEndAsync();
                        if(!p.WaitForExit(10000))lock(this){if(id==generation&&!running&&!p.HasExited)p.Kill();}
                        p.WaitForExit();
                        lock(this){
                            if(id!=generation)return;
                            player=null;bool hadVideo=running;running=false;
                            if(p.ExitCode==2&&hadVideo){RetryAdb(id);return;}
                            if(p.ExitCode==0){busy=false;status="投屏已结束";return;}
                            busy=true;status="正在重试视频编码…";
                            File.WriteAllText(Path.Combine(dir,"scrcpy-error.log"),errors.Result);
                            if(hadVideo)break;
                        }
                    }
                }
            }catch(Exception ex){Debug.WriteLine(ex.Message);}
            lock(this)if(retry&&retryUntil!=0)RetryAdb(id);else Share(id,foundAdb);
        });
    }
    public void Dispose(){quit=true;if(cable!=null)cable.Stop();if(tcp!=null)tcp.Stop();if(udp!=null)udp.Close();lock(this)Stop();if(monitor!=null)monitor.Wait(1200);}
}




