using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

// Request the high-performance GPU just for the bundled player, preserving any existing user choice.
sealed class GpuPreference : IDisposable {
    const string Key=@"Software\Microsoft\DirectX\UserGpuPreferences", High="GpuPreference=2;";
    string owned;
    public GpuPreference(string path){
        try{
            using(var key=Registry.CurrentUser.CreateSubKey(Key)){
                string file=Path.GetFullPath(path);
                if(key.GetValue(file)==null){key.SetValue(file,High,RegistryValueKind.String);owned=file;}
            }
        }catch(Exception){}
    }
    public void Dispose(){
        if(owned==null)return;
        try{
            using(var key=Registry.CurrentUser.OpenSubKey(Key,true))
                if(key!=null&&High.Equals(key.GetValue(owned)))key.DeleteValue(owned,false);
        }catch(Exception){}
        owned=null;
    }
}

partial class Receiver {
    // Scrcpy can resize a window when the phone rotates. Restore the desktop rectangle
    // only after texture changes, without polling a window on every video frame.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int hgt,uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);
    void RestoreBorderless(System.Diagnostics.Process process,int id){
        Task.Delay(220).ContinueWith(t=>{
            try{
                lock(this){
                    if(id!=generation||process!=player||process.HasExited)return;
                    process.Refresh();
                    var handle=process.MainWindowHandle;
                    if(handle==IntPtr.Zero||IsIconic(handle))return;
                    var b=System.Windows.Forms.Screen.FromHandle(handle).Bounds;
                    SetWindowPos(handle,IntPtr.Zero,b.Left,b.Top,b.Width,b.Height,0x4014);
                }
            }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        });
    }
    const int UsbPort=42752;
    const string Mapping="tcp:42752 tcp:42752";
    TcpListener cable;
    volatile string cableSerial="";
    Task monitor;
    internal bool localTest;
    public static bool Wired(string host){return host!=null&&host.StartsWith("USB:",StringComparison.Ordinal);}
    public static bool SafeSerial(string serial){return serial!=null&&Regex.IsMatch(serial,@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,126}\z");}
    internal string UsbSelector="-d";
    internal void StartCable(){
        try{
            cable=new TcpListener(IPAddress.Loopback,UsbPort);cable.Start(4);
            Task.Run(()=>Accept(cable));
            monitor=Task.Run((Action)WatchCable);
        }catch(SocketException){cable=null;}
    }
    void WatchCable(){
        string installed="";
        try{
            while(!quit){
                try{
                    string serial=Adb(UsbSelector+" get-serialno").Trim();
                    if(!SafeSerial(serial)||serial=="unknown"||Adb("-s "+serial+" get-state").Trim()!="device"){
                        cableSerial="";
                    }else{
                        string prefix="-s "+serial+" reverse ";
                        string list=Adb(prefix+"--list");
                        if(!list.Contains(Mapping)){
                            string result=Adb(prefix+"--no-rebind "+Mapping);
                            if(!result.Contains("error")&&!result.Contains("failed"))installed=serial;
                            list=Adb(prefix+"--list");
                        }
                        cableSerial=list.Contains(Mapping)?serial:"";
                    }
                }catch(Exception){cableSerial="";}
                for(int i=0;i<30&&!quit;i++)Thread.Sleep(100);
            }
        }finally{
            if(installed!="")try{
                var prefix="-s "+installed+" reverse ";
                if(Adb(prefix+"--list").Contains(Mapping))Adb(prefix+"--remove tcp:42752");
            }catch(Exception){}
        }
    }
    internal static int DelayFor(int attempt){return Math.Min(6000,500<<Math.Min(4,Math.Max(attempt,0)));}
    long retryUntil;
    int reconnectCount;
    static long Now(){return System.Diagnostics.Stopwatch.GetTimestamp()*1000L/System.Diagnostics.Stopwatch.Frequency;}
    string identity="",priorHost="",priorPort="";
    string DeviceIdentity(string serial){
        try{
            var s=Adb("-s "+serial+" shell getprop ro.serialno").Trim();
            return SafeSerial(s)&&s!="unknown"?s:"";
        }catch(Exception){return "";}
    }
    void RetryAdb(int id){
        if(quit||generation!=id)return;
        if(retryUntil==0){retryUntil=Now()+60000;reconnectCount=0;}
        player=null;running=false;busy=true;detail="";
        status="连接中断，正在重连…";
        int wait=DelayFor(reconnectCount++);
        Task.Delay(wait).ContinueWith(t=>{
            lock(this){
                if(quit||generation!=id)return;
                if(Now()>=retryUntil){Stop();status="重连超时，请重新连接";return;}
                if(!Online&&identity==""){RetryAdb(id);return;}
                busy=false;Cast(true);
            }
        });
    }
    bool resuming;
    long shareDeadline;
    void WaitForStream(int id,string nonce){
        if(id!=generation||quit)return;
        if(shareDeadline==0)shareDeadline=Now()+65000;
        int key=++generation;
        long remaining=shareDeadline-Now();
        if(remaining<=0){Stop();status="共享重连超时";return;}
        recent.Clear();resuming=true;request=nonce;running=false;busy=true;detail="";
        status="等待手机恢复共享…";
        Task.Delay((int)remaining).ContinueWith(t=>{lock(this){
            if(key==generation&&resuming){Stop();status="共享重连超时，请重新连接";}
        }});
    }
}
