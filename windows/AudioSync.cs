using System;

// All timestamps are microseconds. Only compare differences within the same clock domain.
// At 48 kHz, stereo S16, a millisecond contains exactly 192 bytes.
// Android monotonic timestamps and Windows QPC have different origins.
// Map via a short round trip, then refresh using the fastest recent samples.
// A 92 ms submission deadline leaves time for composition on a fast display.
sealed class CaptureClock {
    public const int RenderBudgetUs=92000;
    public const int AudioBudgetUs=86000;
    long offset,best,last;
    public bool Ready {get;private set;}
    public long ErrorUs {get{return Ready?best/2:0;}}
    public bool Set(long shift,long roundTrip,long now){
        if(shift< -1000000000000000L||shift>1000000000000000L||roundTrip<0||roundTrip>500000)return false;
        if(Ready&&roundTrip>best+1500&&
           (now-last<15000000||roundTrip>Math.Max(20000,best*2+5000)))return false;
        if(!Ready||now-last>20000000||Math.Abs(shift-offset)>25000)offset=shift;
        else offset+=Math.Max(-1500,Math.Min(1500,(shift-offset)/3));
        best=Ready&&now-last<15000000?Math.Min(best,roundTrip):roundTrip;
        Ready=true;last=now;return true;
    }
    public long Age(long pts,long now){
        if(!Ready||pts<=0||pts>1000000000000000L)return -1;
        long age=now-pts-offset;
        return age< -50000?-1:Math.Max(0,age);
    }
    public long Remaining(long pts,long now,long arrived){
        long age=Age(pts,now);
        return RenderBudgetUs-Math.Max(Math.Max(0,now-arrived),age<0?0:age+Math.Min(10000,ErrorUs));
    }
    public int AudioRoom(long pts,long now,int deviceUs){
        long age=Age(pts,now);
        return (int)Math.Max(0,AudioBudgetUs-deviceUs-(age<0?0:age+Math.Min(10000,ErrorUs)));
    }
}

sealed class AudioSync {
    long picture,local,previous,lastArrival;
    double target,filtered,reserve,batch;
    int extra,offset,bursts;
    int Padding {get{return extra+Math.Max(0,-offset);}}
    public int Shortened {get;private set;}
    public bool Flush {get;private set;}
    public bool Refill {get;private set;}
    public int TargetMs {get{return (int)Math.Round(target);}}
    public int StartBytes {get{return (TargetMs+3)*192;}}
    public AudioSync(){Reset();}
    // Arrival before scheduling, never the delayed presentation time.
    public void Picture(long videoUs,long localUs){picture=videoUs;local=localUs;}
    public void Configure(int margin,int correction){
        extra=margin==5||margin==10?margin:0;
        offset=Math.Max(-20,Math.Min(20,correction));Reset();
    }
    public void Reset(){
        picture=local=previous=lastArrival=0;filtered=batch=0;target=reserve=9+Padding;
        Flush=Refill=false;Shortened=bursts=0;ResetClock();
    }
    // Source positions of the PCM ranges submitted to SDL, including shortened
    // blocks. The sample at the head of the queue is the playout reference.
    struct Mark {public long Start,Pts;public int Size,Source;}
    readonly Mark[] marks=new Mark[96];
    long written,phase,validUntil,observed;
    int index,count;
    public void Discontinuity(){ResetClock();filtered=0;bursts=0;}
    void ResetClock(){index=count=0;phase=written=observed=validUntil=0;}
    public void Submitted(long pts,long now,int queued,int source,int length,bool playing,int deviceUs){
        if(pts<=0||pts>long.MaxValue/4||length<=0||source<=0){ResetClock();return;}
        long head=written-Math.Max(0,queued);
        marks[index]=new Mark{Start=written,Pts=pts,Size=length,Source=source};
        index=(index+1)%marks.Length;count=Math.Min(marks.Length,count+1);written+=length;
        if(!playing)return;
        for(int n=1;n<=count;n++){
            Mark m=marks[(index+marks.Length-n)%marks.Length];
            if(head<m.Start)continue;
            long first=m.Pts+(head-m.Start)*m.Source*1000/(192L*m.Size);
            long next=now+deviceUs-first;
            // Ignore the small staircase of the device's periodic callback.
            // Re-anchor on startup, an actual break, or a large timestamp change.
            if(observed==0||now>validUntil||Math.Abs(next-phase)>50000)phase=next;
            else phase+=Math.Max(-1200,Math.Min(1200,(next-phase)/9));
            observed=now;validUntil=now+deviceUs+(queued+length)*1000L/192+30000;
            break;
        }
    }
    // Signed wait. Negative means this picture is already late. If the source
    // disables audio, or a timestamp has a different epoch, never block video.
    public bool Due(long pts,long now,out long wait){
        wait=0;
        if(observed==0||now>validUntil||now<observed||pts<=0||pts>long.MaxValue/4)return false;
        long delta=pts+phase+offset*1000L-now;
        if(delta>95000||delta< -1500000)return false;
        wait=delta;return true;
    }
    static int Sample(byte[] data,int byteIndex){
        return (short)(data[byteIndex]|data[byteIndex+1]<<8);
    }
    static void Mix(byte[] data,int at,int first,int second,int weight,int total){
        int value=first+(second-first)*weight/total;
        data[at]=(byte)value;data[at+1]=(byte)(value>>8);
    }
    // Overlap matching is only needed after sustained bursts or device-clock drift.
    // Both channels use the same cut point. No new buffers on the audio thread.
    public int FitPcm(byte[] data,int length,int queuedBytes,int roomUs=100000){
        int depth=queuedBytes/192,frames=length/4;
        // Ordinary bursts pass bit-for-bit. Never discard a whole block to
        // correct small drift. Require sustained pressure before shortening.
        int excess=depth-TargetMs;
        if(depth>0&&depth*1000>roomUs-5000)excess=Math.Max(excess,25+depth-roomUs/1000);
        bursts=excess>=20?Math.Min(6,bursts+1):0;
        if(frames>=400&&bursts>=4){
            const int overlap=80;
            int desired=Math.Min(108,32+(excess-20)*4);
            int at=frames/2-overlap,cut=desired;
            long best=long.MaxValue;
            for(int shift=desired-22;shift<=desired+22;shift++){
                long score=0;
                for(int i=0;i<overlap;i+=4){
                    int b=(at+i)*4;
                    long l=Sample(data,b)-Sample(data,b+shift*4);
                    long r=Sample(data,b+2)-Sample(data,b+2+shift*4);
                    score+=l*l+r*r;
                }
                if(score<best){best=score;cut=shift;}
            }
            for(int i=0;i<overlap;i++){
                int b=(at+i)*4;
                for(int c=b;c<=b+2;c+=2)Mix(data,c,Sample(data,c),Sample(data,c+cut*4),i+1,overlap);
            }
            int end=(at+overlap)*4;
            length-=cut*4;
            Buffer.BlockCopy(data,end+cut*4,data,end,length-end);
            Shortened++;
        }
        return length;
    }
    // Android often delivers several blocks at once. A single burst should never
    // cause a clear; reduce small timing errors by gentle resampling instead.
    public float Ratio(long audioUs,long nowUs,int bytes,bool playing=true,int roomUs=100000,int blockBytes=0){
        if(audioUs<0||audioUs>long.MaxValue/4)audioUs=0;
        bool jump=previous>0&&audioUs>0&&(audioUs<previous-20000||audioUs>previous+150000);
        long gap=lastArrival==0?0:Math.Max(0,nowUs-lastArrival);
        long step=previous>0&&!jump?audioUs-previous:0;
        previous=audioUs;lastArrival=nowUs;
        double queued=Math.Max(0,bytes)/192.0;
        // A corrected device timestamp is not by itself a discontinuity in the PCM bytes.
        if(jump){picture=local=0;filtered=0;}
        Flush=queued>78;
        Refill=Flush||(playing&&bytes<=0&&gap>0);
        // The upstream path has already spent part of the playout
        // budget. Keep a 12 ms margin for the next device callback.
        double ceiling=Math.Max(8,roomUs/1000.0-12);
        // A small steady packet cadence can run with a short queue. A
        // single 20-30 ms mixer period or a batch needs its own reserve.
        double packet=blockBytes/192.0;
        batch=Math.Max(packet,batch-Math.Min(gap,50000)/1000000.0);
        if(!playing&&step>=4000&&gap<step/3)batch=Math.Max(batch,Math.Min(32,queued+step/1000.0));
        double floor=Math.Max(8+Padding,Math.Min(28,batch*.8+5));
        if(!playing&&batch>=16)
            target=Math.Max(target,Math.Min(50,batch+Math.Max(0,extra-2)));
        target=Math.Min(target,ceiling);
        if(Refill){
            ResetClock();bursts=0;
            reserve=Math.Min(58,Math.Max(Math.Max(floor,9+Padding),reserve+9));
            target=Math.Min(reserve,ceiling);filtered=0;return 1;
        }
        if(!playing)return 1;
        // Decay the safety margin by at most 1 ms/second after recovery.
        reserve=Math.Max(floor,reserve-Math.Min(gap,50000)/1000000.0);
        double wanted=reserve;
        if(picture>0&&audioUs>0&&nowUs>=local&&nowUs-local<120000){
            double lead=(audioUs-picture-(nowUs-local))/1000.0;
            if(Math.Abs(lead)<250)wanted=Math.Max(reserve,Math.Min(55,Padding+lead+3));
        }
        target+=.04*(Math.Min(wanted,ceiling)-target);
        filtered+=.04*(queued-target-filtered);
        if(Math.Abs(filtered)<3)return 1;
        return (float)(1+Math.Max(-.004,Math.Min(.004,filtered*.00025)));
    }
}
