using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

class App:Form,IMessageFilter {
    internal static readonly FontFamily uiFont=LoadTypeface();
    static FontFamily LoadTypeface(){
        try{return new FontFamily("SimHei");}
        catch(ArgumentException){return SystemFonts.MessageBoxFont.FontFamily;}
    }
    Receiver r;
    Label device,hint,state,notice,mode;
    Button connect,pair,forget,devices;
    readonly OptionWheel[] options=new OptionWheel[9];
    string[] values;
    CheckBox[] toggles=new CheckBox[4];
    QualityBar quality;
    readonly Panel[] reels=new Panel[2];
    string audioDraft,displayedPair="",displayedPhone="";
    string Sound { get{return audioDraft??r.config.Split(',')[4];} }
    void ShowAudio(){options[4].Sync(int.Parse(Sound));}
    // Route wheel input by pointer location even if a different field owns keyboard focus.
    public bool PreFilterMessage(ref Message m){
        if(m.Msg!=0x020A||!Enabled||!Visible||Form.ActiveForm!=this)return false;
        var at=Control.MousePosition;
        foreach(var w in options)if(w!=null&&w.Visible&&w.ClientRectangle.Contains(w.PointToClient(at))){
            w.ScrollBy(unchecked((short)(m.WParam.ToInt64()>>16)));return true;
        }
        // Don't roll the last focused value while scrolling elsewhere in a short window.
        if(Control.FromHandle(m.HWnd) is OptionWheel){OnMouseWheel(new MouseEventArgs(MouseButtons.None,0,0,0,unchecked((short)(m.WParam.ToInt64()>>16))));return true;}
        return false;
    }
    static readonly string[] WindowsModes={"窗口化","全屏","全屏窗口化"};
    Card alert;
    Label alertText;
    int seenAlert,alertStart;
    public CastSettings Snapshot(){
        return new CastSettings(StreamOptions.WithAudio(selectedProfile==0?Values():drafts[0]??r.config,Sound),
                                StreamOptions.WithAudio(selectedProfile==1?Values():drafts[1]??r.adbConfig,Sound));
    }
    Label profileSize;
    readonly Button[] profiles=new Button[2];
    readonly string[] drafts=new string[2];
    int selectedProfile;
    string follow="";
    string Current { get {return r.Profile(selectedProfile==1);} }
    string last;
    bool editing,loading;
    Setup wizard;
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread] static void Main(){
        using(var mutex=new System.Threading.Mutex(false,@"Local\MashiroCast-42751")){
            if(!mutex.WaitOne(0)){SurfaceDialog.Ask(null,"MashiroCast","程序已在运行。");return;}
            SetProcessDPIAware();Application.EnableVisualStyles();
            try{
                var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MashiroCast");
                var engine=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"engine");
                if(!File.Exists(Path.Combine(engine,"scrcpy.exe")))throw new FileNotFoundException("请解压完整文件夹，保留 engine 目录。");
                using(var r=new Receiver(folder,engine)){r.Start();Application.Run(new App(r));}
            }catch(Exception e){SurfaceDialog.Ask(null,"启动失败",e.Message);}
        }
    }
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
        devices=B(this,"切换手机",20,180,128,40,ShowPhones);
        devices.BackColor=M.Tonal;devices.ForeColor=M.Deep;
        mode=L(this,"",154,180,116,40,9);mode.ForeColor=M.Sub;
        pair=B(this,"无线调试配对",271,180,136,40,OpenSetup);
        forget=B(this,"忘记设备",414,180,114,40,()=>{if(SurfaceDialog.Ask(this,"忘记设备","只移除 "+r.name+" 的配对记录。系统无线调试请在手机中单独撤销。",true))lock(r)r.Forget();});
        L(this,"串流设置",25,232,170,44,15,true);
        for(int i=0;i<2;i++){
            int k=i;
            profiles[i]=B(this,i==0?"系统共享":"ADB",224+152*i,232,152,44,()=>{lock(r)SwitchProfile(k);});
            ((Pill)profiles[i]).Segment=i==0?-1:1;
            profiles[i].AccessibleName=profiles[i].Text+"参数";
        }
        var sheet=Sheet(this,20,290,508,388,M.Sheet);
        profileSize=L(sheet,"",22,10,275,32,12,true);
        var tip=L(sheet,"拖动或滚轮调节",293,10,193,32,10);tip.ForeColor=M.Sub;tip.TextAlign=ContentAlignment.MiddleRight;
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
            audioDraft=n.ToString();Dirty();if(n==2)notice.Text="仅电脑播放需要已授权的 ADB";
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

        B(this,"撤销",20,719,116,48,()=>{lock(r){audioDraft=null;RefreshOptions();}});
        var save=B(this,"保存并同步",148,719,380,48,()=>{lock(r){r.StoreProfile(selectedProfile==1,Values(),true);audioDraft=null;RefreshOptions();notice.Text=profiles[selectedProfile].Text+"已保存 · 下次连接生效";}},true);

        save.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        connect.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        foreach(var t in toggles)if(t!=null)t.Font=new Font(Font.FontFamily,11);
        foreach(var b in profiles)b.Font=new Font(Font.FontFamily,11);
        var addresses=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address)
            .Where(a=>a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)&&Receiver.Local(a))
            .Select(a=>a.ToString()).Distinct().ToArray();
        var help=L(this,addresses.Length==0?"请连接可信局域网":"本机 IP   "+string.Join("  /  ",addresses),26,770,494,32,10);
        help.ForeColor=M.Sub;help.Cursor=Cursors.Hand;
        help.Click+=(s,e)=>SurfaceDialog.Ask(this,"电脑局域网地址","手机搜索不到时，点「指定电脑」并输入同网段的地址。\n\n"+string.Join("\n",addresses));
        Shown+=(s,e)=>{
            int limit=Screen.FromControl(this).WorkingArea.Height;
            if(Height>limit){AutoScroll=true;Width+=SystemInformation.VerticalScrollBarWidth;Height=limit;Top=Screen.FromControl(this).WorkingArea.Top;}
        };
        alert=Sheet(this,20,714,508,58,Color.FromArgb(50,47,53));alert.Radius=16;
        alertText=L(alert,"",15,6,478,46,10);alertText.ForeColor=Color.White;alertText.TextAlign=ContentAlignment.MiddleCenter;
        alert.Visible=false;alert.BringToFront();
        lock(r)RefreshOptions();
        var timer=new Timer{Interval=350};timer.Tick+=(s,e)=>UpdateView();Disposed+=(s,e)=>timer.Dispose();timer.Start();UpdateView();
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
        for(int i=0;i<2;i++){
            ((Pill)profiles[i]).Selected=i==selectedProfile;
            profiles[i].BackColor=i==selectedProfile?M.Tonal:M.Surface;
            profiles[i].ForeColor=i==selectedProfile?M.Deep:M.Sub;
        }
        ShowAudio();toggles[1].Text=selectedProfile==1?"反控":"仅硬编";
        last=Current;LoadOptions(last);editing=false;
        notice.Text=selectedProfile==1?"USB / 无线 ADB · D3D11 硬解，零额外视频缓冲":"系统共享 · 根据网络自动调整码率";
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
    void UpdateView(){
        if(options.Any(w=>w!=null&&w.Capture))return;
        lock(r){
            if(options[4].Value!=int.Parse(Sound))ShowAudio();
            if(seenAlert!=r.fallbackEvent){
                seenAlert=r.fallbackEvent;
                if(r.fallbackNotice!=""){
                    alertText.Text=r.fallbackNotice;alertStart=Environment.TickCount;alert.Visible=true;
                }
            }
            if(alert.Visible&&(r.fallbackNotice==""||Environment.TickCount-alertStart>=4200))alert.Visible=false;
            bool known=r.trusted!="",selected=known&&(r.Online||r.busy||r.running);
            bool incoming=!selected&&r.pending!=""&&(DateTime.UtcNow-r.offered).TotalSeconds<5;
            if(displayedPhone!=""&&displayedPhone!=r.trusted){
                if(wizard!=null&&!wizard.IsDisposed)wizard.Close();
                drafts[0]=drafts[1]=null;audioDraft=null;RefreshOptions();
            }
            displayedPhone=r.trusted;displayedPair=incoming?r.pendingKey:"";displayedCode=incoming?r.pending:"";
            devices.Enabled=!r.busy&&!r.running;
            devices.Text=r.Phones().Any(p=>!p.Paired&&p.Here)&&known?"新手机配对":"切换手机";
            device.Text=selected?r.name:incoming?r.candidate:"等待设备";
            hint.Text=selected?(r.Online||r.running?"在线   ·   ":"应用离线   ·   ")+(Receiver.Wired(r.ip)?"USB":r.ip):incoming?"请核对手机上的代码   "+r.pending+"   ·   "+(Receiver.Wired(r.pendingIP)?"USB":r.pendingIP):"在同一局域网打开手机端 MashiroCast";
            state.Text=incoming?"请确认两端代码一致":r.running?"正在投屏":selected?r.status:"等待连接请求";
            connect.Enabled=incoming||r.running||r.busy||r.Online;
            connect.Text=incoming?"允许配对":r.running?"停止投屏":r.busy?"取消":"连接投屏";
            string active=r.busy||r.running?r.route:"";
            if(active!=follow){
                follow=active;
                if(!editing&&(active=="无线 ADB"||active=="USB ADB"||active=="系统共享"))SwitchProfile(active=="系统共享"?0:1);
            }
            mode.Text=active==""?"自动通道":active;pair.Enabled=selected&&!Receiver.Wired(r.ip)&&r.Online&&!r.running&&!r.busy;forget.Enabled=known&&!incoming&&!r.running&&!r.busy;
            if(last!=Current){if(!editing)RefreshOptions();else notice.Text="手机已更新设置 · 撤销以加载，保存将覆盖手机设置";}
            if((!known||!pair.Visible)&&wizard!=null&&!wizard.IsDisposed)wizard.Close();
            if(r.setup&&!shown){shown=true;OpenSetup();}if(!r.setup)shown=false;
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

