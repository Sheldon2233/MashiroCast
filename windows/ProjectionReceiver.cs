using System;
using System.IO;
using System.Diagnostics;
using System.Net.Sockets;
using System.Net.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

partial class Receiver {
    public string detail="";
    string request="",activeSettings;
    TcpClient media;
    StreamWriter mediaResponse;
    public bool allowAdb;
    void AskForScreen(){
        detail="";activeSettings=sessionSettings.Share;resuming=false;shareDeadline=0;
        busy=true;setup=false;
        int id=++generation;
        request=Guid.NewGuid().ToString("N");
        status="请在手机上确认屏幕共享";
        Task.Delay(90000).ContinueWith(t=>{lock(this){
            if(generation==id&&request!=""){Stop();status="共享确认已超时";}
        }});
    }
    static void ReadFull(Stream stream,byte[] data,int len,int offset=0){
        len+=offset;
        while(offset<len){
            int n=stream.Read(data,offset,len-offset);
            if(n<=0)throw new EndOfStreamException();
            offset+=n;
        }
    }
    void ReceiveDisplay(string line,string host,TcpClient socket,SslStream ssl,StreamWriter response){
        string[] a=line.Split('\t');
        int id;
        string profile;
        lock(this){
            if(a.Length!=4||a[2]!="DISPLAY"||Hash(Encoding.ASCII.GetBytes(a[0]))!=trusted)return;
            if(media!=null){response.WriteLine("WAIT");return;}
            if(request==""||request!=a[3]){response.WriteLine("STOP");return;}
            if(host!=ip){ip=host;Save();}
            mediaResponse=response;
            id=generation;request="";profile=activeSettings;media=socket;
            status="正在等待手机画面…";socket.ReceiveTimeout=16000;
        }
        string size="",decoder="",encoder="";int shown=0;
        bool rendered=false,unsupported=false,pressure=false;
        string error="";bool lost=false,explicitStop=false;
        try{
            response.WriteLine("STREAM\t"+profile);
            string[] v=profile.Split(',');
            var start=Info("viewer",v[6]+" "+v[7]);start.RedirectStandardInput=true;start.RedirectStandardOutput=true;
            using(var gpu=localTest?null:new GpuPreference(start.FileName))
            using(var p=new Process{StartInfo=start,EnableRaisingEvents=true}){
                p.Exited+=(s,e)=>{try{if(!lost)response.WriteLine("STOP");}catch{}finally{socket.Close();}};
                p.OutputDataReceived+=(s,e)=>{
                    if(e.Data==null)return;
                    lock(this){
                        if(id!=generation)return;
                        if(e.Data.StartsWith("PRESENT ")){
                            var stats=e.Data.Split(' ');
                            if(stats.Length==3){int.TryParse(stats[1],out shown);decoder=stats[2];if(rendered)Sample(shown);}
                        }
                        if(e.Data.StartsWith("SIZE ")){size=e.Data.Substring(5);rendered=true;resuming=false;shareDeadline=0;running=true;busy=false;status="正在投屏";}
                    }
                };
                lock(this){if(generation!=id)return;player=p;p.Start();}
                var errors=p.StandardError.ReadToEndAsync();p.BeginOutputReadLine();
                try{
                    var head=new byte[5];var data=new byte[65536];
                    var input=p.StandardInput.BaseStream;
                    int started=Environment.TickCount;
                    while(!quit){
                        ReadFull(ssl,head,5);
                        lock(this)if(!rendered&&Environment.TickCount-started>15000)break;
                        int len=head[1]<<24|head[2]<<16|head[3]<<8|head[4];
                        if(head[0]==8){explicitStop=true;break;}
                        if(head[0]==7){pressure=true;break;}
                        if(head[0]==6){unsupported=true;break;}
                        if(head[0]<1||(head[0]>5&&head[0]!=9&&head[0]!=10)||len<1||len>16777216)break;
                        if((head[0]==9||head[0]==10)&&len<=8)break;
                        if(len+5>data.Length)data=new byte[len+5];
                        bool stats=head[0]==5;
                        if(!stats)Buffer.BlockCopy(head,0,data,0,5);
                        ReadFull(ssl,data,len,stats?0:5);
                        if(head[0]==1&&len>=2){
                            if(data[5]<1||data[5]>3){unsupported=true;break;}
                            encoder=(len>=4&&data[8]==3?"四路 ":len>=4&&data[8]!=0?"双路 ":"")+(data[5]==1?"H.264":data[5]==2?"H.265":"AV1")+(data[6]==1?" 硬编":" 软编")+(len>=3&&data[7]<int.Parse(v[1])?"（已回退 "+data[7]+"）":"");
                        }
                        if(head[0]==5){
                            if(len>64)break;
                            response.WriteLine("PING");
                            var m=Regex.Match(Encoding.ASCII.GetString(data,0,len),@"^(\d{1,5}) (\d{1,8}) (-?\d{1,3}) ([01]) (\d{1,4})$");
                            if(m.Success)lock(this){
                                if(id!=generation)return;
                                string radio=m.Groups[3].Value=="0"?"链路反馈":m.Groups[3].Value+" dBm";
                                if(rendered)detail=size+" · "+encoder+" · "+decoder+" · 编码 "+m.Groups[5].Value+" / 播放 "+shown+" FPS"+Recent();
                                if(rendered)status=radio+" · "+(m.Groups[4].Value=="1"?"限速":"目标 "+(int.Parse(m.Groups[1].Value)/10.0).ToString("0.#"))+" · 实发 "+(int.Parse(m.Groups[2].Value)/10.0).ToString("0.#")+" Mbps";
                            }
                            continue;
                        }
                        input.Write(data,0,len+5);
                    }
                }catch(IOException){
                    lost=!p.HasExited&&!explicitStop&&!pressure&&!unsupported;
                    throw;
                }finally{
                    try{p.StandardInput.Close();}catch{}
                    if(!p.WaitForExit(1000))p.Kill();
                    if(errors.Wait(500))error=errors.Result;
                }
            }
        }catch(Exception e){Debug.WriteLine(e.Message);}
        finally{
            lock(this){
                if(id==generation){
                    mediaResponse=null;media=null;player=null;busy=running=false;resuming=false;
                    status=pressure?"手机温度或内存压力过高，已停止投屏":unsupported?
                        (profile.Split(',')[5]=="1"?"当前设置无可用硬编，请降低档位或关闭「仅用硬编」":"此尺寸无法编码，请尝试其他档位"):
                        rendered?"共享已结束":"未收到画面，请尝试 H.264 或重新授权";
                    if(lost)WaitForStream(id,a[3]);
                    if(error!="")File.WriteAllText(Path.Combine(dir,"viewer-error.log"),error);
                }
            }
        }
    }
}
