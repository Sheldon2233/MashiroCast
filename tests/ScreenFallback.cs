using System;
using System.IO;
using System.Text;

// This test drives Receiver.Handle in memory. No listening socket, device or
// network address is used, and no player is launched.
partial class Receiver {
    internal string ActiveShare {get{return activeSettings;}}
    internal string TestNonce {get{return shareNonce;}}
    internal bool TestScreenReport(CastSettings settings,ScreenReport report,bool streaming=false,bool retry=false,bool cancelled=false){
        lock(this){
            busy=true;route="无线 ADB";identity="A1234";sessionSettings=settings;sessionPlayback=playback;
            int id=++generation;
            if(cancelled)Stop();
            return ScreenStopped(id,report,streaming,retry);
        }
    }
}

static class ScreenFallback {
    static void Assert(bool ok,string message){
        if(!ok)throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }
    static void Main(){
        string folder=Path.Combine("build",Guid.NewGuid().ToString("N"));
        using(var r=new Receiver(folder,Path.Combine(folder,"unused-engine"))){
            r.localTest=true;
            const string host="USB:ScreenFixture";
            string prefix=new string('C',64)+"\t"+Convert.ToBase64String(Encoding.UTF8.GetBytes("Screen fixture"))+"\t";
            r.Handle(prefix+"GET\tV3:h265",host);
            r.Approve();
            var okScreen=new Receiver.ScreenReport();
            okScreen.Read("[server] WARN: MC_SCREEN polling listener.SecurityException");
            okScreen.Read("[server] INFO: MC_SCREEN verified_by_app keyguard.SecurityException");
            Assert(!r.TestScreenReport(r.SavedSettings(),okScreen),"on-device fallback and polling notices are not failures");
            r.Stop();
            var missing=new Receiver.ScreenReport();
            missing.Read("[server] WARN: MC_SCREEN unavailable keyguard.SecurityException.noApp");
            string draft="720,30,8,h264,2,0,0,0";
            var automatic=new CastSettings(draft,r.adbConfig);
            var strict=new CastSettings(draft,r.adbConfig,null,true);
            int before=r.fallbackEvent;
            Assert(r.TestScreenReport(automatic,missing)&&r.busy&&r.route=="系统共享"&&r.ActiveShare==draft&&
                r.fallbackEvent==before+1&&r.fallbackNotice.Contains("手机仍会出声"),"unavailable ADB check asks for fresh consent with initiating share profile");
            var reply=r.Handle(prefix+"GET4\tV3:h265",host).Split('\t');
            string guardNonce=r.TestNonce;
            Assert(reply[2]=="ASK-"+guardNonce&&guardNonce.Length==32&&reply[5]=="SHARE"&&reply[8]==draft,
                "phone receives the automatic fallback and the correct one-time consent nonce");
            r.Handle(prefix+"END5\t"+guardNonce+":check",host);
            Assert(!r.busy&&!r.running&&r.status.Contains("未返回锁屏状态"),"APK check failure is distinct from a real phone lock");
            int attempts=r.fallbackEvent;
            Assert(r.TestScreenReport(strict,missing)&&!r.busy&&r.ActiveShare==null&&!r.NeedsAdbPort&&r.status.Contains("自动"),
                "explicit ADB selection never silently changes routes");
            Assert(r.TestScreenReport(automatic,missing,true)&&!r.busy&&r.ActiveShare==null&&r.status.Contains("停止"),
                "guard failure during an active cast cannot open new capture");
            Assert(r.TestScreenReport(automatic,missing,false,true)&&!r.busy&&r.ActiveShare==null,
                "reconnect with unknown state does not request a new capture");
            Assert(r.TestScreenReport(automatic,missing,false,false,true)&&!r.busy&&r.fallbackEvent==attempts,
                "late guard errors after cancellation do not trigger a new connection");
            var locked=new Receiver.ScreenReport();
            locked.Read("MC_SCREEN unavailable");locked.Read("[server] INFO: MC_SCREEN locked");
            Assert(r.TestScreenReport(automatic,locked)&&!r.busy&&r.status.Contains("已锁屏")&&r.fallbackEvent==attempts,
                "explicit lock wins over an unavailable report");
            Assert(r.TestScreenReport(automatic,locked,true)&&r.AwaitingUnlock&&r.fallbackEvent==attempts,
                "real lock after video retains authenticated wake path");
            r.Stop();
            var previous=new Receiver.ScreenReport();
            previous.Read("[server] WARN: MC_SCREEN unavailable");
            Assert(r.TestScreenReport(r.SavedSettings(),previous)&&r.ActiveShare!=null&&r.TestNonce!=guardNonce,
                "legacy unknown guard status creates a different consent request");
            r.Handle(prefix+"END5\t"+guardNonce+":check",host);
            Assert(r.busy&&r.ActiveShare!=null,"stale guard failure cannot stop a new sharing session");
            r.Stop();
        }
    }
}
