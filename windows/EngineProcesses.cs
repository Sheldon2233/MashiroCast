using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Each receiver owns a private ADB instance and a Windows job. The UI process
// stays outside the job. Its last, non-inheritable handle is also the crash guard.
internal sealed class EngineProcesses : IDisposable {
    const uint KillOnClose=0x2000;
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {
        public long ProcessTime,JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet,MaxWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint Priority,Scheduling;
        public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
        public UIntPtr ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Accounting {
        public long User,Kernel,PeriodUser,PeriodKernel;
        public uint PageFaults,Total,Active,Terminated;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits data,int size);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool TerminateJobObject(SafeFileHandle job,uint exit);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Accounting data,int size,IntPtr returned);

    readonly object gate=new object();
    SafeFileHandle job;
    Process server;
    int port;
    volatile bool closing;
    void CheckOpen(){
        if(closing)throw new ObjectDisposedException("MashiroCast");
    }
    void EnsureJob(){
        if(job!=null)return;
        var handle=CreateJobObject(IntPtr.Zero,null);
        var limits=new Limits{Flags=KillOnClose};
        if(handle.IsInvalid||!SetInformationJobObject(handle,9,ref limits,Marshal.SizeOf(typeof(Limits)))){
            int error=Marshal.GetLastWin32Error();
            handle.Dispose();throw new Win32Exception(error);
        }
        job=handle;
    }
    void Launch(Process child){
        CheckOpen();EnsureJob();
        if(!child.Start())throw new IOException("无法启动投屏组件");
        try{
            if(!AssignProcessToJobObject(job,child.Handle)){
                int error=Marshal.GetLastWin32Error();
                if(!child.HasExited)throw new Win32Exception(error);
            }
        }catch{
            try{if(!child.HasExited)child.Kill();}catch{}
            throw;
        }
    }
    internal void Start(Process child,bool adb=true){
        lock(gate){
            CheckOpen();
            // Avoid accidentally launching a replacement daemon from a stale command.
            if(adb&&
                (server==null||server.HasExited||child.StartInfo.EnvironmentVariables["ADB_SERVER_SOCKET"]!=Endpoint))
                throw new IOException("ADB 服务已重启，请重试");
            Launch(child);
        }
    }
    string Endpoint {get{return "tcp:127.0.0.1:"+port.ToString(CultureInfo.InvariantCulture);}}
    static int FreePort(){
        var listener=new TcpListener(IPAddress.Loopback,0);
        try{listener.Start(1);return ((IPEndPoint)listener.LocalEndpoint).Port;}
        finally{listener.Stop();}
    }
    static bool Ready(int number){
        // A raw version query never auto-starts a daemon when the socket is absent.
        try{
            using(var socket=new TcpClient(AddressFamily.InterNetwork)){
                var connect=socket.BeginConnect(IPAddress.Loopback,number,null,null);
                using(var done=connect.AsyncWaitHandle)if(!done.WaitOne(80))return false;
                socket.EndConnect(connect);
                socket.ReceiveTimeout=socket.SendTimeout=200;
                var stream=socket.GetStream();
                byte[] query=System.Text.Encoding.ASCII.GetBytes("000chost:version");
                stream.Write(query,0,query.Length);
                byte[] result=new byte[12];
                for(int n=0;n<result.Length;){
                    int len=stream.Read(result,n,result.Length-n);
                    if(len==0)return false;
                    n+=len;
                }
                return System.Text.Encoding.ASCII.GetString(result,0,8)=="OKAY0004";
            }
        }catch(SocketException){return false;}catch(IOException){return false;}
    }
    internal void Configure(ProcessStartInfo command,bool stopping){
        lock(gate){
            CheckOpen();
            if(server==null||server.HasExited){
                if(stopping)throw new ObjectDisposedException("ADB");
                if(server!=null){server.Dispose();server=null;}
                // Never contact the user's default server and never issue a global
                // kill-server. Only the foreground process we started is owned.
                for(int attempt=0;attempt<3;attempt++){
                    port=FreePort();
                    var info=new ProcessStartInfo(Path.Combine(command.WorkingDirectory,"adb.exe"),
                        "-L tcp:"+port.ToString(CultureInfo.InvariantCulture)+" server nodaemon"){
                        WorkingDirectory=command.WorkingDirectory,UseShellExecute=false,CreateNoWindow=true
                    };
                    info.EnvironmentVariables.Remove("ADB_SERVER_SOCKET");
                    info.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_ADDRESS");
                    info.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_PORT");
                    var candidate=new Process{StartInfo=info};
                    try{
                        Launch(candidate);
                        var watch=Stopwatch.StartNew();
                        while(!closing&&!candidate.HasExited&&watch.ElapsedMilliseconds<2800){
                            if(Ready(port)&&!candidate.HasExited){server=candidate;break;}
                            if(candidate.WaitForExit(20))break;
                        }
                        if(server!=null)break;
                    }finally{
                        if(server!=candidate){
                            try{if(!candidate.HasExited){candidate.Kill();candidate.WaitForExit(200);}}catch{}
                            candidate.Dispose();
                        }
                    }
                    CheckOpen();
                }
                if(server==null)throw new IOException("无法启动本机 ADB 服务");
            }
            command.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_ADDRESS");
            command.EnvironmentVariables["ANDROID_ADB_SERVER_PORT"]=port.ToString(CultureInfo.InvariantCulture);
            command.EnvironmentVariables["ADB_SERVER_SOCKET"]=Endpoint;
        }
    }
    public void Dispose(){
        closing=true;
        lock(gate){
            if(job==null)return;
            try{
                // Stop any outstanding QR invitation, player and grandchildren.
                // Wait for file mappings to be released before returning from Exit.
                if(TerminateJobObject(job,0)){
                    Accounting state;
                    var timeout=Stopwatch.StartNew();
                    while(timeout.ElapsedMilliseconds<1200&&
                        QueryInformationJobObject(job,1,out state,Marshal.SizeOf(typeof(Accounting)),IntPtr.Zero)&&state.Active>0)
                        Thread.Sleep(10);
                }
            }finally{
                job.Dispose();job=null;
                if(server!=null){server.WaitForExit(350);server.Dispose();server=null;}
            }
        }
    }
}
