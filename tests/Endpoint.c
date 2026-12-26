// Offline only. Exercise the actual stereo path with deterministic non-musical
// samples. No audio is sent to the machine's sound output by this program.
#include "AudioDevice.c"
#include <assert.h>
#include "AudioRace.h"
#include <stdio.h>

int main(void) {
    // Two ordered channels, every possible interleaving of eight
    // packets, including a stopped mirror and a deliberately skipped copy.
    unsigned patterns=0;
    for(unsigned order=0;order<65536;order++){
        int main=0,copy=0,last=0,played=0;
        for(int i=0;i<16 && main<8;i++) {
            int mirror=(order>>i)&1;
            int next=mirror?++copy:++main;
            if(next>8 || (mirror && (next==3 || next==7)))continue;
            if(mc_will_play(last,next,mirror,next-1)) {
                assert(next==last+1);
                last=next;
                played++;
            }
        }
        if(main==8){assert(played==8);patterns++;}
    }
    assert(patterns>30000 && !mc_will_play(2,2,0,0) && !mc_will_play(2,4,1,3));
    puts("PASS ordered stereo merge across late, missing, reordered and duplicate copies");
    LARGE_INTEGER hz; QueryPerformanceFrequency(&hz); dev.hz=hz.QuadPart;
    // Model the observed sequence of three delayed callbacks. The driver
    // timestamp itself can predate GetPosition by several milliseconds.
    // A re-anchor must never add a permanent 10 ms period to future writes.
    dev.period_us=10000;
    struct endpoint sink={.frames=480,.lead=20000,.reference=20000};
    int64_t qpc=1000000,cursor=48000;
    sink.written=cursor+960;
    for(unsigned i=0;i<96;i++) {
        if(i==10 || i==24 || i==40) {
            qpc+=10000;
            // The endpoint counter did not move while the callback stalled.
            sink.written+=480;
        }
        int64_t when=resolve_sample(&sink,qpc,cursor-144,qpc-3000,0);
        assert(llabs(when-qpc-20000)<=21);
        assert(sink.written==cursor+960);
        sink.written+=480; cursor+=480; qpc+=10000;
    }
    assert(dev.state.overruns==3 && sink.lead==20000);
    qpc-=2500;cursor-=120;
    assert(resolve_sample(&sink,qpc,cursor,qpc,120)==qpc+22500);
    sink.written+=360;cursor+=480;qpc+=10000;
    assert(resolve_sample(&sink,qpc,cursor,qpc,0)==qpc+20000);
    assert(resolve_sample(&sink,qpc+90000,-1,qpc+90000,0)==qpc+110000);
    assert(dev.state.overruns==3);
    dev.period_us=0;dev.state.overruns=0;
    puts("PASS 3 device overruns, delayed QPC, partial padding and clock outage recover without accumulating latency");
    AVChannelLayout layout=AV_CHANNEL_LAYOUT_STEREO;
    assert(!swr_alloc_set_opts2(&dev.swr,&layout,AV_SAMPLE_FMT_FLT,48000,&layout,AV_SAMPLE_FMT_S16,48000,0,NULL));
    assert(!swr_init(dev.swr));
    atomic_store(&dev.alive,1);
    dev.pushed=CreateEventW(NULL,FALSE,FALSE,NULL);
    int16_t stereo[2*1024];
    float out[2*480];
    assert(!mixer_guard(1024,-1));
    dev.tier=5;
    assert(!mixer_guard(240,-1) && !mixer_guard(480,-1) && mixer_guard(1024,-1)==30333);
    dev.period_us=10000;
    assert(mixer_guard(1024,22000)==22433 && mixer_guard(1024,30000)==15766);
    assert(mixer_guard(1024,75000)==11767 && !mixer_guard(240,15000));
    assert(short_credit(240)==3500 && !short_credit(480));
    dev.state.missing=1;assert(!short_credit(240));dev.state.missing=0;
    dev.start=1005000;
    assert(start_prefix(480,1000000)==240 && start_prefix(120,1000000)==120);
    assert(!start_prefix(480,1006000));
    dev.packet_align=240;
    dev.start=1004650;assert(start_prefix(480,1000000)==240);
    dev.start=1009650;assert(start_prefix(480,1000000)==480);
    dev.start=1002000;assert(start_prefix(480,1000000)==96);
    dev.packet_align=0;
    dev.start=0;
    dev.state.exclusive=1;
    assert(!short_credit(240));
    assert(mixer_guard(1024,30000)==30333);
    dev.state.exclusive=0;
    dev.period_us=0;
    puts("PASS reclaim only available callback time and bounded mixer age, no exclusive or short-period credit");
    dev.primed=1;dev.period_us=10000;
    int64_t sim=1000000;
    for(int i=0;i<155;i++){
        observe_mixer(1024,23333+(i%4)*500,sim);
        if(i<140)assert(!dev.stable_reserve);
        dev.last_input=sim;sim+=21333;
    }
    assert(mixer_guard(1024,23333)==10000);
    observe_mixer(1024,44333,sim+21000);
    assert(!dev.stable_reserve && mixer_guard(1024,23333)==22433);
    for(int i=0;i<310;i++){
        int64_t tick=sim+i*21333+(i%37==6?21000:0);
        observe_mixer(1024,i%37==6?44333:23333,tick);
        dev.last_input=tick;
        assert(!dev.stable_reserve);
    }
    sim+=7000000;
    dev.state.missing=9;
    for(int i=0;i<400;i++){
        observe_mixer(1024,23333,sim);
        dev.last_input=sim;sim+=21333;
        if(i<374)assert(!dev.stable_reserve);
    }
    assert(dev.state.missing==9 && dev.stable_reserve==10000);
    dev.state.missing=dev.prior_missing=dev.stable_reserve=dev.recovery_until=0;
    dev.last_input=dev.primed=dev.period_us=dev.regular_since=0;
    puts("PASS stable mixer adapts only after 3 s, delayed pairs keep full protection");
    dev.tier=10;
    assert(mixer_guard(1024,-1)==55666 && mixer_guard(4800,-1)==56000);
    dev.tier=0;
    puts("PASS extra mixer period only for large balanced/stable batches");
    int16_t packed[960];
    for(int i=-32768;i<=32767;i+=960) {
        for(int k=0;k<960;k++)out[k]=(float)(int16_t)(i+k)/32768.0f;
        to_pcm16(packed,out,480);
        for(int k=0;k<960;k++)assert(packed[k]==(int16_t)(i+k));
    }
    puts("PASS all 65536 signed PCM16 sample values through direct endpoint packing");
    int64_t first=now_us(),slot=first;
    unsigned supplied=0, consumed=0;
    // Android's 1024-frame periods straddle the 480-frame Windows callbacks.
    dev.primed=1;
    for(unsigned block=0;block<64;block++) {
        if(depth()<480) {
            for(int j=0;j<1024;j++){
                stereo[2*j]=(int16_t)((supplied+j)*503);
                stereo[2*j+1]=(int16_t)((supplied+j)*617+70);
            }
            assert(mc_pcm_push(stereo,1024,first+supplied*1000/48,-1));
            supplied+=1024;
        }
        assert(pull(out,480,slot,slot)==480);
        for(unsigned j=0;j<480;j++){
            assert(out[2*j]*32768==(int16_t)((consumed+j)*503));
            assert(out[2*j+1]*32768==(int16_t)((consumed+j)*617+70));
        }
        slot+=10000;consumed+=480;
    }
    assert(!dev.resampling);
    assert(depth()==0 && dev.state.missing==0 && dev.state.corrections==0 && dev.state.dropped==0);
    assert(llabs(dev.state.phase)<=2);
    puts("PASS 30720 original stereo sample frames, exact S16 to float, period crossing and clock mapping");
    assert(pull(out,480,slot,slot)==480);
    assert(dev.state.missing==480 && dev.state.gaps==1);
    assert(mc_pcm_push(stereo,1024,slot+10000,-1));
    assert(pull(out,480,slot+10000,slot+10000)==480 && dev.state.recoveries==1);
    for(int j=96;j<480;j++) {
        assert(out[2*j]*32768==stereo[2*j]);
        assert(out[2*j+1]*32768==stereo[2*j+1]);
    }
    for(int k=0;k<12;k++)assert(mc_pcm_push(stereo,1024,slot+32000+k*21333,-1));
    assert(depth()==CAP && dev.state.dropped>0);
    assert(!mc_pcm_push(stereo,-1,0,0));
    dev.mapped=1;dev.shift=0;
    int lost=dev.state.dropped;
    int64_t deadline=dev.ring[dev.tail&(CAP-1)].pts+89750;
    assert(pull(out,480,deadline,deadline)==480 && dev.state.dropped==lost);
    deadline=dev.ring[dev.tail&(CAP-1)].pts+91500;
    assert(pull(out,480,deadline,deadline)==480 && dev.state.dropped>lost);
    assert(dev.state.delay<=86000 && dev.state.delay>85950);
    for(int i=1;i<=64;i++) {
        mc_pcm_picture(i*16667,i%4==0?-18000:8000);
        mc_pcm_picture(i*16667,-9000);
    }
    assert(!dev.video_reserve);
    for(int i=65;i<=240;i++)mc_pcm_picture(i*16667,-6500);
    assert(dev.video_reserve==16000);
    for(int i=241;i<=544;i++)mc_pcm_picture(i*16667,8000);
    assert(!dev.video_reserve);
    puts("PASS video feedback ignores isolated spikes and repeated frames, bounded recovery");
    mc_pcm_close();

    // Synthetic 3 ms callbacks and 5 ms packets. Every 37th delivery
    // stalls for 7 ms. Feed the full real pull/pack path, no sound output.
    dev.hz=hz.QuadPart;
    assert(!swr_alloc_set_opts2(&dev.swr,&layout,AV_SAMPLE_FMT_FLT,48000,&layout,AV_SAMPLE_FMT_S16,48000,0,NULL));
    assert(!swr_init(dev.swr));
    atomic_store(&dev.alive,1);
    dev.pushed=CreateEventW(NULL,FALSE,FALSE,NULL);
    dev.primed=dev.state.exclusive=1;
    dev.pipeline=dev.period_us=3000;
    dev.primed=0;
    assert(callback_quantum(1024)==16 && callback_quantum(144)==0);
    dev.phase_quantum=callback_quantum(1024);
    for(unsigned n=1;n<=144;n++){
        dev.start=1000000+(n*1000/48);
        unsigned launch=start_prefix(144,1000000);
        assert(launch>=n && launch<=n+15 && !(launch%16));
        for(unsigned period=0;period<9;period++)
            assert((launch+1024*period)%144<=128);
    }
    dev.start=dev.phase_quantum=0;
    dev.primed=1;
    puts("PASS exclusive start alignment for all 144 phases and nine mixer positions");
    dev.configured=dev.margin=8250;
    unsigned batch=0;
    first=now_us();consumed=0;
    for(int block=0;block<2000;block++){
        int64_t event=first+14000+block*3000;
        while(batch<1200 && first+(batch+1)*5000+(batch%37==6?7000:0)<=event+2100){
            for(unsigned j=0;j<480;j++)stereo[j]=(int16_t)((batch*480+j)*31337u+13);
            assert(mc_pcm_push(stereo,240,first+batch*5000,-1));
            batch++;
        }
        assert(pull(out,144,event+3000,event)==144);
        to_pcm16(packed,out,144);
        for(int j=0;j<288;j++)assert(packed[j]==(int16_t)(consumed++*31337u+13));
    }
    assert(depth()==0 && !dev.state.missing && !dev.state.gaps && !dev.state.dropped);
    assert(dev.state.phase==17000);
    puts("PASS 288000 stereo frames after periodic 7 ms stalls with 3 ms device callbacks");
    // A full 1024-frame first sample age plus 2.25 ms transit and a
    // periodic 7 ms late packet. 3 ms output, 0.9 ms release safety.
    // This is an offline deadline model, not a physical latency reading.
    first=now_us();consumed=batch=0;
    for(int block=0;block<2048;block++){
        int64_t event=first+31600+block*3000;
        while(batch<288 && first+(batch+1)*1024000LL/48+2250+
                (batch%37==6?7000:0)<=event+2100){
            for(unsigned j=0;j<2048;j++)stereo[j]=(int16_t)((batch*2048+j)*27391u+35);
            assert(mc_pcm_push(stereo,1024,first+batch*1024000LL/48,-1));
            batch++;
        }
        assert(pull(out,144,event+3000,event)==144);
        to_pcm16(packed,out,144);
        for(int j=0;j<288;j++)assert(packed[j]==(int16_t)(consumed++*27391u+35));
    }
    assert(batch==288 && !depth() && !dev.state.missing && !dev.state.dropped);
    assert(llabs(dev.state.phase-34600)<=1);
    puts("PASS model: 294912 exact stereo frames, 1024-frame input, 34.6 ms slots with 7 ms stalls");
    mc_pcm_close();
    puts("PASS bounded ring and exact return after 2 ms crossfade");

    // 1024-frame mixer against 480-frame shared callbacks. Every seventh
    // packet is ready 8.5 ms into the first callback that needs it. Verify
    // the new deadline can use that PCM without moving a single device slot.
    dev.hz=hz.QuadPart;
    assert(!swr_alloc_set_opts2(&dev.swr,&layout,AV_SAMPLE_FMT_FLT,48000,&layout,AV_SAMPLE_FMT_S16,48000,0,NULL));
    assert(!swr_init(dev.swr));
    atomic_store(&dev.alive,1);
    dev.pushed=CreateEventW(NULL,FALSE,FALSE,NULL);
    dev.tier=5;
    dev.pipeline=dev.observed_lead=20000;
    dev.period_us=10000;
    assert(write_safety()==2000);
    dev.primed=1;
    dev.observed_lead=18500;
    assert(write_safety()==2000);
    dev.observed_lead=20000;
    assert(write_safety()==900);
    first=now_us();batch=consumed=0;
    unsigned late=0;
    for(int block=0;block<640;block++){
        int64_t event=first+45000+block*10000;
        while(batch<300) {
            int64_t arrival=first+(batch+1)*1024000LL/48+2000;
            if(batch%7==3)arrival=first+45000+(batch*1024/480)*10000+8500;
            if(arrival>event+dev.period_us-write_safety())break;
            if(arrival>event+8000 && depth()<480)++late;
            for(unsigned j=0;j<2048;j++)stereo[j]=(int16_t)((batch*2048+j)*4919u+17);
            assert(mc_pcm_push(stereo,1024,first+batch*1024000LL/48,-1));
            batch++;
        }
        assert(pull(out,480,event+20000,event)==480);
        for(int j=0;j<960;j++)assert(out[j]*32768==(int16_t)(consumed++*4919u+17));
    }
    assert(late==43 && !depth() && !dev.state.missing && !dev.state.gaps && !dev.state.dropped);
    assert(llabs(dev.state.phase-65000)<=2);
    int64_t timing[5];mc_pcm_timing(timing);
    assert(timing[2]==20000 && llabs(timing[4])<=1);
    mc_pcm_close();
    puts("PASS 307200 exact stereo frames, 43 late mixer packets, unchanged 65 ms presentation slots");

    // A correction leaves delayed samples in the FIR. Disabling the
    // correction must not switch the next packet back to direct writes.
    dev.hz=hz.QuadPart;
    assert(!swr_alloc_set_opts2(&dev.swr,&layout,AV_SAMPLE_FMT_FLT,48000,&layout,AV_SAMPLE_FMT_S16,48000,0,NULL));
    assert(!swr_init(dev.swr));
    atomic_store(&dev.alive,1);dev.pushed=CreateEventW(NULL,FALSE,FALSE,NULL);
    dev.primed=1;
    dev.state.observed=now_us();dev.last_tune=dev.state.observed-700000;
    dev.state.phase=8000;dev.wanted=5000;
    assert(mc_pcm_push(stereo,240,dev.state.observed,-1));
    assert(dev.resampling && dev.correction && depth()==240);
    dev.wanted=0;dev.last_tune=now_us()-600000;
    assert(mc_pcm_push(stereo,240,dev.state.observed+5000,-1));
    assert(!dev.correction && dev.resampling && swr_get_delay(dev.swr,48000)>0);
    assert(mc_pcm_push(stereo,240,dev.state.observed+10000,-1));
    assert(dev.resampling && depth()+swr_get_delay(dev.swr,48000)>=719);
    mc_pcm_close();
    puts("PASS direct PCM enters drift correction once and retains the filter tail");
    return 0;
}
