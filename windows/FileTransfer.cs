using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Only the trusted player can emit these frames. In particular, a selection
// that looks like a local path must remain text, even if that file exists.
sealed class PlayerDrop {
    internal const int Text=-1,Picture=-2,Dib=-3,Single=-4,Error=-5,MaxImage=32*1024*1024;
    internal readonly int Kind;
    internal readonly byte[] Data;
    internal readonly string Value;
    readonly Stopwatch age=Stopwatch.StartNew();
    internal bool Fresh {get{return age.ElapsedMilliseconds<1200;}}
    internal bool IsText {get{return Kind==Text;}}
    internal bool IsImage {get{return Kind==Picture||Kind==Dib||
        Kind==Single&&System.Text.RegularExpressions.Regex.IsMatch(Value,@"\.(png|jpe?g|gif|webp|bmp|heic|heif|avif)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);}}
    internal PlayerDrop(string value){Value=value;}
    PlayerDrop(int kind,string value,byte[] data){Kind=kind;Value=value;Data=data;}
    internal static PlayerDrop Read(BinaryReader reader){
        int prefix=reader.ReadInt32();
        int kind=prefix<0?prefix:0;
        int size=prefix<0?reader.ReadInt32():prefix;
        bool picture=kind==Picture||kind==Dib;
        if(kind<Error||size<0||size>(picture?MaxImage:131072)||size==0&&kind!=0&&kind!=Error)
            throw new InvalidDataException();
        byte[] raw=reader.ReadBytes(size);
        if(raw.Length!=size)throw new EndOfStreamException();
        if(picture)return new PlayerDrop(kind,null,raw);
        string value=new UTF8Encoding(false,true).GetString(raw);
        if(value.IndexOf('\0')>=0)throw new InvalidDataException();
        if(kind==Text)value=value.Replace("\r\n","\n").Replace('\r','\n');
        return new PlayerDrop(kind,value,null);
    }
    // Accept common uncompressed Windows DIBs. Decode bounded pixel rows,
    // not arbitrary external profiles or paths embedded in a bitmap header.
    internal static byte[] Png(byte[] data){
        if(data.Length<40||data.Length>MaxImage)throw new InvalidDataException();
        int head=BitConverter.ToInt32(data,0),width=BitConverter.ToInt32(data,4),height=BitConverter.ToInt32(data,8);
        int bits=BitConverter.ToUInt16(data,14),format=BitConverter.ToInt32(data,16);
        if((head!=40&&head!=108&&head!=124)||width<1||width>16384||height==0||height< -16384||height>16384
                ||BitConverter.ToUInt16(data,12)!=1||(bits!=24&&bits!=32)||(format!=0&&format!=3)
                ||BitConverter.ToInt32(data,32)!=0)throw new InvalidDataException();
        int rows=Math.Abs(height),stride=((width*bits+31)/32)*4;
        int offset=head+(head==40&&format==3?12:0);
        if(offset+(long)stride*rows>data.Length)throw new InvalidDataException();
        if(format==3&&(BitConverter.ToInt32(data,40)!=0xff0000||BitConverter.ToInt32(data,44)!=0xff00||
                       BitConverter.ToInt32(data,48)!=0xff))throw new InvalidDataException();
        bool alpha=bits==32&&head>=108&&BitConverter.ToUInt32(data,52)==0xff000000u;
        var pixel=bits==24?System.Drawing.Imaging.PixelFormat.Format24bppRgb:
            alpha?System.Drawing.Imaging.PixelFormat.Format32bppArgb:System.Drawing.Imaging.PixelFormat.Format32bppRgb;
        using(var bitmap=new System.Drawing.Bitmap(width,rows,pixel))
        using(var result=new MemoryStream()){
            var locked=bitmap.LockBits(new System.Drawing.Rectangle(0,0,width,rows),System.Drawing.Imaging.ImageLockMode.WriteOnly,pixel);
            try{
                for(int i=0;i<rows;i++)
                    System.Runtime.InteropServices.Marshal.Copy(data,offset+(height<0?i:rows-1-i)*stride,
                        IntPtr.Add(locked.Scan0,i*locked.Stride),width*(bits/8));
            }finally{bitmap.UnlockBits(locked);}
            bitmap.Save(result,System.Drawing.Imaging.ImageFormat.Png);
            return result.ToArray();
        }
    }
    internal static string ImageExtension(byte[] data){
        if(data.Length>=12){
            if(data[0]==137&&Encoding.ASCII.GetString(data,1,7)=="PNG\r\n\x1a\n")return ".png";
            if(data[0]==255&&data[1]==216&&data[2]==255)return ".jpg";
            if(Encoding.ASCII.GetString(data,0,4)=="GIF8")return ".gif";
            if(data[0]=='B'&&data[1]=='M')return ".bmp";
            if(Encoding.ASCII.GetString(data,0,4)=="RIFF"&&Encoding.ASCII.GetString(data,8,4)=="WEBP")return ".webp";
        }
        throw new IOException("未获取到有效图片，请拖入原图文件");
    }
}

sealed class PhoneEntry {
    internal string Name,Path;
    internal bool Folder;
    internal long Size,Modified;
}

// A session owns the player's write-only event handle and one random
// abstract Android socket. No wildcard device selection or LAN listener.
sealed class PhoneFiles : IDisposable {
    internal const string Inbox="Download/MashiroCast";
    const long Limit=128L<<30;
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    readonly string serial,id=Guid.NewGuid().ToString("N");
    readonly AnonymousPipeServerStream events;
    readonly bool wired;
    readonly int adbPort;
    readonly object guard=new object();
    TcpClient active;
    volatile bool closed;
    bool cancelled;
    internal bool Closed {get{return closed;}}
    internal event Action<PhoneFiles,PlayerDrop> Drop;

    internal static PhoneFiles Prepare(string settings,string serial,bool wired,ProcessStartInfo start){
        start.EnvironmentVariables.Remove("MC_FILE_ID");
        start.EnvironmentVariables.Remove("MC_FILE_PIPE");
        if(!StreamOptions.Valid(settings)||settings.Split(',')[5]!="1"||String.IsNullOrEmpty(serial))return null;
        return new PhoneFiles(serial,wired,start);
    }
    PhoneFiles(string serial,bool wired,ProcessStartInfo start){
        this.serial=serial;
        adbPort=AdbPort(start);
        // Share ADB with video and uncompressed audio. Never queue a whole
        // file in adbd or make a burst after a scheduling pause.
        this.wired=wired;
        events=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable,65536);
        start.EnvironmentVariables["MC_FILE_PIPE"]=events.GetClientHandleAsString();
        start.EnvironmentVariables["MC_FILE_ID"]=id;
    }
    internal void Start(){
        events.DisposeLocalCopyOfClientHandle();
        Task.Run(()=>{
            try{
                using(var input=new BinaryReader(events,Utf8,true)){
                    while(!closed){
                        PlayerDrop payload=PlayerDrop.Read(input);
                        var action=Drop;
                        if(action!=null&&!closed)action(this,payload);
                    }
                }
            }catch(IOException){}catch(InvalidDataException){}catch(ObjectDisposedException){}catch(ArgumentException){}
        });
    }
    public void Dispose(){
        lock(guard){
            if(closed)return;
            closed=true;
            Drop=null;
            if(active!=null)active.Close();
        }
        events.Dispose();
    }
    internal void Cancel(){lock(guard){cancelled=true;if(active!=null)active.Close();}}
    internal void ResetCancel(){lock(guard)cancelled=false;}
    static byte[] Exact(Stream stream,int size){
        byte[] data=new byte[size];
        for(int pos=0;pos<size;){
            int n=stream.Read(data,pos,size-pos);
            if(n<=0)throw new EndOfStreamException();
            pos+=n;
        }
        return data;
    }
    static int Byte(Stream stream){
        int b=stream.ReadByte();
        if(b<0)throw new EndOfStreamException();
        return b;
    }
    static void Check(Stream stream){
        if(Byte(stream)!=0)throw new IOException("手机无法访问文件，请检查路径和剩余空间");
    }
    static int Read32(Stream stream){return IPAddress.NetworkToHostOrder(BitConverter.ToInt32(Exact(stream,4),0));}
    static long Read64(Stream stream){return IPAddress.NetworkToHostOrder(BitConverter.ToInt64(Exact(stream,8),0));}
    static string ReadName(Stream stream){
        int n=Read32(stream);
        if(n<1||n>1024)throw new InvalidDataException();
        string name=Utf8.GetString(Exact(stream,n));
        if(name.StartsWith(".")||name.IndexOfAny(new[]{'/','\\','\0'})>=0)throw new InvalidDataException();
        return name;
    }
    static void Adb(Stream stream,string command){
        byte[] data=Utf8.GetBytes(command);
        if(data.Length>4096)throw new InvalidDataException();
        stream.Write(Encoding.ASCII.GetBytes(data.Length.ToString("x4")),0,4);
        stream.Write(data,0,data.Length);
        if(Encoding.ASCII.GetString(Exact(stream,4))!="OKAY")throw new IOException("ADB 文件连接不可用，请重新投屏");
    }
    static int AdbPort(ProcessStartInfo start){
        string s=start.EnvironmentVariables["ADB_SERVER_SOCKET"]??"";
        string port=start.EnvironmentVariables["ANDROID_ADB_SERVER_PORT"];
        if(s!=""){
            if(!s.StartsWith("tcp:localhost:")&&!s.StartsWith("tcp:127.0.0.1:")&&s.Split(':').Length!=2)
                throw new IOException("文件互传仅支持本机 ADB 服务");
            port=s.Substring(s.LastIndexOf(':')+1);
        }
        if(String.IsNullOrEmpty(port))return 5037;
        int value;
        if(!int.TryParse(port,out value)||value<1||value>65535)throw new IOException("ADB 端口无效");
        return value;
    }
    NetworkStream Open(int op,string path,long parameter){
        var client=new TcpClient(AddressFamily.InterNetwork);
        lock(guard){
            if(closed||cancelled||active!=null){
                client.Close();
                throw new IOException(closed?"投屏已结束":cancelled?"已取消":"请等待当前传输完成");
            }
            active=client;
        }
        try{
            client.NoDelay=true;
            client.ReceiveTimeout=client.SendTimeout=20000;
            client.ReceiveBufferSize=client.SendBufferSize=65536;
            client.Connect(IPAddress.Loopback,adbPort);
            var stream=client.GetStream();
            Adb(stream,"host:transport:"+serial);
            Adb(stream,"localabstract:mcf_"+id);
            byte[] bytes=Utf8.GetBytes(path);
            if(bytes.Length>(op==4?131072:4096))throw new InvalidDataException();
            using(var header=new BinaryWriter(stream,Utf8,true)){
                header.Write((byte)op);
                header.Write(IPAddress.HostToNetworkOrder(bytes.Length));
                header.Write(bytes);
                if(op==1)header.Write(IPAddress.HostToNetworkOrder((int)parameter));
                if(op==2)header.Write(wired);
                if(op==3||op==5)header.Write(IPAddress.HostToNetworkOrder(parameter));
            }
            Check(stream);
            return stream;
        }catch{Finish();throw;}
    }
    void Finish(){
        lock(guard){
            if(active!=null)active.Close();
            active=null;
        }
    }
    internal List<PhoneEntry> List(string path,int offset,out int next){
        var result=new List<PhoneEntry>();
        using(var stream=Open(1,path,offset)){
            try{
                for(int kind;(kind=Byte(stream))!=0;){
                    if((kind!=1&&kind!=2)||result.Count>=200)throw new InvalidDataException();
                    string name=ReadName(stream);
                    var item=new PhoneEntry{Name=name,Path=path==""?name:path+"/"+name,Folder=kind==1,
                        Size=Read64(stream),Modified=Read64(stream)};
                    if(item.Size<0||item.Size!=0&&item.Folder)throw new InvalidDataException();
                    result.Add(item);
                }
                next=Read32(stream);
                if(next!=-1&&next<=offset)throw new InvalidDataException();
            }finally{Finish();}
        }
        return result;
    }
    // Bound outstanding work in each direction. A deadline that's already
    // late resets to now, so slow storage never causes a catch-up burst.
    sealed class Pacer {
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly int rate;
        long due;
        public Pacer(int rate){this.rate=rate;}
        public void Add(int count){
            long now=clock.ElapsedTicks;
            due=Math.Max(due,now-Stopwatch.Frequency/100)+count*Stopwatch.Frequency/rate;
            int delay=(int)((due-now)*1000/Stopwatch.Frequency);
            if(delay>0)Thread.Sleep(delay);
        }
    }
    internal static bool LocalPath(string path){
        return path!=null&&path.Length>3&&Char.IsLetter(path[0])&&path[1]==':'&&path[2]=='\\'
            && path.IndexOf(':',2)<0 && !path.Contains("\0");
    }
    internal string Send(string path,Action<long,long> progress){
        int status;
        return SendDrop(new PlayerDrop(path),progress,out status);
    }
    internal string SendDrop(PlayerDrop drop,Action<long,long> progress,out int status){
        status=-1;
        if(drop.Kind==PlayerDrop.Error)throw new IOException("拖放内容过大或格式不支持，请改用文件");
        if(drop.IsText){
            if(!drop.Fresh)throw new IOException("输入已过期，请重新拖入文字");
            using(var stream=Open(4,drop.Value,0)){
                try{status=Byte(stream);return "";}finally{Finish();}
            }
        }
        if(drop.Data!=null){
            byte[] bytes=drop.Kind==PlayerDrop.Dib?PlayerDrop.Png(drop.Data):drop.Data;
            string name="拖入图片-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+PlayerDrop.ImageExtension(bytes);
            using(var memory=new MemoryStream(bytes,false))
                return Upload(memory,name,drop.Fresh,progress,out status);
        }
        string path=drop.Value;
        if(!LocalPath(path)||!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("请拖入本地文件，暂不支持文件夹或链接");
        using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan)){
            return Upload(file,Path.GetFileName(path),drop.IsImage&&drop.Fresh,progress,out status);
        }
    }
    string Upload(Stream file,string name,bool paste,Action<long,long> progress,out int status){
        status=-1;
        long size=file.Length,done=0;
        if(size>Limit)throw new IOException("单个文件不能超过 128 GB");
        using(var stream=Open(paste?5:3,name,size)){
            try{
                byte[] buf=new byte[32768];
                var pace=new Pacer((wired?32:5)*1024*1024);
                while(done<size){
                    int n=file.Read(buf,0,(int)Math.Min(buf.Length,size-done));
                    if(n<=0)throw new EndOfStreamException();
                    stream.Write(buf,0,n);
                    done+=n;
                    if(done<size)pace.Add(n);
                    if(progress!=null)progress(done,size);
                }
                stream.WriteByte(0);
                Check(stream);
                string actual=ReadName(stream);
                if(paste)status=Byte(stream);
                return actual;
            }finally{Finish();}
        }
    }
    internal sealed class Download : IDisposable {
        readonly PhoneFiles owner;
        readonly NetworkStream stream;
        internal readonly long Length;
        internal long Position {get;private set;}
        bool finished;
        internal Download(PhoneFiles owner,PhoneEntry item){
            this.owner=owner;
            stream=owner.Open(2,item.Path,0);
            try{
                Length=Read64(stream);
                if(Length<0||Length>Limit||Length!=item.Size)throw new IOException("文件已变化，请刷新后重试");
                if(Length==0)Complete();
            }catch{Dispose();throw;}
        }
        void Complete(){Check(stream);Dispose();}
        internal int Read(byte[] data,int offset,int count){
            if(finished&&Position!=Length)throw new EndOfStreamException();
            int total=0;
            while(total<count&&Position<Length){
                int n=stream.Read(data,offset+total,(int)Math.Min(32768,Math.Min(count-total,Length-Position)));
                if(n<=0)throw new EndOfStreamException();
                total+=n;
                Position+=n;
                if(Position==Length)Complete();
            }
            return total;
        }
        public void Dispose(){
            if(finished)return;
            finished=true;
            stream.Dispose();
            owner.Finish();
        }
    }
    internal static string SafeName(string name){
        foreach(char c in Path.GetInvalidFileNameChars())name=name.Replace(c,'_');
        name=name.TrimEnd(' ','.');
        if(name.Length==0||name.Length>255)throw new InvalidDataException();
        if(System.Text.RegularExpressions.Regex.IsMatch(name,@"^(CON|AUX|NUL|PRN|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))name="_"+name;
        return name;
    }
    internal string Save(PhoneEntry item,string directory,Action<long,long> progress){
        string name=SafeName(item.Name);
        string temp=Path.Combine(directory,".mc-"+Guid.NewGuid().ToString("N")+".part");
        using(var download=new Download(this,item)){
            try{
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    byte[] buf=new byte[65536];
                    int count;
                    while((count=download.Read(buf,0,buf.Length))>0){
                        file.Write(buf,0,count);
                        if(progress!=null)progress(download.Position,download.Length);
                    }
                }
                for(int i=0;i<10000;i++){
                    string path=Path.Combine(directory,i==0?name:
                        Path.GetFileNameWithoutExtension(name)+" ("+i+")"+Path.GetExtension(name));
                    if(File.Exists(path)||Directory.Exists(path))continue;
                    File.Move(temp,path);
                    return path;
                }
                throw new IOException("同名文件过多，请更换文件夹");
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
