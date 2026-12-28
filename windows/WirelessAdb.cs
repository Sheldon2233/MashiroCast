using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// adb 37 generates a fresh wireless-debugging invitation and matches the
// advertised pairing instance itself. Only decode its terminal graphics; never
// log the invitation, export a QR bitmap, or implement a second pairing protocol.
internal sealed class AdbQr {
    readonly List<string> rows=new List<string>();
    static readonly Regex Sgr=new Regex(@"\x1b\[[0-9;]*m");
    public bool[,] Add(string line){
        if(line==null||line.Length>4096)return null;
        var row=Sgr.Replace(line,"");
        if(row.Length<29||row.Length>89||row.Length%4!=1||Regex.IsMatch(row,"[^ ▀▄█]"))return null;
        if(rows.Count!=0&&rows[0].Length!=row.Length)rows.Clear();
        if(rows.Count==0&&row.Trim('█',' ').Length!=0)return null;
        rows.Add(row);
        int n=row.Length;
        if(rows.Count<(n+1)/2)return null;
        bool inverted=rows[0][0]==' ';
        var pixels=new bool[n,n];
        for(int y=0;y<n;y++)for(int x=0;x<n;x++){
            char c=rows[y/2][x];
            bool light=c=='█'||c==((y&1)==0?'▀':'▄');
            pixels[x,y]=inverted?light:!light;
        }
        rows.Clear();
        // Refuse truncated output or an incompatible terminal layout.
        for(int y=0;y<n;y++)for(int x=0;x<n;x++)
            if((x<4||y<4||x>=n-4||y>=n-4)&&pixels[x,y])return null;
        foreach(int left in new[]{4,n-11})foreach(int top in new[]{4,n-11}){
            if(left!=4&&top!=4)continue;
            for(int y=0;y<7;y++)for(int x=0;x<7;x++)
                if(pixels[x+left,y+top]!=(Math.Max(Math.Abs(x-3),Math.Abs(y-3))!=2))return null;
        }
        return pixels;
    }
}

partial class Receiver {
    internal enum PairMode { Scan, Code, Connect }
    internal enum PairStep { Starting, Scanning, Pairing, Connecting, Ready, NeedPort, Failed }
    internal sealed class PairStatus {
        internal readonly PairStep Step;
        internal readonly string Message,Host;
        internal readonly bool[,] Pixels;
        internal PairStatus(PairStep step,string message,string host="",bool[,] pixels=null){
            Step=step;Message=message;Host=host;Pixels=pixels;
        }
    }
    internal static bool PhoneAddress(string text){
        IPAddress addr;
        return text!=null&&IPAddress.TryParse(text,out addr)&&addr.AddressFamily==AddressFamily.InterNetwork
            &&addr.ToString()==text&&!IPAddress.IsLoopback(addr)&&Local(addr);
    }
    internal static bool PairFields(string input,string port,out string host,out string number){
        host=(input??"").Trim();number=(port??"").Trim();
        int split=host.IndexOf(':');
        if(split>=0){
            var part=host.Substring(split+1);
            if(!PortOK(part)||number!=""&&number!=part)return false;
            host=host.Substring(0,split);number=part;
        }
        return PhoneAddress(host)&&(number==""||PortOK(number));
    }
    internal static string PairedAddress(string response){
        var m=Regex.Match(response??"", @"(?i)\bSuccessfully paired (?:to|with)\s+([0-9.]+):([0-9]+)(?=\s|$)");
        return m.Success&&PhoneAddress(m.Groups[1].Value)&&PortOK(m.Groups[2].Value)?m.Groups[1].Value:"";
    }
    public static bool PortOK(string s){
        ushort n;return s!=null&&Regex.IsMatch(s,@"\A[0-9]{1,5}\z")&&UInt16.TryParse(s,out n)&&n>0;
    }
    public static string Endpoint(string list,string host,string type){
        if(type!="connect"&&type!="pairing"||!PhoneAddress(host))return "";
        string port="";
        foreach(string row in (list??"").Split('\n')){
            if(!Regex.IsMatch(row,@"(?:^|[\s.])_adb-tls-"+type+@"\._tcp(?:\.local)?\.?\s",RegexOptions.IgnoreCase))continue;
            var m=Regex.Match(row,@"(?:^|\s)"+Regex.Escape(host)+@":([0-9]+)(?=\s|$)");
            if(!m.Success||!PortOK(m.Groups[1].Value))continue;
            if(port!=""&&port!=m.Groups[1].Value)return ""; // Ambiguous, ask instead of guessing.
            port=m.Groups[1].Value;
        }
        return port;
    }
    // Newer platform-tools may auto-connect and keep only the service serial
    // in "devices -l", even when the mDNS list has not caught up. Never use
    // the first device: match the exact LAN address of the requested phone.
    internal static string WirelessSerial(string list,string host,Func<string,string> run){
        if(!PhoneAddress(host))return null;
        int remaining=4;
        foreach(string row in list.Split('\n')){
            var m=Regex.Match(row,@"^(adb-[A-Za-z0-9._-]+\._adb-tls-connect\._tcp\.?)\s+device\b");
            if(!m.Success||!SafeSerial(m.Groups[1].Value))continue;
            if(--remaining<0)break;
            var id=m.Groups[1].Value;
            string addresses;
            try{addresses=run("-s "+id+" shell ip -o -4 addr show");}
            catch(IOException){continue;}
            catch(TimeoutException){continue;}
            if(Regex.IsMatch(addresses,@"(?:^|\s)inet\s+"+Regex.Escape(host)+@"/[0-9]{1,2}(?:\s|$)"))return id;
        }
        return null;
    }
    static string MdnsServices(Func<string,string> run){
        try{return run("mdns services");}
        catch(IOException){return "";}
        catch(TimeoutException){return "";}
    }
    static string OnlineService(string list,string services,string host,string port){
        if(!PortOK(port))return null;
        foreach(string row in services.Split('\n')){
            if(Endpoint(row,host,"connect")!=port)continue;
            string name=row.Trim().Split(' ','\t')[0];
            name=Regex.Replace(name,@"\._adb-tls-connect\._tcp(?:\.local)?\.?$","",RegexOptions.IgnoreCase);
            string service=name+"._adb-tls-connect._tcp";
            if(SafeSerial(service)&&Regex.IsMatch(list,@"(?m)^"+Regex.Escape(service)+@"\s+device\b"))return service;
        }
        return null;
    }
    internal delegate string AdbRunner(string args,string secret,CancellationToken cancel,Action<string> output);
#if ISOLATED_TEST
    internal AdbRunner PairTest;
#endif
    string PairCommand(string args,string secret,CancellationToken cancel,Action<string> output){
        cancel.ThrowIfCancellationRequested();
#if ISOLATED_TEST
        if(PairTest!=null)return PairTest(args,secret,cancel,output);
        if(localTest)throw new InvalidOperationException("Test pairing must use a fixture");
#endif
        bool scan=args=="pair --qr";
        var info=Info("adb",args);
        info.RedirectStandardInput=info.RedirectStandardOutput=true;
        info.StandardOutputEncoding=info.StandardErrorEncoding=Encoding.UTF8;
        using(var p=new Process{StartInfo=info}){
            var result=new StringBuilder();
            DataReceivedEventHandler read=(sender,e)=>{
                if(e.Data==null||cancel.IsCancellationRequested)return;
                lock(result){
                    if(output!=null)output(e.Data);
                    if(scan&&!e.Data.Contains("Successfully paired"))return;
                    if(result.Length<65536)result.AppendLine(e.Data);
                }
            };
            p.OutputDataReceived+=read;p.ErrorDataReceived+=read;
            processes.Start(p);
            Action kill=()=>{try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}};
            using(cancel.Register(kill)){
                try{
                    p.BeginOutputReadLine();p.BeginErrorReadLine();
                    // The code must not appear in the process command line or a log.
                    if(secret!=null)p.StandardInput.Write(secret+"\n");
                    p.StandardInput.Close();
                    if(!p.WaitForExit(scan?120000:secret!=null?12000:4500))throw new TimeoutException();
                    p.WaitForExit(); // drain the asynchronous output callbacks
                    cancel.ThrowIfCancellationRequested();
                    lock(result)return result.ToString();
                }finally{kill();}
            }
        }
    }
    internal sealed class PairSession {
        readonly Receiver owner;
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        readonly Stopwatch watch=Stopwatch.StartNew();
        internal int Seconds {get{return Math.Max(0,120-(int)watch.Elapsed.TotalSeconds);}}
        internal volatile PairStatus State=new PairStatus(PairStep.Starting,"正在准备无线调试…");
        internal bool Cancelled {get{return stop.IsCancellationRequested;}}
        internal PairSession(Receiver r){owner=r;}
        internal void Cancel(){
            stop.Cancel();
            State=new PairStatus(PairStep.Failed,"本次配对已取消");
        }
        void Set(PairStep step,string text,string host="",bool[,] qr=null){
            lock(owner)if(owner.pairSession==this&&!Cancelled)State=new PairStatus(step,text,host,qr);
        }
        internal void Start(PairMode mode,string host,string port,string code){
            Task.Run(()=>Run(mode,host,port,code));
        }
        void Run(PairMode mode,string host,string port,string code){
            var cancel=stop.Token;
            bool paired=false;
            try{
                if(mode!=PairMode.Connect){
                    string result;
                    if(mode==PairMode.Scan){
                        var qr=new AdbQr();
                        result=owner.PairCommand("pair --qr",null,cancel,line=>{
                            var pixels=qr.Add(line);
                            if(pixels!=null)Set(PairStep.Scanning,"请用手机的无线调试扫码",qr:pixels);
                        });
                    }else{
                        if(port==""){
                            Set(PairStep.Pairing,"正在查找配对端口…");
                            for(int i=0;i<3&&port=="";i++){
                                if(i>0)Task.Delay(650,cancel).GetAwaiter().GetResult();
                                port=Endpoint(owner.PairCommand("mdns services",null,cancel,null),host,"pairing");
                            }
                            if(port==""){Set(PairStep.Failed,"未找到配对端口，请填入手机弹窗里的端口");return;}
                        }
                        Set(PairStep.Pairing,"正在核对配对码…");
                        result=owner.PairCommand("pair "+host+":"+port,code,cancel,null);
                        code=null;
                    }
                    cancel.ThrowIfCancellationRequested();
                    var address=PairedAddress(result);
                    if(mode==PairMode.Scan&&address==""&&Regex.IsMatch(result,@"(?i)\bSuccessfully paired (?:to|with)\s+")){
                        // For an IPv6 or hostname response, do not guess which LAN phone scanned.
                        Set(PairStep.NeedPort,"已配对，请填写手机的 IPv4 和连接端口");return;
                    }
                    if(address==""||mode==PairMode.Code&&address!=host){
                        Set(PairStep.Failed,mode==PairMode.Scan?"扫码未完成，请刷新二维码或改用配对码":"配对未通过，请检查端口并获取新的六位码");return;
                    }
                    host=address;paired=true;
                    port=""; // Android closes the pairing server. Never connect to that port.
                }
                Set(PairStep.Connecting,paired?"配对成功，正在连接手机…":"正在验证无线连接…",host);
                for(int i=0;i<(paired?5:1);i++){
                    if(i>0)Task.Delay(400*i,cancel).GetAwaiter().GetResult();
                    string serial=owner.Find(host,port,cancel);
                    if(serial==null)continue;
                    lock(owner){
                        if(owner.pairSession!=this||Cancelled)return;
                        if(serial.StartsWith(host+":",StringComparison.Ordinal)){
                            owner.recentAddress=host;owner.recentPort=serial.Substring(host.Length+1);
                            owner.recentUntil=Now()+300000;
                        }
                        if(owner.ip==host){
                            owner.NeedsAdbPort=false;
                            if(owner.trusted!="")owner.status="无线 ADB 已连接";
                        }
                        Set(PairStep.Ready,"无线 ADB 已连接",host);
                    }
                    return;
                }
                if(!paired){Set(PairStep.Failed,"连接失败，请核对无线调试主页的连接端口");return;}
            }catch(OperationCanceledException){return;}
            catch(TimeoutException){
                if(!paired){Set(PairStep.Failed,mode==PairMode.Scan?"二维码已过期，请刷新":"连接超时，请确认手机与电脑在同一局域网");return;}
            }catch(Exception){
                if(!paired){Set(PairStep.Failed,"无线调试不可用，请检查网络和随包的 adb.exe");return;}
            }
            Set(PairStep.NeedPort,"已配对，请填写无线调试主页的连接端口",host);
        }
    }
    string recentAddress="",recentPort="";
    long recentUntil;
    PairSession pairSession;
    internal bool allowAdb {get{return pairSession!=null;}}
    internal PairSession BeginPairing(PairMode mode,string host="",string port="",string code=""){
        lock(this){
            if(quit||DesktopBlocked||busy||running)return null;
            if(mode!=PairMode.Scan&&(!PhoneAddress(host)||(port!=""&&!PortOK(port))))return null;
            if(mode==PairMode.Code&&(code==null||!Regex.IsMatch(code,@"\A[0-9]{6}\z")))return null;
            if(mode==PairMode.Connect&&!PortOK(port))return null;
            CancelPairing();
            var session=pairSession=new PairSession(this);
            session.Start(mode,host,port,code);
            return session;
        }
    }
    internal void CancelPairing(PairSession expected=null){
        lock(this){
            var old=pairSession;
            if(old==null||expected!=null&&expected!=old)return;
            pairSession=null;old.Cancel();
        }
    }
}
