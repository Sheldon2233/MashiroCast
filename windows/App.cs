using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

[assembly:System.Reflection.AssemblyProduct("MashiroCast")]
[assembly:System.Reflection.AssemblyTitle("MashiroCast")]
[assembly:System.Reflection.AssemblyVersion("0.31.1.0")]
[assembly:System.Reflection.AssemblyFileVersion("0.31.1.0")]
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
    Button connect,pair,devices,playbackButton;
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
                                StreamOptions.WithAudio(selectedProfile==1?Values():drafts[1]??r.adbConfig,Sound),null,selectedProfile==1);
    }
    Label profileSize;
    readonly Button[] profiles=new Button[2];
    readonly string[] drafts=new string[2];
    int selectedProfile;
    CastSettings showing;
    string liveValue;
    int previousProfile;
    bool editNext;
    Button undo,save,moreOptions,backToHome;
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
                        if(!mutex.WaitOne(2600))return;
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
        DoubleBuffered=true;r=receiver;Init(this,"MashiroCast",548,628);
        Controls.Add(new Mark{Bounds=new Rectangle(24,19,32,32)});
        L(this,"MashiroCast",66,12,240,44,17,true);
        var machine=L(this,Environment.MachineName,300,15,224,38,10);machine.TextAlign=ContentAlignment.MiddleRight;machine.ForeColor=M.Sub;
        var top=Sheet(this,20,68,508,108,M.Hero);top.ForeColor=M.Deep;
        top.Controls.Add(new PhoneMark{Bounds=new Rectangle(18,28,52,52)});
        device=new InkLabel{Bounds=new Rectangle(86,6,248,36),Font=new Font(uiFont,14,FontStyle.Bold),ForeColor=M.Deep};
        top.Controls.Add(device);
        hint=L(top,"",86,41,248,25,10);hint.ForeColor=M.Sub;
        state=L(top,"",86,66,248,32,11,true);state.ForeColor=M.Deep;
        var statusTip=new ToolTip();Disposed+=(s,e)=>statusTip.Dispose();
        foreach(var l in new[]{device,hint,state})l.TextChanged+=(s,e)=>statusTip.SetToolTip(l,l.Text);
        connect=B(top,"连接",344,31,146,46,()=>{lock(r){
            if(displayedPair!=""){
                if(displayedPair==r.pendingKey&&r.pending==displayedCode)r.Approve();
            }else if(displayedPhone==r.trusted&&r.trusted!=""){
                if(r.running||r.busy)r.Stop();else if(r.Online)r.Cast(false,Snapshot());
            }
        }},true);
        devices=B(this,"切换手机",20,184,136,44,()=>{
            var session=ActiveFiles();
            if(session!=null)OpenFiles(session,null);
            else if(!r.running&&!r.busy)ShowPhones();
        });
        devices.BackColor=M.Tonal;devices.ForeColor=M.Deep;
        devices.MouseEnter+=(s,e)=>statusTip.SetToolTip(devices,ActiveFiles()==null?"选择要投屏的手机":
            "选中手机内容，按 Ctrl+C 复制到电脑。按住 Ctrl 拖动可框选图片。\n点击输入框，用电脑输入法打字或按 Ctrl+V 粘贴。\n也可拖放文件，按 Ctrl+Shift+F 打开文件互传。");
        mode=L(this,"",356,184,166,44,10);mode.ForeColor=M.Sub;mode.TextAlign=ContentAlignment.MiddleRight;
        pair=B(this,"无线 ADB 配对",168,184,184,44,OpenSetup);
        ((Pill)pair).ScanIcon=true;pair.BackColor=M.Tonal;pair.ForeColor=M.Deep;
        statusTip.SetToolTip(pair,"普通投屏无需扫码。首次使用无线调试时，在这里扫码或输入六位码。");
        heading=L(this,"连接方式",25,240,194,44,14,true);
        for(int i=0;i<2;i++){
            int k=i;
            profiles[i]=B(this,i==0?"自动":"ADB",224+152*i,240,152,44,()=>{lock(r)SwitchProfile(k);});
            ((Pill)profiles[i]).Segment=i==0?-1:1;
            profiles[i].AccessibleName=profiles[i].Text+"参数";
            statusTip.SetToolTip(profiles[i],i==0?"优先使用已授权的 ADB 和它的参数，当前页设置用于系统共享。":"只通过 ADB 连接，使用这组参数。");
        }
        var sheet=settingsSheet=Sheet(this,20,294,508,264,M.Sheet);
        profileSize=L(sheet,"",188,12,294,36,12,true);
        profileSize.TextAlign=ContentAlignment.MiddleRight;
        tip=L(sheet,"画质",24,12,134,36,11,true);tip.ForeColor=M.Sub;
        statusTip.SetToolTip(tip,"在投屏窗口按 Ctrl + 滚轮缩放，Ctrl + 0 看全图。");
        quality=new QualityBar{Bounds=new Rectangle(16,44,476,72),BackColor=M.Sheet,Font=new Font(uiFont,11)};
        quality.Changed=k=>{
            Array.Copy(StreamOptions.Levels[k].Split(','),0,values,0,4);
            LoadOptions(string.Join(",",values));Dirty();
        };
        sheet.Controls.Add(quality);
        reels[0]=new Panel{Bounds=new Rectangle(16,120,476,72),BackColor=M.Sheet};
        reels[1]=new Panel{Bounds=new Rectangle(16,6,476,252),BackColor=M.Sheet,Visible=false};
        foreach(var strip in reels)sheet.Controls.Add(strip);
        for(int i=1;i<=3;i++){
            int k=i;
            var items=StreamOptions.Choices[k];
            AddChoice(k,new[]{"","帧率","带宽","编码"}[k],items.Select(v=>Display(k,v)).ToArray(),n=>{values[k]=items[n];Dirty();});
        }
        AddChoice(4,"声音",new[]{"仅手机","双端播放","仅电脑"},n=>{audioDraft=n.ToString();Dirty();});
        var audioHelp=L(reels[0],"仅电脑播放需连接 ADB",0,48,476,24,9);
        audioHelp.TextAlign=ContentAlignment.MiddleCenter;audioHelp.ForeColor=M.Sub;
        options[4].AccessibleDescription=audioHelp.Text;
        AddChoice(6,"显示",WindowsModes,n=>{values[6]=n.ToString();Dirty();});
        AddChoice(8,"分区",modeNames,n=>{Array.Resize(ref values,9);values[8]=modeCodes[n];Dirty();});
        foreach(int i in new[]{1,3}){
            var t=new Slider{Text=i==1?"反控":"置顶",Bounds=new Rectangle(i==1?4:253,211,216,40)};
            t.CheckedChanged+=(s,e)=>Dirty();reels[1].Controls.Add(t);toggles[i]=t;
        }
        moreOptions=B(sheet,"更多设置",16,198,232,48,()=>ExpandSettings(true));
        moreOptions.BackColor=M.Tonal;moreOptions.ForeColor=M.Deep;
        playbackButton=B(sheet,r.playback.Label,260,198,232,48,PlaybackSettings);
        playbackButton.BackColor=M.Tonal;playbackButton.ForeColor=M.Deep;
        backToHome=B(this,"返回主页",20,240,164,44,()=>ExpandSettings(false));
        backToHome.BackColor=M.Tonal;backToHome.Visible=false;
        Application.AddMessageFilter(this);
        Disposed+=(s,e)=>Application.RemoveMessageFilter(this);
        notice=L(this,"",24,568,244,44,10);notice.ForeColor=M.Sub;
        notice.TextChanged+=(s,e)=>statusTip.SetToolTip(notice,notice.Text);

        undo=B(this,"撤销更改",274,568,108,44,()=>{lock(r){
            if(editNext){editNext=false;UpdateView();return;}
            audioDraft=drafts[0]=drafts[1]=null;RefreshOptions();
        }});
        undo.BackColor=M.Tonal;undo.ForeColor=M.Deep;
        save=B(this,"保存设置",392,568,136,44,()=>{
            try{
                lock(r){
                    if(liveValue!=null){editNext=true;UpdateView();return;}
                    r.StoreDrafts(Snapshot());
                    audioDraft=drafts[0]=drafts[1]=null;RefreshOptions();
                }
            }catch(IOException){SurfaceDialog.Ask(this,"未能保存","请检查本机存储空间后重试。");}
            catch(UnauthorizedAccessException){SurfaceDialog.Ask(this,"未能保存","请检查设置目录的写入权限。");}
        },true);
        save.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        connect.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        foreach(var t in toggles)if(t!=null)t.Font=new Font(Font.FontFamily,11);
        foreach(var b in profiles)b.Font=new Font(Font.FontFamily,11);
        var addresses=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address)
            .Where(a=>a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)&&Receiver.Local(a))
            .Select(a=>a.ToString()).Distinct().ToArray();
        var help=mode;
        statusTip.SetToolTip(help,addresses.Length==0?"请连接可信局域网":"查看本机 IP 地址");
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
    void OpenSetup(){
        if(wizard!=null&&!wizard.IsDisposed){wizard.Activate();return;}
        lock(r)if(r.running||r.busy||r.DesktopBlocked)return;
        wizard=new Setup(r,Snapshot);
        wizard.FormClosed+=(s,e)=>{if(wizard==s)wizard=null;};
        wizard.Show(this);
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
            string selected=r.trusted;
            if(selected!=""){
                B(d,"忘记当前手机",18,348,186,44,()=>{
                    if(!SurfaceDialog.Ask(d,"忘记这台手机？","移除 "+r.name+" 的投屏配对记录。系统调试授权请在手机单独撤销。",true))return;
                    lock(r){
                        if(r.busy||r.running||r.trusted!=selected)return;
                        r.Forget();audioDraft=drafts[0]=drafts[1]=null;RefreshOptions();
                    }
                    d.DialogResult=DialogResult.OK;
                });
            }
            d.CancelButton=B(d,"关闭",272,348,104,44,()=>d.DialogResult=DialogResult.Cancel);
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
        UpdateActions();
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
    void AddChoice(int k,string label,string[] items,Action<int> changed){
        var row=new OptionWheel(label,items,changed,k==1){BackColor=M.Sheet,Name="wheel"+k,
            Segments=true,Cursor=Cursors.Hand,AccessibleRole=AccessibleRole.Grouping};
        options[k]=row;
        int position=Array.IndexOf(new[]{1,2,3,6,8},k);
        row.Bounds=k==4?new Rectangle(0,0,476,48):new Rectangle(0,position*42,476,40);
        reels[k==4?0:1].Controls.Add(row);
    }
    void ExpandSettings(bool open){
        SuspendLayout();settingsSheet.SuspendLayout();
        heading.Visible=tip.Visible=profileSize.Visible=quality.Visible=moreOptions.Visible=playbackButton.Visible=reels[0].Visible=!open;
        reels[1].Visible=backToHome.Visible=open;
        if(open)reels[1].BringToFront();
        settingsSheet.ResumeLayout();ResumeLayout();
        (open?(Control)backToHome:moreOptions).Focus();
    }
    string Values(){
        for(int i=1;i<4;i++)if(i!=2)values[4+i]=toggles[i].Checked?"1":"0";
        return StreamOptions.WithAudio(string.Join(",",values),Sound);
    }
    void LoadOptions(string value){
        loading=true;values=value.Split(',');
        options[8].Visible=selectedProfile==0;
        profiles[0].Text=liveValue==null?"自动":"共享";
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

    void UpdateActions(){
        bool live=liveValue!=null;
        if(live){
            save.Text="设置下次投屏";save.Enabled=true;
            save.BackColor=M.LiveBand;save.ForeColor=M.Live;
            save.AccessibleDescription="显示正在使用的参数，修改只影响下一次连接";
            return;
        }
        var draft=Snapshot();
        // Older releases stored audio twice. Ignore an obsolete ADB copy when
        // determining whether the user has edited anything.
        bool changes=draft.Share!=r.config||draft.Adb!=StreamOptions.WithAudio(r.adbConfig,r.config.Split(',')[4]);
        bool next=editNext&&r.sessionSettings!=null;
        undo.Enabled=changes||next;undo.Text=next?"返回本次":"撤销更改";
        save.Enabled=changes;
        save.Text=changes?(next?"保存下次设置":"保存设置"):"已保存";
        save.BackColor=changes?M.Accent:M.Line;save.ForeColor=changes?Color.White:M.Sub;
        notice.ForeColor=changes?M.Accent:M.Sub;
        undo.Visible=changes||next;
        string message;
        if(next)message=changes?"未保存 · 当前投屏不变":"下次连接时生效";
        else if(changes)message="未保存 · 本机发起时使用";
        else message="下次连接时生效";
        notice.Text=message;
        save.AccessibleDescription=message;
    }
    void Dirty(){
        if(loading||liveValue!=null)return;
        var value=Values();
        editing=value!=StreamOptions.WithAudio(Current,Sound);
        Highlight(value);UpdateActions();
    }
    string displayedCode="";
    void QueueSessionRefresh(){
        if(IsDisposed||!IsHandleCreated)return;
        try{BeginInvoke(new Action(()=>{if(!IsDisposed)UpdateView();}));}
        catch(InvalidOperationException){} // window closed between check and dispatch
    }
    void SetReadOnly(bool live){
        quality.Enabled=reels[0].Enabled=reels[1].Enabled=profiles[0].Enabled=profiles[1].Enabled=!live;
        moreOptions.Text=live?"查看本次参数":"更多设置";
        foreach(var wheel in options)if(wheel!=null){wheel.Live=live;wheel.Invalidate();}
        profileSize.ForeColor=tip.ForeColor=live?M.Live:M.Deep;
        quality.Live=live;quality.Invalidate();
        foreach(var toggle in toggles)if(toggle!=null){((Slider)toggle).Live=live;toggle.Invalidate();}
        undo.Visible=!live;
        int left=live?undo.Left:undo.Right+(int)Math.Round(undo.Width*10.0/108);
        save.Bounds=Rectangle.FromLTRB(left,save.Top,save.Right,save.Bottom);
        if(live){save.Text="设置下次投屏";save.Enabled=true;save.BackColor=M.LiveBand;save.ForeColor=M.Live;}
        tip.Text="画质";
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
        bool changed=session!=showing;
        if(changed){showing=session;editNext=false;}
        bool live=session!=null&&!editNext;
        if(live&&liveValue==null){
            SetReadOnly(true);
            previousProfile=selectedProfile;
            drafts[selectedProfile]=editing?Values():null;
        }else if(!live)LeaveSession();
        heading.Text=live?"本次投屏":editNext?"下次投屏":"连接方式";
        heading.ForeColor=editNext?M.Accent:live?M.Live:M.Text;
        if(!live){if(changed)UpdateActions();return;}
        int lane=r.route=="系统共享"?0:r.route.EndsWith("ADB")?1:selectedProfile;
        string profile=r.SessionProfile(lane==1);
        if(profile!=liveValue||selectedProfile!=lane){
            selectedProfile=lane;liveValue=profile;DisplayProfile(profile);
        }
        string summary=r.AwaitingUnlock?"60 秒内解锁原手机可恢复投屏":r.busy&&r.fallbackNotice!=""?r.fallbackNotice:string.Join("  ·  ",new[]{r.audioNotice,r.streamSize,r.streamFormat,r.running&&r.status!="正在投屏"?r.status:r.route}
            .Where(s=>!string.IsNullOrEmpty(s)));
        notice.ForeColor=M.Live;
        notice.Text=r.AwaitingUnlock||r.fallbackNotice!=""||r.audioNotice!=""?summary:"本次只读 · 下次连接生效";
        notice.AccessibleDescription=summary;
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
            device.Text=selected?r.name:incoming?r.candidate:"等待手机连接";
            hint.Text=r.AwaitingUnlock?r.route+"   ·   已停止传输":selected?(r.Online||r.running?"在线   ·   ":"应用离线   ·   ")+(Receiver.Wired(r.ip)?"USB":r.ip):incoming?"核对手机上的八位代码":"请在同一网络打开手机端";
            state.Text=incoming?r.pending:r.running?"正在投屏":selected?r.status:"普通投屏无需扫码";
            connect.Enabled=!r.DesktopBlocked&&(incoming||r.running||r.busy||r.Online);
            connect.Text=incoming?"允许配对":r.running?"停止投屏":r.AwaitingUnlock?"取消恢复":r.busy?"取消":"连接投屏";
            string active=r.busy||r.running?r.route:"";
            FollowSession();
            mode.Text=active==""?(r.NeedsAdbPort?"请检查连接端口":"本机地址"):active;
            pair.Enabled=!r.DesktopBlocked&&!r.running&&!r.busy;
            if(liveValue==null&&last!=Current){
                if(!editing)RefreshOptions();
                else notice.Text="手机有新设置 · 撤销可加载";
            }
            if((!pair.Enabled||!Visible)&&wizard!=null&&!wizard.IsDisposed)wizard.Close();
        }
    }
}
