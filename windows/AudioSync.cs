using System;

// All timestamps are microseconds. Only compare differences within the same clock domain.
sealed class AudioSync {
    long picture,local,previous;
    double target=8,filtered;
    public bool Flush {get;private set;}
    public int TargetMs {get{return (int)Math.Round(target);}}
    public void Picture(long videoUs,long localUs){picture=videoUs;local=localUs;}
    public void Reset(){picture=local=previous=0;filtered=0;target=8;Flush=false;}
    // The audio timestamp is the first sample of the next block. Queued PCM precedes it.
    public float Ratio(long audioUs,long nowUs,int bytes){
        bool jump=previous!=0&&(audioUs<previous-20000||audioUs>previous+100000);
        previous=audioUs;
        double queued=Math.Max(0,bytes)/192.0;
        Flush=jump||queued>50;
        if(Flush){filtered=0;target=8;return 1;}
        double wanted=8;
        if(picture>0&&audioUs>0&&nowUs>=local&&nowUs-local<120000){
            double lead=(audioUs-picture-(nowUs-local))/1000.0;
            if(Math.Abs(lead)<150)wanted=Math.Max(5,Math.Min(28,lead));
        }
        target+=.05*(wanted-target);
        filtered+=.08*(queued-target-filtered);
        if(Math.Abs(filtered)<2.5)return 1;
        return (float)(1+Math.Max(-.006,Math.Min(.006,filtered*.0005)));
    }
}
