using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Created on first drop or explicit browse. A drop from the player doesn't
// raise the panel over the picture. The same queue also works in the tray.
sealed class FilePanel : Form {
    internal readonly PhoneFiles Session;
    readonly Action<string,bool> notify;
    readonly ListView list;
    readonly Label location,status,page;
    readonly Button save,send,back,refresh,previous,next,cancel;
    readonly List<Button> shortcuts=new List<Button>();
    readonly Queue<PlayerDrop> pending=new Queue<PlayerDrop>();
    int pendingBytes;
    readonly Stack<int> history=new Stack<int>();
    readonly Timer collect=new Timer{Interval=140};
    string folder="";
    int offset,following=-1;
    bool busy,loaded,dragging;
    volatile bool cancelled;
    int operation;
    bool Ended {get{return IsDisposed||Session.Closed;}}
    PhoneEntry[] Selection {get{return list.SelectedItems.Cast<ListViewItem>().Select(i=>(PhoneEntry)i.Tag).ToArray();}}

    internal FilePanel(PhoneFiles session,string phone,Action<string,bool> notice){
        Session=session;notify=notice;
        App.Init(this,"文件互传 · MashiroCast",624,562);
        DoubleBuffered=true;
        App.L(this,"文件互传",24,12,178,42,18,true);
        App.L(this,phone+"   ·   ADB",26,54,380,26).ForeColor=M.Sub;
        send=App.B(this,"发送到手机",456,24,144,44,Choose,true);
        var strip=App.Sheet(this,20,92,584,52,M.Sheet);
        string[] titles={"手机存储","相机","图片","下载","收件箱"};
        string[] paths={"","DCIM/Camera","Pictures","Download",PhoneFiles.Inbox};
        for(int i=0;i<titles.Length;i++){
            string path=paths[i];
            Button button=App.B(strip,titles[i],6+i*115,6,112,40,()=>Browse(path,0));
            button.Tag=path;
            shortcuts.Add(button);
        }
        back=App.B(this,"上一级",16,151,86,38,Up);
        location=App.L(this,"手机存储",110,151,404,38,10,true);
        refresh=App.B(this,"刷新",526,151,78,38,()=>Browse(folder,offset));
        var card=App.Sheet(this,20,196,584,254,Color.White);
        list=new ListView{Bounds=new Rectangle(10,8,564,238),View=View.Details,HeaderStyle=ColumnHeaderStyle.None,
            FullRowSelect=true,HideSelection=false,BorderStyle=BorderStyle.None,MultiSelect=true,
            ForeColor=M.Text,BackColor=Color.White,SmallImageList=Icons(),ShowItemToolTips=true,AllowDrop=true};
        list.Columns.Add("名称",301);
        list.Columns.Add("大小",92,HorizontalAlignment.Right);
        list.Columns.Add("修改时间",142,HorizontalAlignment.Right);
        card.Controls.Add(list);
        list.Resize+=(s,e)=>SizeColumns();
        list.SelectedIndexChanged+=(s,e)=>RefreshButtons();
        list.ItemActivate+=(s,e)=>{
            var a=Selection;
            if(a.Length==1&&a[0].Folder)Browse(a[0].Path,0);
            else SaveSelection();
        };
        list.ItemDrag+=(s,e)=>DragSelection(e);
        list.KeyDown+=(s,e)=>{
            if(e.KeyCode==Keys.Back){Up();e.Handled=true;}
            if(e.Control&&e.KeyCode==Keys.A){foreach(ListViewItem row in list.Items)row.Selected=true;e.Handled=true;}
        };
        previous=App.B(this,"上一页",18,455,86,36,()=>Browse(folder,history.Peek()));
        page=App.L(this,"",105,455,68,36);page.TextAlign=ContentAlignment.MiddleCenter;
        next=App.B(this,"下一页",174,455,86,36,()=>Browse(folder,following));
        save=App.B(this,"保存到电脑",461,454,142,40,SaveSelection);
        save.BackColor=M.Tonal;save.ForeColor=M.Deep;
        var foot=App.Sheet(this,20,502,584,44,M.Sheet);
        status=App.L(foot,"",14,2,552,40);
        cancel=App.B(foot,"取消",482,3,94,38,()=>{cancelled=true;pending.Clear();pendingBytes=0;Session.Cancel();});
        AllowDrop=true;
        foreach(Control receiver in new Control[]{this,list}){
            receiver.DragEnter+=(s,e)=>{
                if(!Ended&&!dragging&&e.Data.GetDataPresent(DataFormats.FileDrop,false))
                    e.Effect=e.AllowedEffect&DragDropEffects.Copy;
            };
            receiver.DragDrop+=(s,e)=>{
                if(Ended||dragging)return;
                string[] files=e.Data.GetData(DataFormats.FileDrop,false) as string[];
                if(files!=null)foreach(string file in files)Enqueue(file);
            };
        }
        collect.Tick+=(s,e)=>{collect.Stop();SendPending();};
        FormClosing+=(s,e)=>{if(e.CloseReason==CloseReason.UserClosing&&!Session.Closed){e.Cancel=true;Hide();}};
        var icons=list.SmallImageList;
        Disposed+=(s,e)=>{collect.Dispose();icons.Dispose();};
        var handle=Handle;
        RefreshButtons();SizeColumns();
    }
    static ImageList Icons(){
        var icons=new ImageList{ImageSize=new Size(28,36),ColorDepth=ColorDepth.Depth32Bit};
        for(int k=0;k<2;k++){
            using(var bitmap=new Bitmap(28,36)){
                using(var g=Graphics.FromImage(bitmap)){
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    if(k==0){
                        M.Fill(g,M.Accent,1,8,11,9,3);
                        M.Fill(g,M.Accent,1,11,23,17,3);
                        M.Fill(g,Color.FromArgb(160,136,215),1,14,23,14,3);
                    }else{
                        M.Fill(g,M.LiveBand,3,6,18,24,3);
                        M.Fill(g,M.Live,7,14,10,2,1);
                        M.Fill(g,M.Live,7,19,7,2,1);
                    }
                }
                icons.Images.Add(bitmap);
                var handle=icons.Handle;
            }
        }
        return icons;
    }
    void SizeColumns(){
        int space=list.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-4;
        if(space<=0)return;
        list.Columns[1].Width=space*18/100;
        list.Columns[2].Width=space*27/100;
        list.Columns[0].Width=space-list.Columns[1].Width-list.Columns[2].Width;
    }
    internal void Reveal(){
        if(Ended)return;
        if(!Visible)Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();
        if(!busy&&!loaded)Browse("",0);
    }
    static string Bytes(long n){
        if(n<1024)return n+" B";
        if(n<1048576)return (n/1024.0).ToString("0.#")+" KB";
        if(n<1073741824)return (n/1048576.0).ToString("0.#")+" MB";
        return (n/1073741824.0).ToString("0.##")+" GB";
    }
    void Message(string text,bool error=false){
        if(Ended)return;
        status.Text=text;
        status.ForeColor=error?Color.FromArgb(166,55,55):M.Live;
    }
    void RefreshButtons(){
        if(Ended)return;
        bool ready=!busy;
        previous.Enabled=ready&&history.Count>0;
        next.Enabled=ready&&following>=0;
        refresh.Enabled=send.Enabled=ready;
        back.Enabled=ready&&folder!="";
        cancel.Visible=busy&&!dragging;
        status.Width=cancel.Visible?cancel.Left-status.Left:cancel.Right-status.Left-6;
        foreach(Button button in shortcuts){
            button.Enabled=ready;
            button.BackColor=(string)button.Tag==folder?M.Tonal:M.Sheet;
            button.ForeColor=(string)button.Tag==folder?M.Deep:M.Sub;
        }
        save.Enabled=ready&&list.SelectedItems.Count>0&&Selection.All(x=>!x.Folder);
    }
    void Up(){
        if(folder==""||busy)return;
        int index=folder.LastIndexOf('/');
        Browse(index<0?"":folder.Substring(0,index),0);
    }
    // Explicitly marshal every completion back to the window. The tray can
    // receive drops before this panel has ever been shown.
    void Post(Action action){
        if(Ended)return;
        try{BeginInvoke(new Action(()=>{if(!Ended)action();}));}
        catch(InvalidOperationException){}
    }
    void Work<T>(Func<T> work,Action<T,Exception> complete){
        Task.Run(()=>{
            T value=default(T);
            Exception failure=null;
            try{value=work();}catch(Exception ex){failure=ex;}
            Post(()=>complete(value,failure));
        });
    }
    void BeginOperation(){
        operation++;busy=true;cancelled=false;
        Session.ResetCancel();RefreshButtons();
    }
    void EndOperation(){
        if(Ended)return;
        busy=dragging=false;
        RefreshButtons();
        if(pending.Count>0)collect.Start();
    }
    void Browse(string target,int start,string done=null){
        if(Ended||busy||start<0)return;
        BeginOperation();
        Message("正在读取手机文件…");
        int cursor=-1;
        Work(()=>Session.List(target,start,out cursor),(entries,error)=>{
            try{
                if(error!=null||cancelled){
                    Message(cancelled?"已取消":target==PhoneFiles.Inbox?"收到的文件会放在 Download/MashiroCast":target=="DCIM/Camera"?"还没有相机目录，可查看「图片」或「手机存储」":"读取失败，请刷新或检查手机连接",!cancelled);
                    return;
                }
                if(target!=folder||start==0)history.Clear();
                else if(start>offset)history.Push(offset);
                else if(start<offset&&history.Count!=0)history.Pop();
                folder=target;offset=start;following=cursor;loaded=true;
                page.Text="第 "+(history.Count+1)+" 页";
                location.Text=target==""?"手机存储":target.Replace("/","  /  ");
                list.BeginUpdate();
                try{
                    list.Items.Clear();
                    foreach(var entry in entries.OrderByDescending(f=>f.Folder).ThenByDescending(f=>f.Modified)){
                        var row=new ListViewItem(entry.Name,entry.Folder?0:1){Tag=entry,ToolTipText=entry.Name};
                        row.SubItems.Add(entry.Folder?"文件夹":Bytes(entry.Size));
                        row.SubItems.Add(entry.Modified>0&&entry.Modified<253402300800000L?
                            new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(entry.Modified).ToLocalTime().ToString("MM-dd HH:mm"):"");
                        list.Items.Add(row);
                    }
                }finally{list.EndUpdate();}
                Message(done??(entries.Count==0?"此文件夹为空":"双击打开文件夹，选中文件可直接拖到桌面"));
            }finally{EndOperation();}
        });
    }
    void Choose(){
        if(busy||Ended)return;
        using(var picker=new OpenFileDialog{Multiselect=true,Title="发送到手机",CheckFileExists=true,DereferenceLinks=false}){
            if(picker.ShowDialog(this)==DialogResult.OK)foreach(string path in picker.FileNames)Enqueue(path);
        }
    }
    internal void Enqueue(string path){Enqueue(new PlayerDrop(path));}
    internal void Enqueue(PlayerDrop drop){
        if(Ended)return;
        int size=drop.Data==null?drop.Value.Length*2:drop.Data.Length;
        if(pending.Count>=512||size+pendingBytes>PlayerDrop.MaxImage||drop.IsText&&(busy||pending.Count!=0)){
            string reason=drop.IsText?"正在传输，请稍后重新拖入文字":"传输队列已满，请分批拖入";
            Message(reason,true);if(!Visible)notify(reason,true);
            return;
        }
        pending.Enqueue(drop);pendingBytes+=size;
        if(!busy){
            collect.Stop();
            if(drop.IsText||drop.IsImage)SendPending();else collect.Start();
        }
    }
    Action<long,long> Progress(string label){
        int id=operation;
        var watch=Stopwatch.StartNew();
        return (done,size)=>{
            if(size==0||watch.ElapsedMilliseconds<125||Ended)return;
            watch.Restart();
            Post(()=>{if(id==operation&&busy)Message(label+"   ·   "+(done*100/size)+"%   ·   "+Bytes(done)+" / "+Bytes(size));});
        };
    }
    int sent,failed,inserted;
    string pasteNotice;
    string last,reason;
    void SendPending(){
        if(Ended||busy||pending.Count==0)return;
        BeginOperation();
        sent=failed=inserted=0;last=reason=pasteNotice="";
        SendNext();
    }
    void SendNext(){
        if(Ended)return;
        if(!cancelled&&pending.Count>0){
            var drop=pending.Dequeue();
            pendingBytes-=drop.Data==null?drop.Value.Length*2:drop.Data.Length;
            string label=drop.IsText?"正在粘贴文字":"发送第 "+(sent+failed+1)+" 个文件";
            Message(label+"…");
            var progress=Progress(label);
            int state=-1;
            Work(()=>Session.SendDrop(drop,progress,out state),(name,error)=>{
                if(error==null){
                    if(!drop.IsText){last=name;sent++;}
                    if(state==0)inserted++;
                    if(drop.IsText&&state!=0){
                        failed++;
                        reason=state==1?"请先点一下手机输入框":state==2?"密码框不接收拖入内容":
                            state==4?"输入焦点已变化，请重新拖入":"无法粘贴，请检查反控权限和输入框";
                    }else if(!drop.IsText&&state>0){
                        pasteNotice=state==3?"输入框不接收图片":state==4?"焦点已变化":
                            state==5?"未能粘贴图片":state==2?"已跳过密码框":"";
                    }
                }
                else if(!cancelled){
                    failed++;
                    reason=error is IOException&&!(error is EndOfStreamException)&&error.Message.Length<45?
                        error.Message:"请检查手机连接和剩余空间";
                }
                SendNext();
            });
            return;
        }
        EndOperation();
        string result=cancelled?"已取消，已发送 "+sent+" 个文件":failed>0?
            "已发送 "+sent+" 个，"+failed+" 个失败 · "+reason:
            "手机已收到 "+(sent==1?last:sent+" 个文件")+"   ·   "+PhoneFiles.Inbox;
        if(!cancelled&&sent==0)result=failed>0?reason:"已请求粘贴文字";
        if(!cancelled&&failed==0&&sent==1&&pasteNotice!="")result=pasteNotice+"，图片已保存到 "+PhoneFiles.Inbox;
        if(!cancelled&&failed==0&&sent==1&&inserted==1)result="图片已保存，并已请求粘贴";
        Message(result,failed>0);
        if((!Visible||WindowState==FormWindowState.Minimized)&&(failed>0||sent>0||cancelled))notify(result,failed>0);
        if(sent>0&&folder==PhoneFiles.Inbox){
            if(Visible&&failed==0)Browse(folder,0,result);
            else loaded=false;
        }
        if(Visible&&!loaded&&!busy)Browse("",0,result);
    }
    void SaveSelection(){
        if(Ended||busy||!save.Enabled)return;
        var entries=Selection;
        string directory;
        using(var picker=new FolderBrowserDialog{Description="选择电脑上的保存位置"}){
            if(picker.ShowDialog(this)!=DialogResult.OK||Ended||busy)return;
            directory=picker.SelectedPath;
        }
        BeginOperation();
        int count=0;
        Work(()=>{
            foreach(PhoneEntry item in entries){
                if(Session.Closed||cancelled)break;
                string label="正在保存 "+(count+1)+" / "+entries.Length;
                Post(()=>Message(label));
                Session.Save(item,directory,Progress(label));
                count++;
            }
            return count;
        },(saved,error)=>{
            if(error==null&&!cancelled)Message("已保存 "+saved+" 个文件到 "+directory);
            else Message((cancelled?"已取消":"保存失败，请检查连接和目标文件夹")+" · 已保存 "+count+" 个",!cancelled);
            EndOperation();
        });
    }
    void DragSelection(ItemDragEventArgs e){
        if(Ended||busy||e.Button!=MouseButtons.Left||!save.Enabled)return;
        dragging=true;BeginOperation();
        try{
            using(var drag=new PhoneDrag(Session,Selection)){
                Message("拖到桌面或资源管理器文件夹，松开即可复制");
                var effect=list.DoDragDrop(drag,DragDropEffects.Copy);
                Message(drag.Failed?"读取失败，请重新保存":effect==DragDropEffects.Copy?"已复制到电脑":"已取消拖动",drag.Failed);
            }
        }catch(Exception){Message("拖出未完成，请使用「保存到电脑」",true);}
        finally{EndOperation();}
    }
}
