using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Mode=Receiver.PairMode;
using Step=Receiver.PairStep;

partial class Test {
    static bool Until(Func<bool> test,int ms=3000){
        var start=System.Diagnostics.Stopwatch.StartNew();
        while(!test()&&start.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(15);}
        return test();
    }
    static void PairingTests(string parent,string engine){
        const string ip="192.168.2.45",other="192.168.2.4";
        const string services="studio-EXAMPLE\t_adb-tls-pairing._tcp.\t192.168.2.45:40200\r\n"+
            "adb-other\t_adb-tls-connect._tcp\t192.168.2.4:40001\n"+
            "adb-match\t_adb-tls-connect._tcp.local.\t192.168.2.45:40880\n";
        string host,port;
        Assert(Receiver.PairFields(" "+ip+":40200 ","",out host,out port)&&host==ip&&port=="40200","paste an IPv4 pairing endpoint on an unbound desktop");
        Assert(!Receiver.PairFields(ip+":40200","40880",out host,out port)&&!Receiver.PairFields(ip,"0",out host,out port)
            &&!Receiver.PairFields("127.0.0.1","50000",out host,out port)&&!Receiver.PhoneAddress("8.8.8.8")
            &&!Receiver.PhoneAddress("10.10.10.1 -s rogue")&&!Receiver.PortOK("6666\n"),"reject ambiguous ports, non-LAN and malformed targets");
        Assert(Receiver.Endpoint(services,ip,"pairing")=="40200"&&Receiver.Endpoint(services,ip,"connect")=="40880"
            &&Receiver.Endpoint(services,other,"connect")=="40001","match exact address and separate Android pairing and debug ports");
        Assert(Receiver.Endpoint(services+"extra _adb-tls-pairing._tcp "+ip+":45555",ip,"pairing")=="","never guess which pairing endpoint to use");
        var names="adb-foreign._adb-tls-connect._tcp\tdevice x\nadb-off._adb-tls-connect._tcp offline\n"+
            "adb-target._adb-tls-connect._tcp device x\nUSB999 device usb:1\n";
        var calls=new List<string>();
        var serial=Receiver.WirelessSerial(names,ip,args=>{
            calls.Add(args);return "3: wlan0 inet "+(args.Contains("target")?ip:"192.168.2.145")+"/24 scope global wlan0";
        });
        Assert(serial=="adb-target._adb-tls-connect._tcp"&&calls.Count==2&&calls.All(x=>x.EndsWith("shell ip -o -4 addr show")),
            "service serial after mDNS disappears is bound by exact IP, ignoring offline and USB");
        Assert(Receiver.WirelessSerial(names,ip,args=>"inet "+other+"/24 scope global")==null,"never use the only other wireless phone");
        Assert(Receiver.PairedAddress("Enter pairing code: Successfully paired to "+ip+":40200 [guid=adb-target]")==ip
            &&Receiver.PairedAddress("failed to pair to "+ip+":40200")=="","require a positive pairing result");
        using(var r=new Receiver(Path.Combine(parent,"wireless"),engine)){
            r.localTest=true;
            Assert(r.BeginPairing(Mode.Code,ip,"40200","12345")==null&&r.BeginPairing(Mode.Connect,ip)==null,
                "invalid code and missing connection port cannot launch commands");
            const string ok="Successfully paired to "+ip+":40200 [guid=adb-match]";
            calls.Clear();
            int discovery=0;
            r.PairTest=(args,secret,cancel,output)=>{
                calls.Add(args);
                if(args=="mdns services")return ++discovery==2?"":services;
                if(args=="pair "+ip+":40200"&&secret=="012345")return ok;
                if(args=="-s "+ip+":40880 get-state")return "device\n";
                return "";
            };
            var p=r.BeginPairing(Mode.Code,ip,"","012345");
            Assert(p!=null&&Until(()=>p.State.Step==Step.Ready)&&p.State.Host==ip&&r.trusted==""&&!r.running&&!r.busy,
                "six-digit pairing before TLS trust waits for delayed ADB connection without auto-casting");
            Assert(calls.Contains("connect "+ip+":40880")&&!calls.Contains("connect "+ip+":40200")&&calls.All(x=>!x.Contains("012345")),
                "code goes via stdin; connect never reuses the pairing port");
            r.PairTest=(args,secret,cancel,output)=>args=="pair --qr"?ok:args=="devices -l"?names:args.Contains("adb-target")?"inet "+ip+"/24 ":"";
            var q=r.BeginPairing(Mode.Scan);
            Assert(p.Cancelled&&Until(()=>q.State.Step==Step.Ready)&&q.State.Host==ip,"scan before app discovery connects by authorized service name");
            r.PairTest=(args,secret,cancel,output)=>args=="pair --qr"?ok:args=="mdns services"?services:
                args=="devices -l"?"adb-match._adb-tls-connect._tcp\tdevice product:test":"";
            q=r.BeginPairing(Mode.Scan);
            Assert(Until(()=>q.State.Step==Step.Ready)&&q.State.Host==ip,"scan with mDNS auto-connection accepts matching service");
            r.PairTest=(args,secret,cancel,output)=>args=="pair --qr"?ok:args=="mdns services"?
                "adb-match._adb-tls-connect._tcp.local.\t"+ip+":40880\n":
                args=="devices -l"?"adb-match._adb-tls-connect._tcp\tdevice product:test":"";
            q=r.BeginPairing(Mode.Scan);
            Assert(Until(()=>q.State.Step==Step.Ready),"fully qualified service name resolves to the connected serial");
            r.PairTest=(args,secret,cancel,output)=>args=="pair --qr"?"Successfully paired to test.local:40200":
                ThrowTimeout();
            q=r.BeginPairing(Mode.Scan);
            Assert(Until(()=>q.State.Step==Step.NeedPort)&&q.State.Host=="","successful hostname QR requests IPv4 without guessing another phone");
            r.PairTest=(args,secret,cancel,output)=>args.StartsWith("pair ")?ok:ThrowTimeout();
            q=r.BeginPairing(Mode.Code,ip,"40200","123456");
            Assert(Until(()=>q.State.Step==Step.NeedPort)&&q.State.Host==ip,"paired but not connected offers the Android home-page port");
            r.PairTest=(args,secret,cancel,output)=>args=="-s "+ip+":40880 get-state"?"device":"";
            q=r.BeginPairing(Mode.Connect,ip,"40880");
            Assert(Until(()=>q.State.Step==Step.Ready),"manual connect checks device state");
            int lists=0;
            r.PairTest=(args,secret,cancel,output)=>args=="devices -l"?(++lists==1?"":names):
                args.Contains("adb-foreign")?ThrowTimeout():args.Contains("adb-target")?"inet "+ip+"/24 ":"";
            q=r.BeginPairing(Mode.Connect,ip,"40880");
            Assert(Until(()=>q.State.Step==Step.Ready)&&lists==2,"manual connect tolerates another slow phone and a late service-only transport");
            r.PairTest=(args,secret,cancel,output)=>args=="pair --qr"?ok:args=="mdns services"?ThrowTimeout():
                args=="devices -l"?names:args.Contains("adb-target")?"inet "+ip+"/24 ":"";
            q=r.BeginPairing(Mode.Scan);
            Assert(Until(()=>q.State.Step==Step.Ready),"mDNS timeout cannot hide an authorized wireless device");
            r.PairTest=(args,secret,cancel,output)=>"unauthorized";
            q=r.BeginPairing(Mode.Connect,ip,"40880");
            Assert(Until(()=>q.State.Step==Step.Failed),"no false success for unauthorized device");
            using(var waiting=new ManualResetEventSlim(false))
            using(var cancelled=new ManualResetEventSlim(false)){
                r.PairTest=(args,secret,cancel,output)=>{
                    waiting.Set();cancel.WaitHandle.WaitOne(2500);cancelled.Set();return ok;
                };
                q=r.BeginPairing(Mode.Scan);
                Assert(waiting.Wait(1000),"scan process started");
                r.DesktopState(false,true);
                Assert(cancelled.Wait(1000)&&q.Cancelled&&r.BeginPairing(Mode.Scan)==null&&!r.allowAdb,
                    "locking cancels scan, blocks stale results and refuses new grants");
                r.DesktopState(false,false);
            }
            r.PairTest=(args,secret,cancel,output)=>{cancel.WaitHandle.WaitOne(3000);return "";};
            using(var form=new App(r)){
                form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-12000,-12000);form.Show();Application.DoEvents();
                var button=form.Controls.OfType<Button>().Single(b=>b.Text=="无线 ADB 配对");
                Assert(button.Enabled&&r.trusted=="","new unpaired desktop can open wireless ADB immediately");
                button.PerformClick();Application.DoEvents();
                var setup=form.OwnedForms.OfType<Setup>().Single();
                Assert(Until(()=>setup.Visible&&r.allowAdb,750),"setup survives an offline APK and no app trust");
                setup.Controls.OfType<Button>().Single(b=>b.Text=="配对码").PerformClick();
                Assert(!r.allowAdb,"switching to numeric pairing invalidates the QR");
                using(var img=new Bitmap(setup.Width,setup.Height)){
                    setup.DrawToBitmap(img,new Rectangle(Point.Empty,img.Size));img.Save("build/pair-code.png");
                }
                setup.Controls.OfType<Button>().Single(b=>b.Text.StartsWith("已经配对")).PerformClick();
                using(var img=new Bitmap(setup.Width,setup.Height)){
                    setup.DrawToBitmap(img,new Rectangle(Point.Empty,img.Size));img.Save("build/pair-port.png");
                }
                setup.Close();Application.DoEvents();
                var profile=form.Controls.OfType<Button>().Single(b=>b.Text=="ADB");
                profile.PerformClick();
                Assert(form.Snapshot().RequireAdb,"desktop ADB profile requires the ADB route");
                form.Close();
            }
            string prefix=new string('B',64)+"\t"+Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Testing"))+"\t";
            r.Handle(prefix+"GET\tV3:h265",ip);r.Approve();
            string start=prefix+"START3\tV3:h265:"+r.config+":"+r.adbConfig;
            r.Locate=(h,n)=>null;
            Assert(r.Handle(start+":BAD",ip)=="INVALID","unrecognized transport cannot start a cast");
            string answer=r.Handle(start+":ADB",ip);
            Assert(answer.Contains("STARTING")&&Until(()=>!r.busy)&&!r.running&&r.ActiveShare==null&&r.NeedsAdbPort
                &&r.fallbackEvent==0&&r.status.Contains("连接端口"),"phone ADB-only does not fall through to MediaProjection");
            r.Cast(false,new CastSettings(r.config,r.adbConfig,null,true));
            Assert(Until(()=>!r.busy)&&!r.running&&r.fallbackEvent==0,"desktop ADB-only never sends a screen consent request");
            r.Handle(start.Replace("START3","TOGGLE3")+":ADB",ip);
            Assert(Until(()=>!r.busy)&&r.NeedsAdbPort&&r.fallbackEvent==0,"ADB-only toggle also suppresses screen consent");
            r.PairTest=(args,secret,cancel,output)=>args=="-s "+ip+":40880 get-state"?"device":"";
            q=r.BeginPairing(Mode.Connect,ip,"40880");
            Assert(Until(()=>q.State.Step==Step.Ready)&&!r.NeedsAdbPort&&r.status=="无线 ADB 已连接","verified recovery replaces the previous failed status");
            r.Handle(start,ip);
            Assert(Until(()=>r.ActiveShare!=null)&&r.fallbackEvent==1,"legacy automatic session retains screen sharing fallback");
            r.Stop();
            using(var broken=new Receiver(Path.Combine(parent,"badplayer"),Path.Combine(parent,"empty-engine"))){
                broken.localTest=true;
                broken.Handle(prefix+"GET\tV3:h264",ip);broken.Approve();
                broken.Locate=(h,n)=>"adb-fixture._adb-tls-connect._tcp";
                broken.Cast(false,new CastSettings(broken.config,"720,30,8,h264,0,0,0,0",null,true));
                Assert(Until(()=>!broken.busy)&&!broken.NeedsAdbPort&&broken.fallbackEvent==0&&broken.status.Contains("串流启动失败"),
                    "player startup failure after ADB connection is distinct from a missing transport");
            }
        }
    }
    static string ThrowTimeout(){throw new TimeoutException();}
}
