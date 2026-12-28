using System;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Mode=Receiver.PairMode;
using Step=Receiver.PairStep;

// An ADB grant belongs to Android, independently of the application's TLS
// pairing. A phone can visit Settings (and stop advertising) throughout.
sealed class Setup:Form {
    sealed class QrView:Control {
        bool[,] matrix;
        internal bool[,] Matrix {get{return matrix;}set{matrix=value;Invalidate();}}
        internal QrView(){
            DoubleBuffered=true;BackColor=Color.White;
            AccessibleName="无线调试配对二维码";AccessibleRole=AccessibleRole.Graphic;
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;g.Clear(Color.White);
            if(matrix==null){
                TextRenderer.DrawText(g,Text,Font,ClientRectangle,M.Sub,
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                return;
            }
            int n=matrix.GetLength(0),scale=Math.Min(Width,Height)/n;
            int x0=(Width-n*scale)/2,y0=(Height-n*scale)/2;
            for(int y=0;y<n;y++)for(int x=0;x<n;x++)
                if(matrix[x,y])g.FillRectangle(Brushes.Black,x0+x*scale,y0+y*scale,scale,scale);
        }
    }
    readonly Receiver r;
    readonly Func<CastSettings> snapshot;
    readonly Timer tick=new Timer{Interval=200};
    readonly Pill scan,codeTab;
    readonly Button direct,submit,refresh,finish;
    readonly Card qrSheet,fields,done;
    readonly Label error,clock,codeLabel,portLabel,caption,help,doneText,doneHost;
    readonly QrView qr;
    readonly TextBox address,code,port;
    Receiver.PairSession session;
    Receiver.PairStatus last;
    Mode mode;
    bool ready,working,offerCast;
    static TextBox Field(Control p,string name,int x,int y,int w,int limit,bool secret=false){
        var card=App.Sheet(p,x,y,w,48,Color.White);card.Radius=13;
        var box=new TextBox{Bounds=new Rectangle(13,11,w-26,28),BorderStyle=BorderStyle.None,
            AccessibleName=name,MaxLength=limit,UseSystemPasswordChar=secret,
            Font=new Font(App.uiFont,12),BackColor=Color.White,ForeColor=M.Text};
        box.KeyPress+=(s,e)=>{
            if(!char.IsControl(e.KeyChar)&&!(e.KeyChar>='0'&&e.KeyChar<='9')&&
                !(limit>6&&(e.KeyChar=='.'||e.KeyChar==':')))e.Handled=true;
        };
        card.Click+=(s,e)=>box.Focus();card.Controls.Add(box);return box;
    }
    static void Instruction(Control parent,string n,string title,string line,int y){
        var badge=App.Sheet(parent,255,y+2,28,28,M.Hero);badge.Radius=14;
        var digit=App.L(badge,n,0,0,28,28,10,true);digit.TextAlign=ContentAlignment.MiddleCenter;digit.ForeColor=M.Deep;digit.BackColor=Color.Transparent;
        App.L(parent,title,292,y,154,30,11,true);
        App.L(parent,line,256,y+32,190,26,10).ForeColor=M.Sub;
    }
    public Setup(Receiver owner,Func<CastSettings> readOptions=null){
        r=owner;snapshot=readOptions??r.SavedSettings;
        DoubleBuffered=true;App.Init(this,"无线 ADB 配对",504,548);
        StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;MinimizeBox=false;
        Controls.Add(new Mark{Bounds=new Rectangle(24,21,32,32)});
        App.L(this,"无线 ADB 配对",68,12,315,46,16,true);
        App.L(this,"仅授权可信电脑。普通投屏无需开启无线调试。",26,58,458,30,10).ForeColor=M.Sub;
        scan=(Pill)App.B(this,"扫码配对",24,100,228,44,()=>Choose(Mode.Scan));
        codeTab=(Pill)App.B(this,"配对码",252,100,228,44,()=>Choose(Mode.Code));
        scan.Segment=-1;codeTab.Segment=1;
        qrSheet=App.Sheet(this,24,160,456,270,M.Sheet);
        qr=new QrView{Bounds=new Rectangle(15,24,222,222),Font=new Font(App.uiFont,10)};
        qrSheet.Controls.Add(qr);
        Instruction(qrSheet,"1","手机点扫码配对","打开手机端 MashiroCast",18);
        Instruction(qrSheet,"2","开启无线调试","选择「二维码配对」",87);
        Instruction(qrSheet,"3","扫码后返回","回到应用核对设备",156);
        refresh=App.B(qrSheet,"刷新二维码",255,218,180,42,()=>Choose(Mode.Scan,true));
        refresh.BackColor=M.Tonal;refresh.ForeColor=M.Deep;
        fields=App.Sheet(this,24,160,456,270,M.Sheet);
        caption=App.L(fields,"",20,7,418,33,11,true);
        help=App.L(fields,"",20,39,420,25,10);help.ForeColor=M.Sub;
        App.L(fields,"手机 IP 地址",20,70,229,25,10);
        portLabel=App.L(fields,"",274,70,167,25,10);
        address=Field(fields,"手机 IP 地址",20,99,241,21);
        port=Field(fields,"端口",274,99,162,5);
        codeLabel=App.L(fields,"六位配对码",20,157,215,25,10);
        code=Field(fields,"六位配对码",20,188,194,6,true);
        submit=App.B(fields,"配对并连接",229,188,207,48,Submit,true);
        done=App.Sheet(this,24,160,456,270,M.LiveBand);
        var title=App.L(done,"无线 ADB 已连接",15,24,426,45,16,true);
        title.TextAlign=ContentAlignment.MiddleCenter;title.ForeColor=M.Live;
        doneHost=App.L(done,"",15,72,426,30,11);doneHost.TextAlign=ContentAlignment.MiddleCenter;
        doneText=App.L(done,"",28,107,400,66,11);doneText.TextAlign=ContentAlignment.MiddleCenter;
        finish=App.B(done,"完成",115,191,226,48,Finish,true);
        finish.BackColor=M.Live;
        error=App.L(this,"",26,433,453,43,10);error.ForeColor=M.Sub;
        clock=App.L(this,"",336,433,142,43,10);clock.ForeColor=M.Accent;
        clock.TextAlign=ContentAlignment.MiddleRight;clock.Visible=false;
        direct=App.B(this,"已经配对？填写连接端口",18,483,228,44,()=>Choose(Mode.Connect));
        CancelButton=App.B(this,"关闭",371,483,109,44,Close);
        ((Button)CancelButton).BackColor=M.Tonal;
        tick.Tick+=(s,e)=>Poll();
        Shown+=(s,e)=>{
            lock(r){
                if(r.Online&&Receiver.PhoneAddress(r.ip))address.Text=r.ip;
                else if((DateTime.UtcNow-r.offered).TotalSeconds<5&&Receiver.PhoneAddress(r.pendingIP))address.Text=r.pendingIP;
            }
            Choose(r.NeedsAdbPort&&address.Text!=""?Mode.Connect:Mode.Scan,true);tick.Start();
        };
    }
    void ClearPending(){
        if(session!=null)r.CancelPairing(session);
        session=null;last=null;
        if(!qr.IsDisposed)qr.Matrix=null;
        if(!clock.IsDisposed){clock.Visible=false;clock.Text="";}
        if(!code.IsDisposed)code.Clear();
    }
    protected override void Dispose(bool disposing){
        if(disposing){tick.Dispose();ClearPending();}
        base.Dispose(disposing);
    }
    protected override void OnFormClosing(FormClosingEventArgs e){
        tick.Stop();ClearPending();base.OnFormClosing(e);
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key){
        if(key==Keys.Escape){Close();return true;}return base.ProcessCmdKey(ref msg,key);
    }
    void Message(string text,bool warn=false){
        error.Text=text;error.ForeColor=warn?Color.FromArgb(148,54,37):M.Sub;
    }
    void Busy(bool value){
        working=value;address.Enabled=port.Enabled=code.Enabled=submit.Enabled=!value;
        submit.Text=value?"连接中…":mode==Mode.Code?"配对并连接":"连接 ADB";
    }
    void Choose(Mode next,bool force=false){
        if(!force&&next==mode&&!ready)return;
        ClearPending();mode=next;ready=false;
        bool camera=next==Mode.Scan,withCode=next==Mode.Code;
        scan.Selected=camera;codeTab.Selected=withCode;
        foreach(var tab in new[]{scan,codeTab}){
            tab.BackColor=tab.Selected?M.Hero:M.Surface;
            tab.ForeColor=tab.Selected?M.Deep:M.Text;tab.Invalidate();
        }
        qrSheet.Visible=camera;fields.Visible=!camera;done.Visible=false;
        direct.Visible=next!=Mode.Connect;
        AcceptButton=camera?null:submit;
        Message("");Busy(false);
        if(camera){
            qr.Text="正在生成二维码…";
            session=r.BeginPairing(Mode.Scan);
            if(session==null){Message("请先结束当前投屏或解锁电脑",true);return;}
            Poll();return;
        }
        // Do not carry a pasted pairing endpoint into the connect-only form.
        if(address.Text.Contains(":"))address.Text=address.Text.Split(':')[0];
        port.Clear();
        caption.Text=withCode?"在「无线调试」中选择「使用配对码配对设备」":"打开手机的「无线调试」主页";
        help.Text=withCode?"保持弹窗打开，输入手机 IP 或粘贴完整的 IP:端口。":"在「IP 地址和端口」一栏查看连接端口。";
        portLabel.Text=withCode?"配对端口（选填）":"连接端口";
        port.AccessibleName=portLabel.Text;
        codeLabel.Visible=code.Parent.Visible=withCode;
        Message(withCode?"配对端口可自动查找，请输入手机显示的六位码。":"连接端口与六位码弹窗里的配对端口不同。");
        if(address.Text=="")address.Focus();else if(withCode)code.Focus();else port.Focus();
    }
    void Submit(){
        if(working||ready||mode==Mode.Scan)return;
        string host,number;
        if(!Receiver.PairFields(address.Text,port.Text,out host,out number)){
            Message("请检查手机的局域网 IPv4 地址和端口",true);address.Focus();return;
        }
        if(mode==Mode.Code&&!Regex.IsMatch(code.Text,@"\A[0-9]{6}\z")){
            Message("请输入手机弹窗中的六位配对码",true);code.Focus();return;
        }
        if(mode==Mode.Connect&&number==""){Message("请输入无线调试主页的连接端口",true);port.Focus();return;}
        session=r.BeginPairing(mode,host,number,code.Text);
        if(session==null){Message("请先结束当前投屏或解锁电脑",true);return;}
        code.Clear();last=null;Busy(true);Poll();
    }
    bool CanCast(){
        lock(r)return ready&&session!=null&&!session.Cancelled&&!r.DesktopBlocked&&r.Online&&
            r.ip==last.Host&&!r.busy&&!r.running;
    }
    void Finish(){
        lock(r){
            if(offerCast){
                if(!CanCast()){Message("请先回到手机端，确认当前设备",true);return;}
                var options=snapshot();
                r.Cast(false,new CastSettings(options.Share,options.Adb,options.Hint,true));
            }
        }
        Close();
    }
    void Poll(){
        if(IsDisposed||Disposing||session==null)return;
        if(session.Cancelled){Close();return;}
        var current=session.State;
        clock.Visible=current.Step==Step.Scanning;
        if(current.Step==Step.Scanning){
            if(session.Seconds==0){qr.Text="请刷新二维码";ClearPending();Message("二维码已过期，请刷新",true);return;}
            clock.Text=session.Seconds+" 秒后过期";
        }else clock.Text="";
        if(current!=last){
            last=current;
            if(mode==Mode.Scan)qr.Text=current.Step==Step.Failed?"请刷新二维码":current.Step==Step.Connecting?"正在验证连接…":"正在生成二维码…";
            qr.Matrix=current.Pixels;
            Message(current.Message,current.Step==Step.Failed);
            if(current.Step==Step.Failed)Busy(false);
            if(current.Step==Step.NeedPort){
                address.Text=current.Host;Choose(Mode.Connect,true);Message(current.Message);return;
            }
            if(current.Step==Step.Ready){
                ready=true;doneHost.Text=current.Host;
                fields.Visible=qrSheet.Visible=direct.Visible=false;done.Visible=true;
                AcceptButton=finish;Message("ADB 授权和投屏应用的设备确认相互独立。");
            }
        }
        if(ready){
            offerCast=CanCast();
            finish.Text=offerCast?"开始投屏":"完成";
            doneText.Text=offerCast?"手机已就绪，将使用电脑上的串流设置。":"请在这台手机上打开 MashiroCast，\n首次连接时在电脑上核对并允许配对。";
        }
    }
}
