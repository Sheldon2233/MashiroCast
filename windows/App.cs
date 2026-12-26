using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

[assembly:System.Reflection.AssemblyVersion("0.28.0.0")]
[assembly:System.Reflection.AssemblyFileVersion("0.28.0.0")]
class App:Form,IMessageFilter {
    static readonly System.Drawing.Text.PrivateFontCollection faces=new System.Drawing.Text.PrivateFontCollection();
    internal static readonly FontFamily uiFont=LoadTypeface();
    static FontFamily LoadTypeface(){
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fonts","rounded.ttf");
        if(File.Exists(path)){
            faces.AddFontFile(path);
            if(faces.Families.Length!=0)return faces.Families[0];
        }
        return SystemFonts.MessageBoxFont.FontFamily;
    }
    Receiver r;
    Label device,hint,state,notice,mode;
    Button connect,pair,forget,devices,playbackButton;
    readonly OptionWheel[] options=new OptionWheel[9];
    string[] values;
    CheckBox[] toggles=new CheckBox[4];
    QualityBar quality;
    readonly Panel[] reels=new Panel[2];
    string audioDraft,displayedPair="",displayedPhone="";
    string Sound { get{return liveValue!=null?liveValue.Split(',')[4]:audioDraft??r.config.Split(',')[4];} }
    void ShowAudio(){options[4].Sync(int.Parse(Sound));}
    // Route wheel input by pointer location even if a different field owns keyboard focus.
    public bool PreFilterMessage(ref Message m){
        if(m.Msg!=0x020A||!Enabled||!Visible||Form.ActiveForm!=this)return false;
        var at=Control.MousePosition;
        foreach(var w in options)if(w!=null&&w.Visible&&w.Enabled&&w.ClientRectangle.Contains(w.PointToClient(at))){
            w.ScrollBy(unchecked((short)(m.WParam.ToInt64()>>16)));return true;
        }
        // Don't roll the last focused value while scrolling elsewhere in a short window.
        if(Control.FromHandle(m.HWnd) is OptionWheel){OnMouseWheel(new MouseEventArgs(MouseButtons.None,0,0,0,unchecked((short)(m.WParam.ToInt64()>>16))));return true;}
        return false;
    }
    static readonly string[] WindowsModes={"窗口化","全屏","全屏窗口化"};
    public CastSettings Snapshot(){
        if(liveValue!=null&&r.sessionSettings!=null)return new CastSettings(r.SessionProfile(false),r.SessionProfile(true));
        return new CastSettings(StreamOptions.WithAudio(selectedProfile==0?Values():drafts[0]??r.config,Sound),
                                StreamOptions.WithAudio(selectedProfile==1?Values():drafts[1]??r.adbConfig,Sound));
    }
    Label profileSize;
    readonly Button[] profiles=new Button[2];
    readonly string[] drafts=new string[2];
    int selectedProfile;
    CastSettings showing;
    string liveValue;
    int previousProfile;
    bool editNext;
    Button undo,save;
    Label heading,tip;
    Card settingsSheet;
    string Current { get {return r.Profile(selectedProfile==1);} }
    string last;
    bool editing,loading;
    Setup wizard;
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread] static void Main(){
        SetProcessDPIAware();Application.EnableVisualStyles();
        string key=@"Local\MashiroCast-"+Receiver.Port;
        using(var mutex=new System.Threading.Mutex(false,key))
        using(var reopen=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,key+"-Show")){
            try{
                try{
                    if(!mutex.WaitOne(0)){
                        reopen.Set();
                        // When a tray exit races a new launch, take over after the old
                        // receiver releases its sockets instead of dropping the launch.
                        if(!mutex.WaitOne(1450))return;
                    }
                }
                catch(System.Threading.AbandonedMutexException){} // Ownership transfers on an unclean exit.
                try{
                    var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MashiroCast");
                    var engine=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"engine");
                    if(!File.Exists(Path.Combine(engine,"scrcpy.exe")))throw new FileNotFoundException("请解压完整文件夹，保留 engine 目录。");
                    using(var r=new Receiver(folder,engine)){
                        r.Start();
                        using(var app=new App(r)){
                            app.EnableTray(reopen);
                            Application.Run(app);
                        }
                    }
                }finally{mutex.ReleaseMutex();}
            }catch(Exception e){SurfaceDialog.Ask(null,"启动失败",e.Message);}
        }
    }
    NotifyIcon tray;
    ToolStripItem fileItem;
    FilePanel panel;
    PhoneFiles ActiveFiles(){
        lock(r)return r.running&&!r.DesktopBlocked&&r.route.EndsWith("ADB")&&r.files!=null&&!r.files.Closed?r.files:null;
    }
    void PlayerFile(PhoneFiles source,PlayerDrop drop){
        if(IsDisposed||!IsHandleCreated)return;
        try{BeginInvoke(new Action(()=>OpenFiles(source,drop)));}
        catch(InvalidOperationException){}
    }
    void OpenFiles(PhoneFiles source,PlayerDrop drop){
        if(exiting||IsDisposed||source==null||source!=ActiveFiles())return;
        if(panel==null||panel.IsDisposed||panel.Session!=source){
            if(panel!=null)panel.Dispose();
            panel=new FilePanel(source,r.name,(message,failed)=>{
                if(tray==null||exiting||source!=ActiveFiles())return;
                tray.ShowBalloonTip(3000,"MashiroCast · 文件互传",message,
                    failed?ToolTipIcon.Warning:ToolTipIcon.Info);
            });
        }
        if(drop==null||drop.Kind==0&&String.IsNullOrEmpty(drop.Value))panel.Reveal();
        else panel.Enqueue(drop);
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keys){
        if(keys==(Keys.Control|Keys.Shift|Keys.F)&&ActiveFiles()!=null){
            OpenFiles(ActiveFiles(),null);return true;
        }
        return base.ProcessCmdKey(ref msg,keys);
    }
    bool exiting;
    void PowerChanged(object sender,Microsoft.Win32.PowerModeChangedEventArgs e){
        if(e.Mode==Microsoft.Win32.PowerModes.Suspend)r.DesktopState(true,true);
        if(e.Mode==Microsoft.Win32.PowerModes.Resume)r.DesktopState(true,false);
    }
    void SessionSwitch(object sender,Microsoft.Win32.SessionSwitchEventArgs e){
        if(e.Reason==Microsoft.Win32.SessionSwitchReason.SessionLock)r.DesktopState(false,true);
        if(e.Reason==Microsoft.Win32.SessionSwitchReason.SessionUnlock)r.DesktopState(false,false);
    }
    internal void EnableTray(System.Threading.EventWaitHandle reopen){
        var menu=new ContextMenuStrip{ShowImageMargin=false,BackColor=M.Surface,ForeColor=M.Text,
            Padding=new Padding(5),Font=new Font(uiFont,11),RenderMode=ToolStripRenderMode.System};
        menu.Items.Add("打开 MashiroCast",null,(s,e)=>RestoreWindow());
        fileItem=menu.Items.Add("文件互传",null,(s,e)=>OpenFiles(ActiveFiles(),null));
        menu.Opening+=(s,e)=>fileItem.Available=ActiveFiles()!=null;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出",null,(s,e)=>ExitFromTray());
        tray=new NotifyIcon{Icon=Icon,ContextMenuStrip=menu,Text="MashiroCast · 等待连接",Visible=true};
        tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreWindow();};
        var handle=Handle; // Create the UI handle before the first queued activation.
        Microsoft.Win32.SystemEvents.PowerModeChanged+=PowerChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch+=SessionSwitch;
        var registration=System.Threading.ThreadPool.RegisterWaitForSingleObject(reopen,(state,timeout)=>{
            try{BeginInvoke(new Action(RestoreWindow));}catch(InvalidOperationException){}
        },null,System.Threading.Timeout.Infinite,false);
        Disposed+=(s,e)=>{
            Microsoft.Win32.SystemEvents.PowerModeChanged-=PowerChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch-=SessionSwitch;
            registration.Unregister(null);
            tray.Visible=false;tray.Dispose();menu.Dispose();
        };
    }
    internal void RestoreWindow(){
        if(exiting||IsDisposed)return;
        if(!Visible)Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();BringToFront();UpdateView();
    }
    internal void ExitFromTray(){exiting=true;Close();}
    protected override void OnFormClosing(FormClosingEventArgs e){
        if(tray!=null&&!exiting&&e.CloseReason==CloseReason.UserClosing){
            e.Cancel=true;
            if(wizard!=null&&!wizard.IsDisposed)wizard.Close();
            Hide();
        }
        base.OnFormClosing(e);
    }
    readonly Timer glow=new Timer{Interval=16};
    readonly System.Diagnostics.Stopwatch travel=new System.Diagnostics.Stopwatch();
    ConnectionRail rail;
    bool connecting;
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW")]
    static extern bool AnimationSetting(uint action,uint param,out int enabled,uint flags);
    void ClearRail(){
        if(rail!=null){rail.Dispose();rail=null;}
    }
    void UpdateGlow(){
        bool active=Visible&&WindowState!=FormWindowState.Minimized&&r.busy&&!r.running&&!r.AwaitingUnlock;
        if(connecting==active)return;
        connecting=active;
        if(active){
            int enabled;
            bool reduce=SystemInformation.HighContrast||(AnimationSetting(0x1042,0,out enabled,0)&&enabled==0);
            if(!reduce){travel.Restart();glow.Start();}
        }else{
            glow.Stop();travel.Reset();ClearRail();
        }
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        if(!connecting||ClientSize.Width<48||ClientSize.Height<48)return;
        var g=e.Graphics;
        float scale=g.DpiX/96f;
        if(rail==null||rail.Size!=ClientSize||rail.Scale!=scale){
            ClearRail();rail=new ConnectionRail(ClientSize,scale);
        }
        double phase=(travel.Elapsed.TotalSeconds/3.2)%1;
#if ISOLATED_TEST
        if(previewPhase.HasValue)phase=previewPhase.Value;
#endif
        rail.Draw(g,phase);
    }
#if ISOLATED_TEST
    internal double? previewPhase;
    internal bool TestBorder(){UpdateView();return connecting;}
    internal bool FileButtonReady(){UpdateView();return devices.Enabled&&devices.Text=="文件互传";}
    internal bool HasFilePanel {get{return panel!=null&&!panel.IsDisposed;}}
    internal void FileEventForTest(PhoneFiles source){PlayerFile(source,null);}
    internal bool BorderReleased {get{return !glow.Enabled&&rail==null;}}
#endif
    public static void Init(Form f,string title,int width,int height){
        f.AutoScaleDimensions=new SizeF(96,96);f.AutoScaleMode=AutoScaleMode.Dpi;
        f.Font=new Font(uiFont,10,FontStyle.Regular,GraphicsUnit.Point);
        f.Text=title;f.StartPosition=FormStartPosition.CenterScreen;f.ClientSize=new Size(width,height);
        f.FormBorderStyle=FormBorderStyle.FixedSingle;f.MaximizeBox=false;f.BackColor=M.Surface;f.ForeColor=M.Text;
        f.Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    }
    sealed class InkLabel:Label{
        protected override void OnPaint(PaintEventArgs e){
            if(string.IsNullOrEmpty(Text))return;
            M.Draw(e.Graphics,Text,Font,ClientRectangle,ForeColor,TextAlign==ContentAlignment.MiddleRight?TextFormatFlags.Right:
                TextAlign==ContentAlignment.MiddleCenter?TextFormatFlags.HorizontalCenter:TextFormatFlags.Left);
        }
    }
    public static Label L(Control p,string s,int x,int y,int w,int h,int size=10,bool bold=false){
        Label l=h>50?new Label():new InkLabel();
        l.UseCompatibleTextRendering=true;l.Text=s;l.Bounds=new Rectangle(x,y,w,h);
        l.Font=new Font(uiFont,size,bold?FontStyle.Bold:FontStyle.Regular);l.TextAlign=ContentAlignment.MiddleLeft;
        l.AutoEllipsis=true;l.UseMnemonic=false;
        p.Controls.Add(l);return l;
    }
    public static Card Sheet(Control parent,int x,int y,int w,int h,Color color){
        var p=new Card{Bounds=new Rectangle(x,y,w,h),BackColor=color};parent.Controls.Add(p);return p;
    }
    public static Button B(Control p,string s,int x,int y,int w,int h,Action click,bool main=false){
        var b=new Pill{Text=s,Bounds=new Rectangle(x,y,w,h),BackColor=main?M.Accent:p.BackColor,ForeColor=main?Color.White:M.Accent};
        b.Click+=(a,e)=>click();p.Controls.Add(b);return b;
    }
    public App(Receiver receiver){
        DoubleBuffered=true;r=receiver;Init(this,"MashiroCast",548,808);
        Controls.Add(new Mark{Bounds=new Rectangle(24,19,32,32)});
        L(this,"MashiroCast",66,12,240,44,17,true);
        var machine=L(this,Environment.MachineName,300,15,224,38,10);machine.TextAlign=ContentAlignment.MiddleRight;machine.ForeColor=M.Sub;
        var top=Sheet(this,20,68,508,108,M.Hero);top.ForeColor=M.Deep;
        top.Controls.Add(new PhoneMark{Bounds=new Rectangle(18,28,52,52)});
        device=new InkLabel{Bounds=new Rectangle(86,6,248,36),Font=new Font(uiFont,14,FontStyle.Bold),ForeColor=M.Deep};
        top.Controls.Add(device);
        hint=L(top,"",86,41,248,25,10);hint.ForeColor=M.Sub;
        state=L(top,"",86,66,248,30,10);
        var statusTip=new ToolTip();Disposed+=(s,e)=>statusTip.Dispose();
        foreach(var l in new[]{device,hint,state})l.TextChanged+=(s,e)=>statusTip.SetToolTip(l,l.Text);
        connect=B(top,"连接",344,31,146,46,()=>{lock(r){
            if(displayedPair!=""){
                if(displayedPair==r.pendingKey&&r.pending==displayedCode)r.Approve();
            }else if(displayedPhone==r.trusted&&r.trusted!=""){
                if(r.running||r.busy)r.Stop();else if(r.Online)r.Cast(false,Snapshot());
            }
        }},true);
        devices=B(this,"切换手机",20,180,128,40,()=>{
            var session=ActiveFiles();
            if(session!=null)OpenFiles(session,null);
            else if(!r.running&&!r.busy)ShowPhones();
        });
        devices.BackColor=M.Tonal;devices.ForeColor=M.Deep;
        devices.MouseEnter+=(s,e)=>statusTip.SetToolTip(devices,ActiveFiles()==null?"选择要投屏的手机":
            "选中手机内容，按 Ctrl+C 复制到电脑。按住 Ctrl 拖动可框选图片。\n点击输入框，用电脑输入法打字或按 Ctrl+V 粘贴。\n也可拖放文件，按 Ctrl+Shift+F 打开文件互传。");
        mode=L(this,"",154,180,116,40,9);mode.ForeColor=M.Sub;
        pair=B(this,"无线调试配对",271,180,136,40,OpenSetup);
        forget=B(this,"忘记设备",414,180,114,40,()=>{if(SurfaceDialog.Ask(this,"忘记设备","只移除 "+r.name+" 的配对记录。系统无线调试请在手机中单独撤销。",true))lock(r)r.Forget();});
        heading=L(this,"串流设置",25,232,194,44,15,true);
        heading.Click+=(s,e)=>{if(editNext){editNext=false;UpdateView();}};
        for(int i=0;i<2;i++){
            int k=i;
            profiles[i]=B(this,i==0?"系统共享":"ADB",224+152*i,232,152,44,()=>{lock(r)SwitchProfile(k);});
            ((Pill)profiles[i]).Segment=i==0?-1:1;
            profiles[i].AccessibleName=profiles[i].Text+"参数";
        }
        var sheet=settingsSheet=Sheet(this,20,290,508,388,M.Sheet);
        profileSize=L(sheet,"",22,10,275,32,12,true);
        tip=L(sheet,"拖动或滚轮调节",293,10,193,32,10);tip.ForeColor=M.Sub;tip.TextAlign=ContentAlignment.MiddleRight;
        statusTip.SetToolTip(tip,"在投屏窗口按 Ctrl + 滚轮缩放，Ctrl + 0 看全图，Ctrl + 1 恢复自动铺满。");
        quality=new QualityBar{Bounds=new Rectangle(16,45,476,59),BackColor=M.Sheet,Font=new Font(uiFont,10)};
        quality.Changed=k=>{
            Array.Copy(StreamOptions.Levels[k].Split(','),0,values,0,4);
            LoadOptions(string.Join(",",values));Dirty();
        };
        sheet.Controls.Add(quality);
        for(int j=0;j<2;j++){
            var strip=new Panel{Bounds=new Rectangle(16,110+j*119,476,108),BackColor=M.Sheet};
            reels[j]=strip;sheet.Controls.Add(strip);
            strip.Layout+=(s,e)=>ArrangeWheels(strip);
        }
        for(int i=1;i<=3;i++){
            int k=i;
            var items=StreamOptions.Choices[k];
            AddWheel(0,k,new[]{"","帧率","带宽上限","编码"}[k],items.Select(v=>Display(k,v)).ToArray(),n=>{values[k]=items[n];Dirty();});
        }
        AddWheel(1,4,"声音",new[]{"仅手机","双端播放","仅电脑"},n=>{
            audioDraft=n.ToString();Dirty();if(n==2)notice.Text="仅电脑需已授权 ADB，系统共享时手机仍会出声";
        });
        AddWheel(1,6,"显示模式",WindowsModes,n=>{values[6]=n.ToString();Dirty();});
        AddWheel(1,8,"画面分区",modeNames,n=>{Array.Resize(ref values,9);values[8]=modeCodes[n];Dirty();});
        foreach(int i in new[]{1,3}){
            var t=new Slider{Text=i==1?"反控":"置顶",Bounds=new Rectangle(i==1?24:276,340,208,42)};
            t.CheckedChanged+=(s,e)=>Dirty();sheet.Controls.Add(t);toggles[i]=t;
        }
        Application.AddMessageFilter(this);
        Disposed+=(s,e)=>Application.RemoveMessageFilter(this);
        notice=L(this,"",26,681,495,32,10);notice.ForeColor=M.Sub;
        notice.TextChanged+=(s,e)=>statusTip.SetToolTip(notice,notice.Text);

        undo=B(this,"撤销",20,719,116,48,()=>{lock(r){audioDraft=null;RefreshOptions();}});
        save=B(this,"保存并同步",148,719,380,48,()=>{lock(r){
            if(liveValue!=null){editNext=true;UpdateView();return;}
            r.StoreProfile(selectedProfile==1,Values(),true);audioDraft=null;RefreshOptions();notice.Text=profiles[selectedProfile].Text+"已保存 · 下次连接生效";}},true);

        save.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        connect.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        foreach(var t in toggles)if(t!=null)t.Font=new Font(Font.FontFamily,11);
        foreach(var b in profiles)b.Font=new Font(Font.FontFamily,11);
        var addresses=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address)
            .Where(a=>a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)&&Receiver.Local(a))
            .Select(a=>a.ToString()).Distinct().ToArray();
        var help=L(this,addresses.Length==0?"请连接可信局域网":"本机 IP   "+addresses[0]+(addresses.Length>1?"  …":""),26,769,295,28,10);
        playbackButton=B(this,r.playback.Label,330,768,198,30,PlaybackSettings);
        help.ForeColor=M.Sub;help.Cursor=Cursors.Hand;
        help.Click+=(s,e)=>SurfaceDialog.Ask(this,"电脑局域网地址","手机搜索不到时，点「指定电脑」并输入同网段的地址。\n\n"+string.Join("\n",addresses));
        Shown+=(s,e)=>{
            int limit=Screen.FromControl(this).WorkingArea.Height;
            if(Height>limit){AutoScroll=true;Width+=SystemInformation.VerticalScrollBarWidth;Height=limit;Top=Screen.FromControl(this).WorkingArea.Top;}
        };
        lock(r)RefreshOptions();
        r.SessionChanged+=QueueSessionRefresh;
        r.PlayerFile+=PlayerFile;
        Disposed+=(s,e)=>{
            r.SessionChanged-=QueueSessionRefresh;r.PlayerFile-=PlayerFile;
            if(panel!=null)panel.Dispose();
        };
        glow.Tick+=(s,e)=>{if(rail!=null)Invalidate(rail.Border,false);};
        var timer=new Timer{Interval=350};timer.Tick+=(s,e)=>UpdateView();
        VisibleChanged+=(s,e)=>{timer.Enabled=Visible;UpdateGlow();if(Visible)UpdateView();};
        Resize+=(s,e)=>UpdateGlow();
        Disposed+=(s,e)=>{timer.Dispose();glow.Dispose();ClearRail();};
        UpdateView();
    }
    internal void PlaybackSettings(){
        Playback old=r.playback;
        using(var d=new SurfaceDialog("音画同步",448,460)){
            var intro=L(d,"画面跟随电脑播放进度，自动校正显示延迟。",24,53,404,34,10);
            intro.ForeColor=M.Sub;
            var box=Sheet(d,20,98,408,128,M.Surface);
            int extra=old.Extra,offset=old.Offset;
            var hint=L(d,"",25,234,398,30,10,true);hint.ForeColor=M.Live;
            Action explain=()=>{
                hint.Text=offset==0?"声音先到选负值，画面先到选正值":
                    (offset<0?"声音延后 ":"画面延后 ")+Math.Abs(offset)+" 毫秒";
            };
            var buffer=new OptionWheel("声音缓冲",new[]{"极速","均衡 · 自适应","稳定 · 抗抖动"},i=>extra=5*i,false);
            var correction=new OptionWheel("偏差校准",Enumerable.Range(-4,9).Select(i=>(i>0?"+":"")+(5*i)+" ms").ToArray(),
                i=>{offset=5*(i-4);explain();},false);
            buffer.Bounds=new Rectangle(10,4,194,118);correction.Bounds=new Rectangle(204,4,194,118);
            box.Controls.Add(buffer);box.Controls.Add(correction);
            buffer.Sync(extra/5);correction.Sync(4+offset/5);explain();
            var direct=new Slider{Text="空闲时独占声卡",Checked=old.Exclusive,
                Bounds=new Rectangle(26,273,395,40),Font=new Font(d.Font.FontFamily,11)};
            d.Controls.Add(direct);
            L(d,"独占期间其他应用可能无声。声卡忙时自动共享。",25,316,403,32,10).ForeColor=M.Sub;
            L(d,"仅在本机保存，下次投屏生效。",25,346,395,28,10).ForeColor=M.Sub;
            B(d,"恢复默认",12,388,128,46,()=>{direct.Checked=false;extra=Playback.DefaultExtra;offset=0;buffer.Sync(extra/5);correction.Sync(4);explain();});
            d.CancelButton=B(d,"取消",202,388,92,46,()=>d.DialogResult=DialogResult.Cancel);
            d.AcceptButton=B(d,"保存",304,388,120,46,()=>{
                try{
                    r.SavePlayback(new Playback(extra,offset,direct.Checked));playbackButton.Text=r.playback.Label;
                    d.DialogResult=DialogResult.OK;
                }catch(Exception e){SurfaceDialog.Ask(d,"未能保存",e.Message);}
            },true);
            d.ShowDialog(this);
        }
    }
    bool AdbAllowed(){
        if(r.allowAdb)return true;
        r.allowAdb=SurfaceDialog.Ask(this,"无线调试配对","配对后，电脑可通过 ADB 访问手机。请只在自己的设备和可信网络上操作。继续手动配对？",true);
        return r.allowAdb;
    }
    void OpenSetup(){
        if(!AdbAllowed())return;
        if(wizard!=null&&!wizard.IsDisposed){wizard.Activate();return;}
        wizard=new Setup(r,Snapshot);wizard.Show(this);
    }
    void ShowPhones(){
        Receiver.Phone[] entries;
        lock(r){if(r.busy||r.running)return;entries=r.Phones();}
        using(var d=new SurfaceDialog("选择手机",400,408)){
            var list=new Panel{Bounds=new Rectangle(16,65,370,274),AutoScroll=true,BackColor=M.Sheet};
            d.Controls.Add(list);
            if(entries.Length==0)L(list,"打开手机上的 MashiroCast 后再试。",8,12,337,44);
            int y=0;
            foreach(var phone in entries){
                var entry=phone;string key=entry.Id;
                string info=(entry.Paired?(key==r.trusted?"当前":"已配对"):"核对 "+entry.Code)
                    +" · "+(!entry.Here?"离线":Receiver.Wired(entry.Host)?"USB":entry.Host);
                var b=B(list,(entry.Name.Length>17?entry.Name.Substring(0,17)+"…":entry.Name)+"\n"+info,0,y,348,70,()=>{
                    if(!entry.Paired&&!SurfaceDialog.Ask(d,"允许配对？",entry.Name+"\n请在手机核对配对码 "+entry.Code,true))return;
                    bool ok;lock(r)ok=r.SelectPhone(key,true);
                    if(!ok){SurfaceDialog.Ask(d,"暂时无法切换","请确认手机在线，并先结束当前投屏。");return;}
                    if(wizard!=null&&!wizard.IsDisposed)wizard.Close();
                    drafts[0]=drafts[1]=null;audioDraft=null;RefreshOptions();
                    d.DialogResult=DialogResult.OK;
                });
                b.Enabled=entry.Here;b.BackColor=key==r.trusted?M.Tonal:M.Surface;b.ForeColor=M.Deep;
                y+=78;
            }
            d.CancelButton=B(d,"关闭",272,348,104,42,()=>d.DialogResult=DialogResult.Cancel);
            d.ShowDialog(this);
        }
        UpdateView();
    }
    void SwitchProfile(int k){
        if(k==selectedProfile)return;
        drafts[selectedProfile]=editing?Values():null;
        selectedProfile=k;
        string draft=drafts[k];
        RefreshOptions();
        if(draft!=null&&draft!=last){LoadOptions(draft);Dirty();}
    }
    void RefreshOptions(){
        drafts[selectedProfile]=null;
        DisplayProfile(Current);
        notice.Text=selectedProfile==1?"USB / 无线 ADB · D3D11 硬解，自动音画同步":"系统共享 · 根据网络自动调整码率";
    }
    void DisplayProfile(string profile){
        for(int i=0;i<2;i++){
            ((Pill)profiles[i]).Selected=i==selectedProfile;
            profiles[i].BackColor=i==selectedProfile?(liveValue==null?M.Tonal:M.LiveBand):M.Surface;
            profiles[i].ForeColor=i==selectedProfile?(liveValue==null?M.Deep:M.Live):M.Sub;
        }
        ShowAudio();toggles[1].Text=selectedProfile==1?"反控":"仅硬编";
        last=profile;LoadOptions(profile);editing=false;
    }
    static string Display(int index,string value){
        if(index==1)return value+" FPS";
        if(index==2)return value+" Mbps";
        return value=="auto"?"自动":value=="av1"?"AV1":value=="h264"?"H.264":"H.265";
    }
    static readonly string[] modeCodes={"0","1","2","4"};
    static readonly string[] modeNames={"自动分区","仅单路","双路分区","四路硬编"};
    void AddWheel(int row,int k,string label,string[] items,Action<int> changed){
        var w=new OptionWheel(label,items,changed,k==1){BackColor=M.Sheet,Name="wheel"+k};
        options[k]=w;reels[row].Controls.Add(w);
    }
    void ArrangeWheels(Panel strip){
        int count=strip==reels[1]&&selectedProfile==1?2:3;
        for(int i=0;i<Math.Min(count,strip.Controls.Count);i++){
            int left=strip.Width*i/count;
            strip.Controls[i].Bounds=new Rectangle(left,0,strip.Width*(i+1)/count-left,strip.Height);
        }
    }
    string Values(){
        for(int i=1;i<4;i++)if(i!=2)values[4+i]=toggles[i].Checked?"1":"0";
        return StreamOptions.WithAudio(string.Join(",",values),Sound);
    }
    void LoadOptions(string value){
        loading=true;values=value.Split(',');
        options[8].Visible=selectedProfile==0;
        foreach(var strip in reels)ArrangeWheels(strip);
        options[8].Sync(values.Length==9?Array.IndexOf(modeCodes,values[8]):0);
        for(int i=1;i<=3;i++)options[i].Sync(Array.IndexOf(StreamOptions.Choices[i],values[i]));
        options[6].Sync(int.Parse(values[6]));
        for(int i=1;i<4;i++)if(i!=2)toggles[i].Checked=values[i+4]=="1";
        loading=false;Highlight(value);
    }
    void Highlight(string value){
        string[] a=value.Split(',');
        int chosen=a[0]=="0"?4:a[0]=="1440"?3:a[0]=="1080"?2:a[1]=="30"?0:1;
        profileSize.Text=new[]{"720p","720p","1080p","1440 × 2560","原生分辨率"}[chosen]+"   ·   "+a[1]+" FPS";
        quality.SelectLevel(chosen);
    }

    void Dirty(){if(loading)return;editing=true;Highlight(Values());notice.Text=values[1]=="120"?"目标 120 FPS · 本机发起时生效":"尚未保存 · 本机发起时使用当前设置";}
    string displayedCode="";
    bool shown;
    void QueueSessionRefresh(){
        if(IsDisposed||!IsHandleCreated)return;
        try{BeginInvoke(new Action(()=>{if(!IsDisposed)UpdateView();}));}
        catch(InvalidOperationException){} // window closed between check and dispatch
    }
    void SetReadOnly(bool live){
        settingsSheet.Enabled=profiles[0].Enabled=profiles[1].Enabled=!live;
        foreach(var wheel in options)if(wheel!=null){wheel.Live=live;wheel.Invalidate();}
        profileSize.ForeColor=tip.ForeColor=live?M.Live:M.Deep;
        quality.Live=live;quality.Invalidate();
        foreach(var toggle in toggles)if(toggle!=null){((Slider)toggle).Live=live;toggle.Invalidate();}
        undo.Visible=!live;
        int left=live?undo.Left:undo.Right+(int)Math.Round(undo.Width*12.0/116);
        save.Bounds=Rectangle.FromLTRB(left,save.Top,save.Right,save.Bottom);
        save.Text=live?"调整下次投屏":"保存并同步";
        tip.Text=live?"Ctrl + 滚轮缩放画面":"拖动或滚轮调节";
    }
    void LeaveSession(){
        if(liveValue==null)return;
        SetReadOnly(false);
        liveValue=null;
        selectedProfile=previousProfile;
        string draft=drafts[selectedProfile];
        RefreshOptions();
        if(draft!=null){LoadOptions(draft);Dirty();}
    }
    void FollowSession(){
        var session=(r.running||r.busy)?r.sessionSettings:null;
        if(session!=showing){showing=session;editNext=false;}
        bool live=session!=null&&!editNext;
        if(live&&liveValue==null){
            SetReadOnly(true);
            previousProfile=selectedProfile;
            drafts[selectedProfile]=editing?Values():null;
        }else if(!live)LeaveSession();
        heading.Text=live?"本次投屏":editNext?"‹ 返回本次投屏":"串流设置";
        heading.Cursor=editNext?Cursors.Hand:Cursors.Default;
        heading.ForeColor=editNext?M.Accent:live?M.Live:M.Text;
        if(!live)return;
        int lane=r.route=="系统共享"?0:r.route.EndsWith("ADB")?1:selectedProfile;
        string profile=r.SessionProfile(lane==1);
        if(profile!=liveValue||selectedProfile!=lane){
            selectedProfile=lane;liveValue=profile;DisplayProfile(profile);
        }
        notice.Text=r.AwaitingUnlock?"60 秒内解锁原手机可恢复投屏":r.busy&&r.fallbackNotice!=""?r.fallbackNotice:string.Join("  ·  ",new[]{r.audioNotice,r.streamSize,r.streamFormat,r.running&&r.status!="正在投屏"?r.status:r.route}
            .Where(s=>!string.IsNullOrEmpty(s)));
    }
    void UpdateView(){
        lock(r){
            UpdateGlow();
            var transfer=ActiveFiles();
            if(panel!=null&&panel.Session!=transfer){panel.Dispose();panel=null;}
            if(quality.Capture||options.Any(w=>w!=null&&w.Capture))return;
            if(tray!=null){
                string text=r.running?"MashiroCast · 正在投屏":r.AwaitingUnlock?"MashiroCast · 等待手机解锁":r.busy?"MashiroCast · 正在连接":"MashiroCast · 等待连接";
                if(tray.Text!=text)tray.Text=text;
            }
            if(options[4].Value!=int.Parse(Sound))ShowAudio();
            bool known=r.trusted!="",selected=known&&(r.Online||r.busy||r.running);
            bool incoming=!selected&&r.pending!=""&&(DateTime.UtcNow-r.offered).TotalSeconds<5;
            if(displayedPhone!=""&&displayedPhone!=r.trusted){
                LeaveSession();
                if(wizard!=null&&!wizard.IsDisposed)wizard.Close();
                drafts[0]=drafts[1]=null;audioDraft=null;RefreshOptions();
            }
            displayedPhone=r.trusted;displayedPair=incoming?r.pendingKey:"";displayedCode=incoming?r.pending:"";
            devices.Enabled=transfer!=null||!r.busy&&!r.running;
            devices.Text=transfer!=null?"文件互传":r.Phones().Any(p=>!p.Paired&&p.Here)&&known?"新手机配对":"切换手机";
            device.Text=selected?r.name:incoming?r.candidate:"等待设备";
            hint.Text=r.AwaitingUnlock?r.route+"   ·   已停止传输":selected?(r.Online||r.running?"在线   ·   ":"应用离线   ·   ")+(Receiver.Wired(r.ip)?"USB":r.ip):incoming?"请核对手机上的代码   "+r.pending+"   ·   "+(Receiver.Wired(r.pendingIP)?"USB":r.pendingIP):"在同一局域网打开手机端 MashiroCast";
            state.Text=incoming?"请确认两端代码一致":r.running?"正在投屏":selected?r.status:"等待连接请求";
            connect.Enabled=!r.DesktopBlocked&&(incoming||r.running||r.busy||r.Online);
            connect.Text=incoming?"允许配对":r.running?"停止投屏":r.AwaitingUnlock?"取消恢复":r.busy?"取消":"连接投屏";
            string active=r.busy||r.running?r.route:"";
            FollowSession();
            if(liveValue!=null)tip.Text=transfer==null?"Ctrl + 滚轮缩放画面":"Ctrl+C 复制 · Ctrl+V 粘贴";
            mode.Text=active==""?"自动通道":active;pair.Enabled=selected&&!Receiver.Wired(r.ip)&&r.Online&&!r.running&&!r.busy;forget.Enabled=known&&!incoming&&!r.running&&!r.busy;
            if(liveValue==null&&last!=Current){if(!editing)RefreshOptions();else notice.Text="手机已更新设置 · 撤销以加载，保存将覆盖手机设置";}
            if((!known||!pair.Visible)&&wizard!=null&&!wizard.IsDisposed)wizard.Close();
            if(Visible&&r.setup&&!shown){shown=true;OpenSetup();}if(!r.setup)shown=false;
        }
    }
}
class Setup:Form {
    static TextBox Field(Control p,int x,int y,int width,bool secret=false){
        var surface=App.Sheet(p,x,y,width,44,M.Surface);surface.Radius=12;
        var field=new TextBox{Bounds=new Rectangle(12,10,width-24,24),BorderStyle=BorderStyle.None,
            MaxLength=secret?6:5,UseSystemPasswordChar=secret,Font=new Font(App.uiFont,12),
            BackColor=M.Surface,ForeColor=M.Text};
        field.KeyPress+=(s,e)=>{if(!char.IsControl(e.KeyChar)&&!char.IsDigit(e.KeyChar))e.Handled=true;};
        surface.Click+=(s,e)=>field.Focus();surface.Controls.Add(field);return field;
    }
    public Setup(Receiver r,Func<CastSettings> snapshot=null){
        if(snapshot==null)snapshot=r.SavedSettings;
        DoubleBuffered=true;
        App.Init(this,"无线调试",466,488);StartPosition=FormStartPosition.CenterParent;
        Controls.Add(new Mark{Bounds=new Rectangle(22,20,30,30)});
        App.L(this,"配对设备",61,12,170,44,15,true);
        App.L(this,r.ip,231,15,210,38).TextAlign=ContentAlignment.MiddleRight;
        var a=App.Sheet(this,18,68,430,232,M.Hero);a.ForeColor=M.Deep;
        App.L(a,"在手机的「无线调试」中选择「使用配对码配对设备」，保持弹窗打开。",19,10,392,61);
        App.L(a,"六位配对码",19,75,153,23,9);App.L(a,"配对端口（可留空）",204,75,202,23,9);
        var code=Field(a,20,103,169,true);var port=Field(a,205,103,205);
        AcceptButton=App.B(a,"配对并投屏",20,166,390,46,()=>{
            if(!Regex.IsMatch(code.Text,"^[0-9]{6}$")||(port.Text!=""&&!Receiver.PortOK(port.Text))){SurfaceDialog.Ask(this,"配对信息有误","请检查配对码和端口");return;}
            lock(r)r.Pair(port.Text,code.Text,snapshot());Close();
        },true);
        var b=App.Sheet(this,18,314,430,130,M.Sheet);
        App.L(b,"已经配对？",19,10,378,28,11,true);
        App.L(b,"请填写无线调试主页 IP 后的连接端口。",19,38,392,24,9).ForeColor=M.Sub;
        var endpoint=Field(b,20,70,169);
        var direct=App.B(b,"直接连接",205,70,205,44,()=>{
            if(!Receiver.PortOK(endpoint.Text)){SurfaceDialog.Ask(this,"连接信息有误","请填写连接端口");return;}
            lock(r){r.manual=endpoint.Text;r.Cast(false,snapshot());}Close();
        });
        direct.BackColor=M.Hero;
        endpoint.Enter+=(s,e)=>AcceptButton=direct;
        var pairButton=AcceptButton;endpoint.Leave+=(s,e)=>AcceptButton=pairButton;
        App.L(this,"仅在可信 Wi-Fi 上使用。配对端口与连接端口不同。",24,449,420,32,9).ForeColor=M.Sub;
    }
}

