using System;
using System.Text;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;

// State injection is compiled only into the test executable.
partial class Receiver {
    public string ActiveShare{get{return activeSettings;}}
    public void TestInterruptedShare(){WaitForStream(generation,Guid.NewGuid().ToString("N"));}
    public void TestInterruptedAdb(){RetryAdb(generation);}
}
class Test {
    static void Assert(bool ok,string text){if(!ok)throw new Exception(text);Console.WriteLine("PASS "+text);}
    [STAThread] static void Main(string[] args){
        Exception uiFailure=null;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(s,e)=>{if(uiFailure==null)uiFailure=e.Exception;};
        try{ string dir=Path.Combine("build",Guid.NewGuid().ToString());
        string engine=Path.GetFullPath(@"dist\MashiroCast\engine");
        if(args.Length==0){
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
            foreach(var v in StreamOptions.Levels)Assert(StreamOptions.Valid(v)&&StreamOptions.Args(v).Contains("--no-control"),"preset "+v);
            Assert(StreamOptions.Native("3200,60,50,h265,1,0,0,0")=="0,60,20,h265,1,0,0,0","legacy ceiling never silently increased");
            Assert(StreamOptions.Levels[4]=="0,60,100,auto,1,0,0,0","native 60 extreme profile");
            Assert(StreamOptions.Args(StreamOptions.Levels[4]).Contains("--max-fps=60")&&StreamOptions.Args(StreamOptions.Levels[4]).Contains("--video-bit-rate=100M"),"60 ceiling and bounded video");
            var av1=StreamOptions.Native("1920,60,20,av1,0,1,0,0");
            Assert(StreamOptions.Args(av1).Contains("--video-codec=av1") && av1=="0,60,20,av1,0,1,0,0","AV1 migration");
            Assert(StreamOptions.Args(StreamOptions.Levels[4]).Contains("frame-rate=60,max-bframes=0")&&StreamOptions.Args(StreamOptions.Levels[4]).Contains("--print-fps"),"low delay and hidden playback diagnostics");
            var tries=new System.Collections.Generic.List<string>(StreamOptions.Attempts("0,120,100,auto,1,0,0,0"));
            Assert(tries.Count==4&&tries[2].StartsWith("0,60,100,auto,")&&tries.TrueForAll(v=>v.StartsWith("0,")),"ADB retries at full resolution");
            Assert(StreamOptions.Args(StreamOptions.Levels[4]).Contains("--audio-codec=raw")&&StreamOptions.Args(StreamOptions.Levels[0]).Contains("--audio-codec=opus")&&StreamOptions.Args(av1).Contains("--no-audio"),"ADB audio by bandwidth");
            Assert(StreamOptions.Args(av1).Contains("--video-buffer=0")&&StreamOptions.Args(av1).Contains("--no-clipboard-autosync"),"ADB low latency and scoped control");
            var hint=new System.Collections.Generic.List<string>(StreamOptions.Attempts(StreamOptions.Levels[4],"h264"));
            Assert(hint.Count==2&&hint[0].Contains(",h264,")&&hint[1].Contains(",auto,"),"ADB prefers hardware advertised by phone");
            r.Locate=(host,port)=>null;
            string bothAudio=StreamOptions.Args("1080,60,20,h265,1,0,2,0");
            string pcAudio=StreamOptions.Args("1080,60,20,h265,2,0,2,0",true);
            Assert(bothAudio.Contains("--audio-source=playback --audio-dup")&&bothAudio.Contains("--audio-buffer=20"),"dual playback and wireless buffer");
            Assert(pcAudio.Contains("--audio-source=output --require-audio")&&!pcAudio.Contains("--audio-dup")&&pcAudio.Contains("--audio-buffer=15"),"computer-only audio requires forwarding");
            Assert(StreamOptions.Args("720,60,8,auto,0,0,0,0").Contains("--no-audio")&&!StreamOptions.Valid("720,60,8,auto,3,0,0,0"),"local only and invalid speaker mode");
            var sync=new AudioSync();
            float ratio=1;
            for(int i=0;i<100;i++){
                sync.Picture(1000000+5000*i,2000000+5000*i);
                ratio=sync.Ratio(1027000+5000*i,2001000+5000*i,6*192);
            }
            Assert(sync.TargetMs>=24&&ratio<1&&ratio>=.994f,"slow audio ahead of picture");
            for(int i=0;i<200;i++)ratio=sync.Ratio(1527000+5000*i,2501000+5000*i,31*192);
            Assert(sync.TargetMs==8&&ratio>1&&ratio<=1.006f,"stale picture ignored and backlog corrected");
            sync.Ratio(2527000,3501000,53*192);Assert(sync.Flush,"50 ms hard queue bound");
            sync.Ratio(3250000,3506000,0);Assert(sync.Flush,"capture discontinuity resets old audio");
            sync.Reset();Assert(!sync.Flush&&sync.TargetMs==8,"new stream starts without drift");
            Assert(Receiver.Wired("USB:emulator-5582")&&!Receiver.Wired("192.168.0.1")&&Receiver.SafeSerial("abc-123_4")&&!Receiver.SafeSerial("-d")&&!Receiver.SafeSerial("foo bar"),"USB selector validation");
            Assert(Receiver.DelayFor(0)==500&&Receiver.DelayFor(1)==1000&&Receiver.DelayFor(6)==6000&&Receiver.DelayFor(100)==6000,"bounded exponential retry");
            Assert(StreamOptions.Args(av1,true).Contains(",mc-wired=1")&&!StreamOptions.Args(av1).Contains("mc-wired")&&StreamOptions.Args(av1,true).Contains("--hwdec=d3d11va"),"wired bypasses Wi-Fi signals only");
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
                w.WriteLine(prefix+"START3\tV3:h265:"+draftShare+":"+draftAdb);
                var phone=reader.ReadLine().Split('\t');
                for(int i=0;i<50&&phone[2]=="STARTING";i++){
                    Thread.Sleep(10);w.WriteLine(prefix+"GET\tV3:h264");phone=reader.ReadLine().Split('\t');
                }
                Assert(phone.Length==8&&phone[2].StartsWith("ASK-")&&phone[6]=="0"&&phone[7].Contains("未开启 ADB"),"fallback announcement and initiating audio policy");
                Assert(r.ActiveShare==draftShare&&r.sessionSettings.Adb==draftAdb&&r.sessionSettings.Hint=="h265","phone draft snapshots for both routes");
                Assert(prefsBefore==r.config+"|"+r.adbConfig,"one-off launch leaves saved profiles intact");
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
                w.WriteLine(new String('B',64)+prefix.Substring(64)+"STOP\t-");
                Assert(reader.ReadLine()=="BUSY","unknown token refused");
            }
            using(var app=new App(r)){
                app.StartPosition=FormStartPosition.Manual;app.Location=new Point(-10000,-10000);app.Show();Application.DoEvents();
                using(var bmp=new Bitmap(app.Width,app.Height)){app.DrawToBitmap(bmp,new Rectangle(0,0,app.Width,app.Height));bmp.Save("build/window.png");}
                var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var wheel=(OptionWheel)app.Controls.Find("wheel1",true)[0];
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
                foreach(var key in new[]{"ADB","系统共享"}){
                    foreach(Control child in app.Controls)if(child is Pill&&child.Text==key)((Pill)child).PerformClick();
                    Application.DoEvents();
                    Assert(app.Controls.Find("wheel8",true)[0].Visible==(key=="系统共享"),"partition availability on "+key);
                }
                Assert(app.Snapshot().Share==editingSnapshot.Share,"switching profiles keeps wheel drafts");
                foreach(Control child in app.Controls)if(child is Pill&&child.Text=="撤销")((Pill)child).PerformClick();
                Assert(app.Snapshot().Share==r.config,"undo restores all six inline selections");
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
                Assert(app.Font.FontFamily.GetName(1033)=="SimHei"||app.Font.FontFamily.Name==System.Drawing.SystemFonts.MessageBoxFont.FontFamily.Name,"standard SimHei or system fallback");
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
                using(var setup=new Setup(r)){
                    setup.StartPosition=FormStartPosition.Manual;setup.Location=new Point(-10000,-10000);setup.Show();Application.DoEvents();
                    using(var bmp=new Bitmap(setup.Width,setup.Height)){setup.DrawToBitmap(bmp,new Rectangle(0,0,setup.Width,setup.Height));bmp.Save("build/setup.png");}
                }
            }
        }
        Application.DoEvents();
        if(uiFailure!=null)throw new Exception("UI thread failure",uiFailure);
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



