using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

// Opt in with MC_TEST_ENGINE=1. Never use kill-server or a real device serial.
partial class Receiver {
    internal int ProbePort(){
        var command=Info("scrcpy","--version");
        int port=int.Parse(command.EnvironmentVariables["ANDROID_ADB_SERVER_PORT"]);
        if(command.EnvironmentVariables["ADB_SERVER_SOCKET"]!="tcp:127.0.0.1:"+port)
            throw new Exception("Player endpoint differs from controller");
        return port;
    }
    internal Process StartWatcher(){
        var command=Info("adb","track-devices");
        command.RedirectStandardOutput=true;
        var child=new Process{StartInfo=command};processes.Start(child);return child;
    }
    internal bool CheckServer(){return Adb("server-status").Contains("version:");}
}
partial class Test {
    static bool Listening(int port){
        return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(e=>e.Port==port&&IPAddress.IsLoopback(e.Address));
    }
    // A separate process leaves without running Receiver.Dispose. Windows
    // must still reclaim the job and the foreground server.
    static void ExitWithoutCleanup(string path){
        var receiver=new Receiver(Path.Combine(path,"crash-state"),Path.Combine(path,"engine"));
        int port=receiver.ProbePort();
        Console.WriteLine(port);Console.Out.Flush();
        Environment.Exit(0);
    }
    static void LifetimeTests(string parent,string engine){
        string install=Path.GetFullPath(Path.Combine(parent,"portable"));
        string work=Path.Combine(install,"engine");
        Directory.CreateDirectory(work);
        foreach(string file in new[]{"adb.exe","AdbWinApi.dll","AdbWinUsbApi.dll"})
            File.Copy(Path.Combine(engine,file),Path.Combine(work,file));
        string old=Environment.GetEnvironmentVariable("ADB_SERVER_SOCKET");
        using(var other=new Receiver(Path.Combine(parent,"other-instance"),engine)){
            int unrelated=other.ProbePort();
            Assert(other.CheckServer()&&Listening(unrelated),"independent local ADB fixture is ready");
            int owned;
            Process watcher=null;
            using(var r=new Receiver(Path.Combine(parent,"tray-state"),work))
            using(var reopen=new EventWaitHandle(false,EventResetMode.AutoReset))
            using(var app=new App(r)){
                owned=r.ProbePort();
                Assert(owned!=5037&&owned!=unrelated&&r.CheckServer()&&Listening(owned),"private foreground ADB accepts clients");
                watcher=r.StartWatcher();
                app.StartPosition=FormStartPosition.Manual;app.Location=new Point(-10000,-10000);
                app.EnableTray(reopen);app.Show();Application.DoEvents();
                app.Close();Application.DoEvents();
                Assert(!app.Visible&&!watcher.HasExited&&r.CheckServer()&&r.ProbePort()==owned,"closing to tray keeps the original server alive");
                app.ExitFromTray();Application.DoEvents();
                Assert(app.IsDisposed,"tray exit closes app with real ADB client");
            }
            using(watcher)Assert(watcher.WaitForExit(500)&&!Listening(owned),"receiver exit releases server and long-running client");
            Assert(other.ProbePort()==unrelated&&other.CheckServer()&&Listening(unrelated),"other ADB server stays available");
            Assert(Environment.GetEnvironmentVariable("ADB_SERVER_SOCKET")==old,"process environment stays untouched");
            using(var again=new Receiver(Path.Combine(parent,"tray-state"),work)){
                Assert(again.CheckServer(),"immediate restart with a new private ADB");
            }
            var info=new ProcessStartInfo(Application.ExecutablePath,"--engine-exit \""+install+"\""){
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true};
            using(var abrupt=Process.Start(info)){
                if(!abrupt.WaitForExit(12000)){abrupt.Kill();throw new Exception("test host exit timed out");}
                int port;
                Assert(abrupt.ExitCode==0&&int.TryParse(abrupt.StandardOutput.ReadLine(),out port)&&
                       port!=unrelated&&Until(()=>!Listening(port))&&Listening(unrelated),
                       "Windows closes the private server when the host exits without Dispose");
            }
            using(var exclusive=File.Open(Path.Combine(work,"adb.exe"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Assert(exclusive.Length>0,"bundled adb.exe releases its image and file handles");
            string moved=install+"-moved";
            Directory.Move(install,moved);
            Directory.Move(moved,install);
            Assert(Directory.Exists(install),"portable test folder moves after full exit");
        }
    }
}
