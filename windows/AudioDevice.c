// WASAPI shared-mode renderer. Audio callbacks do not call into Java, SDL,
// the GPU or a managed runtime. The legacy SDL path handles unsupported sinks.
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#define MC_AUDIO_BUILD
#include <windows.h>
#include <initguid.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <avrt.h>
#include <math.h>
#include <endpointvolume.h>
#include <audiopolicy.h>
#include <dwmapi.h>
#include <stdatomic.h>
#include <libswresample/swresample.h>
#include <libavutil/channel_layout.h>
#include "AudioDevice.h"
#include "Continuity.h"

#define CAP 8192u
#define MAX_BLOCK 4800
#define MAX_PERIOD 1024
#define SMALLER(a,b) ((a)<(b)?(a):(b))
#define LARGER(a,b) ((a)>(b)?(a):(b))

// The producer owns swr and converted. The render thread owns the WASAPI
// interfaces and continuity. Only short PCM copies and snapshots share a lock.
static struct {
    HANDLE stop, ready, pushed, thread;
    int64_t hz, shift, last_drop, start, margin, configured, last_input, last_tune;
    int64_t period_us, pipeline, wanted;
    int64_t slack_low, slack_high, window, protect_until;
    int64_t cpu_at;
    uint64_t idle,total;
    int busy, tier, peak_input;
    unsigned packet_align, phase_quantum;
    int mixer_frames;
    int64_t regular_since, regular_floor, regular_peak, prior_spread;
    int64_t stable_reserve, recovery_until;
    int prior_missing, prior_dropped, prior_overruns;
    int64_t source_age, observed_lead, last_end;
    int64_t last_jump, peak_age, peak_lead;
    int64_t video_pts, video_at, video_reserve;
    unsigned video_count, video_late, video_early;
    int correction, resampling;
    uint32_t head, tail;
    SRWLOCK lock;
    atomic_int alive;
    int mapped, primed;
    SwrContext *swr;
    float converted[MAX_BLOCK+256][2];
    struct sample {float l, r; int64_t pts;} ring[CAP];
    struct mc_clock_reading state;
    struct mc_continuity bridge;
} dev;

MC_AUDIO_API void *mc_pcm_worker(void) {
    DWORD index=0;
    HANDLE h=AvSetMmThreadCharacteristicsW(L"Audio",&index);
    if(h)AvSetMmThreadPriority(h,AVRT_PRIORITY_HIGH);
    return h;
}
MC_AUDIO_API void mc_pcm_done(void *handle) {
    if(handle)AvRevertMmThreadCharacteristics(handle);
}
static int64_t now_us(void) {
    LARGE_INTEGER t;
    QueryPerformanceCounter(&t);
    return t.QuadPart/dev.hz*1000000 + (t.QuadPart%dev.hz)*1000000/dev.hz;
}
// No process enumeration. Use the OS idle counter over a short window,
// before the first packet arrives, to protect the very first sound burst.
static uint64_t ticks(FILETIME t) { return ((uint64_t)t.dwHighDateTime<<32)|t.dwLowDateTime; }
static void load_sample(int64_t now) {
    FILETIME idle,kernel,user;
    if(!GetSystemTimes(&idle,&kernel,&user))return;
    uint64_t all=ticks(kernel)+ticks(user),rest=ticks(idle);
    if(dev.cpu_at && all>dev.total && rest>=dev.idle && now-dev.cpu_at>=15000)
        dev.busy=(rest-dev.idle)*100<(all-dev.total)*64;
    if(!dev.cpu_at || now-dev.cpu_at>=55000){
        dev.total=all;dev.idle=rest;dev.cpu_at=now;
    }
}
static int64_t bound(int64_t x,int64_t lo,int64_t hi) {
    return x<lo ? lo : x>hi ? hi : x;
}
static unsigned depth(void) { return dev.head-dev.tail; }
static void edge(void) {
    if (!dev.bridge.gap) {
        dev.bridge.period=mc_period(&dev.bridge);
        dev.bridge.gap=1;
        dev.bridge.blend=0;
    }
}

// Resolve the next WRITE position to the QPC instant when the endpoint
// consumes that sample. The endpoint counter and the stream have the same
// origin. Re-establish the mapping after a missed engine wakeup.
struct endpoint {
    IAudioClient3 *client;
    IAudioRenderClient *render;
    IAudioClock *clock;
    UINT32 frames;
    UINT64 freq, written;
    int64_t last, next, lead, reference;
    unsigned ticks, previous_frames;
};
// The sample counter and its QPC stamp are one observation. When a
// callback is missed, predict the next position from the last healthy
// device cadence, not from an already inflated moving average. Padding
// belongs to this particular write, not to the device's fixed lead.
static int64_t resolve_sample(struct endpoint *e, int64_t now, int64_t consumed,
                              int64_t stamp, unsigned padding) {
    int64_t cycle=dev.period_us;
    int64_t pad=(int64_t)padding*1000/48;
    int64_t expected=now+e->reference+pad;
    int64_t predicted=e->next ? e->next+((int64_t)e->previous_frames*1000+24)/48 : expected;
    int64_t slot=predicted;
    if(consumed>=0){
        int64_t delta=(int64_t)e->written-consumed;
        int64_t raw=stamp+delta*1000/48;
        int late=e->last && now-e->last>cycle*3/2;
        int warmed=e->ticks>=4;
        // A single late wake can shorten the available write time. It
        // cannot add another full period of hardware padding on each wake.
        if(delta<0 || delta>e->frames*5 ||
           (warmed && (raw>expected+cycle/2 || (late && raw<expected-cycle/2)))) {
            int64_t target=llabs(predicted-expected)<cycle/3 ? predicted : expected;
            delta=LARGER(0,((target-stamp)*48+500)/1000);
            e->written=consumed+delta;
            raw=stamp+delta*1000/48;
            if(warmed) {
                AcquireSRWLockExclusive(&dev.lock);
                ++dev.state.overruns;
                ReleaseSRWLockExclusive(&dev.lock);
            }
        } else if(!warmed && raw-now-pad>=cycle/2 && raw-now-pad<=cycle*3) {
            e->reference=raw-now-pad;
        }
        slot=(!warmed || llabs(raw-predicted)>cycle/2)
              ? raw : predicted+bound((raw-predicted)/4,-250,250);
    } else if(llabs(slot-expected)>cycle/2) {
        slot=expected;
    }
    if(slot<now-cycle/2 || slot>now+cycle*6)slot=expected;
    int64_t lead=bound(slot-now-pad,cycle/2,cycle*4);
    e->lead+=(lead-e->lead)/8;
    e->previous_frames=e->frames-padding;
    e->last=now;e->next=slot;e->ticks++;
    return slot;
}
static int64_t next_sample(struct endpoint *e, int64_t now,unsigned padding) {
    UINT64 pos,q;
    int64_t stamp=now,consumed=-1;
    if(IAudioClock_GetPosition(e->clock,&pos,&q)==S_OK && pos && e->freq &&
       llabs((int64_t)(q/10)-now)<50000) {
        consumed=(int64_t)(pos/e->freq*48000+(pos%e->freq)*48000/e->freq);
        stamp=(int64_t)(q/10);
    }
    return resolve_sample(e,now,consumed,stamp,padding);
}

// A large Android mixer period already contains an entire packet of sound.
// Align the first sample WITHIN a callback; never require a second packet
// merely to prime the device. A quiet interval stays on this same stream.
static unsigned start_prefix(unsigned frames,int64_t event) {
    if(dev.primed || dev.start<=event)return 0;
    unsigned prefix=(unsigned)SMALLER(frames,((dev.start-event)*48+999)/1000);
    // Quantize the very first exclusive write to the common frame
    // divisor. A 1024-frame producer and a 144-frame device have only
    // nine boundary phases, all with at least 16 samples of clearance.
    if(dev.phase_quantum && !(frames%dev.phase_quantum))
        prefix=(prefix+dev.phase_quantum-1)/dev.phase_quantum*dev.phase_quantum;
    // If only the first few samples of a late packet would be needed at
    // the very end of a callback, start on the adjacent packet boundary.
    // The next complete packet then gets the next write deadline. Do this
    // once, before playing a single sample, never on an active stream.
    if(dev.packet_align && !(frames%dev.packet_align)){
        unsigned tail=(frames-prefix)%dev.packet_align;
        if(tail && tail<=84)prefix+=tail;
    }
    return prefix;
}
static unsigned pull(float *out,unsigned frames,int64_t slot,int64_t event) {
    unsigned prefix=0,live=0;
    AcquireSRWLockExclusive(&dev.lock);
    struct mc_clock_reading *s=&dev.state;
    if (dev.mapped) {
        // Hysteresis keeps sub-ms device/clock jitter at the deadline from
        // causing a string of tiny skips and repeated crossfades.
        if(depth() && slot-dev.shift-dev.ring[dev.tail&(CAP-1)].pts>90000) {
            do {
                ++dev.tail; ++s->dropped; dev.start=0;
            } while(depth() && slot-dev.shift-dev.ring[dev.tail&(CAP-1)].pts>86000);
        }
        if(s->dropped!=dev.last_drop){dev.last_drop=s->dropped;edge();}
    }
    if(!dev.primed) {
        if(!depth()){ReleaseSRWLockExclusive(&dev.lock);return 0;}
        prefix=start_prefix(frames,event);
        if(prefix==frames){ReleaseSRWLockExclusive(&dev.lock);return 0;}
        dev.primed=1;
    }
    live=SMALLER(depth(),frames-prefix);
    int64_t first=live?dev.ring[dev.tail&(CAP-1)].pts:0;
    for(unsigned j=0;j<live;j++){
        const struct sample *z=&dev.ring[dev.tail++&(CAP-1)];
        out[2*(prefix+j)]=z->l;
        out[2*(prefix+j)+1]=z->r;
    }
    if(first>0) {
        int64_t instant=slot+prefix*1000/48;
        int64_t phase=instant-first;
        if(!s->observed || dev.bridge.gap || llabs(phase-s->phase)>6000) s->phase=phase;
        else s->phase+=bound((phase-s->phase)/5,-300,300);
        s->observed=now_us();s->sample_at=instant;
        s->delay=dev.mapped?phase-dev.shift:-1;
        if(dev.bridge.gap) ++s->recoveries;
    }
    if(live+prefix<frames && dev.primed) {
        if(!dev.bridge.gap || live) ++s->gaps;
        s->missing+=frames-live-prefix;
        if(dev.bridge.gap+frames-prefix-live>=2400)dev.primed=0;
        dev.margin=SMALLER(LARGER(dev.configured,24000),dev.margin+3000);
        dev.protect_until=event+4000000;
    }
    s->queued=(int)depth();
    ReleaseSRWLockExclusive(&dev.lock);
    if(prefix)memset(out,0,prefix*2*sizeof(float));
    mc_bridge(&dev.bridge,out+2*prefix,live,frames-prefix);
    return frames;
}

// Wait only for the missing part of this device period. The deadline leaves
// time to release the WASAPI buffer even during decoder/rotation work.
static int64_t write_safety(void) {
    int64_t safety=bound(dev.period_us/5,900,2100);
    // Late tail only: share the existing device period, never queue an
    // extra one. Preserve the conservative deadline when opening the
    // device, between streams and after a late callback.
    if(dev.primed && !dev.state.exclusive && dev.period_us>=8000 &&
       dev.observed_lead>=dev.pipeline-400 && dev.observed_lead<=dev.pipeline+400)
        safety=900;
    return safety;
}

static int await_input(HANDLE timer,unsigned frames,int64_t event) {
    int64_t stop=event+dev.period_us-write_safety();
    HANDLE list[3]={dev.stop,dev.pushed,timer};
    int armed=0;
    for(;;){
        AcquireSRWLockShared(&dev.lock);
        int enough=depth() && depth()>=frames-start_prefix(frames,event);
        int idle=!dev.primed && !depth() && dev.last_input && event-dev.last_input>100000;
        ReleaseSRWLockShared(&dev.lock);
        if(enough || idle || now_us()>=stop)return 1;
        if(!armed){
            LARGE_INTEGER due;
            due.QuadPart=-LARGER(1,stop-now_us())*10;
            if(!SetWaitableTimer(timer,&due,0,NULL,NULL,FALSE))return 1;
            armed=1;
        }
        DWORD w=WaitForMultipleObjects(3,list,FALSE,30);
        if(w==WAIT_OBJECT_0)return 0;
        if(w!=WAIT_OBJECT_0+1)return 1;
    }
}

// Never take over an active stream. Exclusive rendering bypasses the
// Windows mixer, so require hardware master volume AND mute controls.
// Keep the shared path if either query cannot be trusted.
static int safe_endpoint(IMMDevice *device) {
    IAudioEndpointVolume *volume=NULL;
    IAudioSessionManager2 *manager=NULL;
    IAudioSessionEnumerator *sessions=NULL;
    DWORD features=0;
    int count=0, idle=0;
    if(FAILED(IMMDevice_Activate(device,&IID_IAudioEndpointVolume,CLSCTX_ALL,NULL,(void**)&volume)))return 0;
    HRESULT hr=IAudioEndpointVolume_QueryHardwareSupport(volume,&features);
    IAudioEndpointVolume_Release(volume);
    if(FAILED(hr) || (features&3)!=3)return 0;
    if(FAILED(IMMDevice_Activate(device,&IID_IAudioSessionManager2,CLSCTX_ALL,NULL,(void**)&manager)))return 0;
    if(FAILED(IAudioSessionManager2_GetSessionEnumerator(manager,&sessions)))goto out;
    if(FAILED(IAudioSessionEnumerator_GetCount(sessions,&count)))goto out;
    for(int i=0;i<count;i++) {
        IAudioSessionControl *s=NULL;
        AudioSessionState state;
        if(FAILED(IAudioSessionEnumerator_GetSession(sessions,i,&s)))goto out;
        hr=IAudioSessionControl_GetState(s,&state);
        IAudioSessionControl_Release(s);
        if(FAILED(hr) || state==AudioSessionStateActive)goto out;
    }
    idle=1;
out:
    if(sessions)IAudioSessionEnumerator_Release(sessions);
    IAudioSessionManager2_Release(manager);
    return idle;
}

// Only requested explicitly in Playback settings. PCM16 is the exact
// format of the phone. Do not change the system mix or the default device.
static int direct_period(IMMDevice *output,struct endpoint *e,UINT32 shared) {
    REFERENCE_TIME minimum=0,normal=0;
    if(FAILED(IAudioClient3_GetDevicePeriod(e->client,&normal,&minimum)) || minimum<=0)return 0;
    REFERENCE_TIME duration=LARGER(minimum,30000);
    WAVEFORMATEXTENSIBLE format={0};
    format.Format=(WAVEFORMATEX){WAVE_FORMAT_EXTENSIBLE,2,48000,192000,4,16,22};
    format.Samples.wValidBitsPerSample=16;
    format.dwChannelMask=3;
    format.SubFormat=(GUID){1,0,0x0010,{0x80,0,0,0xaa,0,0x38,0x9b,0x71}};
    for(int attempt=0;attempt<2;attempt++) {
        // Allow for the double buffer and leave at least 1 ms improvement.
        if(duration>55000 || duration*48/10000+48>=shared)return 0;
        IAudioClient3 *direct=NULL;
        if(FAILED(IMMDevice_Activate(output,&IID_IAudioClient3,CLSCTX_ALL,NULL,(void**)&direct)))return 0;
        if(IAudioClient3_IsFormatSupported(direct,AUDCLNT_SHAREMODE_EXCLUSIVE,&format.Format,NULL)!=S_OK){
            format.Format.wFormatTag=WAVE_FORMAT_PCM; format.Format.cbSize=0;
            if(IAudioClient3_IsFormatSupported(direct,AUDCLNT_SHAREMODE_EXCLUSIVE,&format.Format,NULL)!=S_OK) {
                IAudioClient3_Release(direct);
                return 0;
            }
        }
        if(!safe_endpoint(output)){IAudioClient3_Release(direct);return 0;}
        HRESULT rc=IAudioClient3_Initialize(direct,AUDCLNT_SHAREMODE_EXCLUSIVE,
                  AUDCLNT_STREAMFLAGS_EVENTCALLBACK,duration,duration,&format.Format,NULL);
        UINT32 count=0;
        if(SUCCEEDED(rc) || rc==AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED)
            IAudioClient3_GetBufferSize(direct,&count);
        if(SUCCEEDED(rc) && count>=96 && count<=264 && count+48<shared) {
            IAudioClient3_Release(e->client);
            e->client=direct; e->frames=count;
            return 1;
        }
        IAudioClient3_Release(direct);
        if(rc!=AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED || !count)return 0;
        duration=((int64_t)count*10000+24)/48;
    }
    return 0;
}

static void to_pcm16(int16_t *out,const float *in,unsigned frames) {
    for(unsigned i=0;i<2*frames;i++){
        int sample=(int)lrintf(in[i]*32768.0f);
        out[i]=(int16_t)bound(sample,-32768,32767);
    }
}

static DWORD WINAPI audio_loop(void *unused) {
    (void)unused;
    struct endpoint e={0};
    IMMDeviceEnumerator *enumerator=NULL;
    IMMDevice *output=NULL;
    WAVEFORMATEX *fmt=NULL;
    HANDLE wake=NULL, timer=NULL, task=NULL;
    DWORD taskIndex=0;
    int started=0;
    int64_t original=dev.configured;
    float scratch[MAX_PERIOD*2];
    const char *option=getenv("MASHIROCAST_EXCLUSIVE");
    int try_direct=option && !strcmp(option,"1");
    int exclusive=0;
    if(FAILED(CoInitializeEx(NULL,COINIT_MULTITHREADED)))goto fail;
#define TRY_API(call) do{ if(FAILED(call))goto done; }while(0)
    TRY_API(CoCreateInstance(&CLSID_MMDeviceEnumerator,NULL,CLSCTX_ALL,&IID_IMMDeviceEnumerator,(void**)&enumerator));
    TRY_API(IMMDeviceEnumerator_GetDefaultAudioEndpoint(enumerator,eRender,eConsole,&output));
retry:
    TRY_API(IMMDevice_Activate(output,&IID_IAudioClient3,CLSCTX_ALL,NULL,(void**)&e.client));
    AudioClientProperties props={sizeof(props),FALSE,AudioCategory_GameMedia,AUDCLNT_STREAMOPTIONS_NONE};
    IAudioClient3_SetClientProperties(e.client,&props);
    TRY_API(IAudioClient3_GetMixFormat(e.client,&fmt));
    if(fmt->nSamplesPerSec!=48000 || fmt->nChannels!=2 || fmt->wBitsPerSample!=32 ||
       !(fmt->wFormatTag==WAVE_FORMAT_IEEE_FLOAT || (fmt->wFormatTag==WAVE_FORMAT_EXTENSIBLE &&
         fmt->cbSize>=22 && ((WAVEFORMATEXTENSIBLE*)fmt)->SubFormat.Data1==WAVE_FORMAT_IEEE_FLOAT)))goto done;
    UINT32 def,base,lo,hi,size;
    TRY_API(IAudioClient3_GetSharedModeEnginePeriod(e.client,fmt,&def,&base,&lo,&hi));
    if(!base || !lo || lo>MAX_PERIOD)goto done;
    e.frames=lo;
    if(lo<96 && hi>=96)e.frames=lo+(96-lo+base-1)/base*base;
    if(e.frames>hi || e.frames>MAX_PERIOD)goto done;
    exclusive=try_direct && direct_period(output,&e,e.frames);
    dev.state.exclusive=exclusive;
    if(!exclusive)TRY_API(IAudioClient3_InitializeSharedAudioStream(e.client,AUDCLNT_STREAMFLAGS_EVENTCALLBACK,e.frames,fmt,NULL));
    TRY_API(IAudioClient3_GetBufferSize(e.client,&size));
    if(size<e.frames || (exclusive && size!=e.frames))goto done;
    wake=CreateEventW(NULL,FALSE,FALSE,NULL);
    timer=CreateWaitableTimerExW(NULL,NULL,2,TIMER_ALL_ACCESS);
    if(!timer)timer=CreateWaitableTimerW(NULL,FALSE,NULL);
    if(!wake || !timer)goto done;
    TRY_API(IAudioClient3_SetEventHandle(e.client,wake));
    TRY_API(IAudioClient3_GetService(e.client,&IID_IAudioRenderClient,(void**)&e.render));
    TRY_API(IAudioClient3_GetService(e.client,&IID_IAudioClock,(void**)&e.clock));
    TRY_API(IAudioClock_GetFrequency(e.clock,&e.freq));
    if(!e.freq)goto done;
    BYTE *prime;
    TRY_API(IAudioRenderClient_GetBuffer(e.render,e.frames,&prime));
    TRY_API(IAudioRenderClient_ReleaseBuffer(e.render,e.frames,AUDCLNT_BUFFERFLAGS_SILENT));
    e.written=e.frames;
    dev.period_us=dev.state.period=(int)((e.frames*1000+24)/48);
    e.reference=e.lead=dev.period_us*(exclusive?1:2);
    task=AvSetMmThreadCharacteristicsW(L"Pro Audio",&taskIndex);
    if(task)AvSetMmThreadPriority(task,AVRT_PRIORITY_HIGH);
    TRY_API(IAudioClient3_Start(e.client));
    started=1;
    if(exclusive) {
        // Spend part of the shorter device pipeline on network protection.
        // Keep enough original PCM to absorb a 7 ms stall before a callback.
        int64_t guard=original>=12500?3500:6500;
        // Fast, 3 ms endpoint only. A full 7 ms late burst plus the
        // write safety still fits in this interval. Offsets are separate.
        if(dev.tier==0 && dev.period_us==3000)guard=5750;
        dev.margin=dev.configured=original+guard;
    }
    HANDLE signals[2]={dev.stop,wake};
    while(WaitForMultipleObjects(2,signals,FALSE,500)==WAIT_OBJECT_0+1) {
        UINT32 padding=0;
        if(!exclusive)TRY_API(IAudioClient3_GetCurrentPadding(e.client,&padding));
        if(padding>=e.frames)continue;
        int64_t event=now_us();
        int64_t slot=next_sample(&e,event,padding);
        unsigned frames=e.frames-padding;
        AcquireSRWLockExclusive(&dev.lock);
        dev.pipeline=e.lead;
        dev.observed_lead=slot-event;
        dev.peak_lead=LARGER(dev.peak_lead,dev.observed_lead);
        if(!dev.last_input && (!dev.cpu_at || event-dev.cpu_at>=15000))load_sample(event);
        ReleaseSRWLockExclusive(&dev.lock);
        if(e.ticks==4){atomic_store(&dev.alive,1);SetEvent(dev.ready);}
        if(e.ticks>=4 && !await_input(timer,frames,event))break;
        BYTE *buffer;
        TRY_API(IAudioRenderClient_GetBuffer(e.render,frames,&buffer));
        unsigned used=pull(exclusive?scratch:(float*)buffer,frames,slot,event);
        if(exclusive && used)to_pcm16((int16_t*)buffer,scratch,frames);
        TRY_API(IAudioRenderClient_ReleaseBuffer(e.render,frames,used?0:AUDCLNT_BUFFERFLAGS_SILENT));
        e.written+=frames;
    }
done:
    atomic_store(&dev.alive,0);
    if(started)IAudioClient3_Stop(e.client);
    if(task)AvRevertMmThreadCharacteristics(task);
    if(e.clock)IAudioClock_Release(e.clock);
    if(e.render)IAudioRenderClient_Release(e.render);
    if(e.client)IAudioClient3_Release(e.client);
    if(exclusive && e.ticks<4 && WaitForSingleObject(dev.stop,0)==WAIT_TIMEOUT) {
        if(timer)CloseHandle(timer);
        if(wake)CloseHandle(wake);
        if(fmt)CoTaskMemFree(fmt);
        timer=wake=task=NULL;fmt=NULL;
        dev.margin=dev.configured=original;
        started=try_direct=exclusive=0;
        memset(&e,0,sizeof(e));
        goto retry;
    }
    if(output)IMMDevice_Release(output);
    if(enumerator)IMMDeviceEnumerator_Release(enumerator);
    if(timer)CloseHandle(timer);
    if(wake)CloseHandle(wake);
    if(fmt)CoTaskMemFree(fmt);
    CoUninitialize();
fail:
    SetEvent(dev.ready);return 0;
}

MC_AUDIO_API void mc_pcm_close(void) {
    if(dev.stop)SetEvent(dev.stop);
    if(dev.thread){WaitForSingleObject(dev.thread,INFINITE);CloseHandle(dev.thread);}
    if(dev.stop)CloseHandle(dev.stop);
    if(dev.ready)CloseHandle(dev.ready);
    if(dev.pushed)CloseHandle(dev.pushed);
    if(dev.swr)swr_free(&dev.swr);
    memset(&dev,0,sizeof(dev));
}

MC_AUDIO_API int mc_pcm_open(int extra,int offset) {
    if(dev.thread)return atomic_load(&dev.alive)?dev.state.period:0;
    LARGE_INTEGER f;QueryPerformanceFrequency(&f);dev.hz=f.QuadPart;
    // DWM reports the current refresh period. Predict the midpoint of
    // the wait for scan-out, with manual A/V calibration applied separately.
    DWM_TIMING_INFO info={.cbSize=sizeof(info)};
    if(SUCCEEDED(DwmGetCompositionTimingInfo(NULL,&info)) && info.qpcRefreshPeriod>0)
        dev.state.scan=(int)bound((int64_t)info.qpcRefreshPeriod*500000/dev.hz,0,8333);
    dev.tier=extra;
    dev.configured=dev.margin=2500+(extra==5?1700:bound(extra,0,30)*1000)+bound(-offset,0,20)*1000;
    AVChannelLayout layout=AV_CHANNEL_LAYOUT_STEREO;
    if(swr_alloc_set_opts2(&dev.swr,&layout,AV_SAMPLE_FMT_FLT,48000,&layout,AV_SAMPLE_FMT_S16,48000,0,NULL)<0 ||
        swr_init(dev.swr)<0)goto no;
    dev.stop=CreateEventW(NULL,TRUE,FALSE,NULL);
    dev.pushed=CreateEventW(NULL,FALSE,FALSE,NULL);
    dev.ready=CreateEventW(NULL,TRUE,FALSE,NULL);
    if(!dev.stop || !dev.ready || !dev.pushed)goto no;
    dev.thread=CreateThread(NULL,0,audio_loop,NULL,0,NULL);
    if(dev.thread && WaitForSingleObject(dev.ready,1800)==WAIT_OBJECT_0 && atomic_load(&dev.alive))return dev.state.period;
no:
    mc_pcm_close();return 0;
}

MC_AUDIO_API void mc_pcm_timing(int64_t *fields) {
    AcquireSRWLockExclusive(&dev.lock);
    fields[0]=dev.source_age;
    fields[1]=dev.peak_age;
    fields[2]=dev.observed_lead;
    fields[3]=dev.peak_lead;
    fields[4]=dev.last_jump;
    dev.last_jump=dev.peak_age=dev.peak_lead=0;
    ReleaseSRWLockExclusive(&dev.lock);
}

MC_AUDIO_API int mc_pcm_gap_us(void) {
    AcquireSRWLockShared(&dev.lock);
    int peak=dev.peak_input;
    ReleaseSRWLockShared(&dev.lock);
    return peak;
}

MC_AUDIO_API int mc_pcm_read(struct mc_clock_reading *out) {
    if(!atomic_load(&dev.alive))return 0;
    AcquireSRWLockShared(&dev.lock);
    *out=dev.state;
    out->queued=(int)depth();
    ReleaseSRWLockShared(&dev.lock);
    return 1;
}

// The first ready event of a frame says how far ahead of (or behind)
// its audio it arrived. Ignore repeated waits, isolated keyframes, long
// freezes and sparse updates. A persistent lag can raise the reserve,
// but only via gradual stereo clock correction, never by pausing the sound.
MC_AUDIO_API void mc_pcm_picture(int64_t pts,int64_t lead_us) {
    if(pts<=0 || !atomic_load(&dev.alive))return;
    AcquireSRWLockExclusive(&dev.lock);
    if(pts!=dev.video_pts) {
        int64_t step=pts-dev.video_pts;
        dev.video_pts=pts;
        dev.video_at=now_us();
        if(step<=0 || step>75000) {
            dev.video_count=dev.video_late=dev.video_early=0;
        } else {
            dev.video_late+=lead_us < -3000;
            dev.video_early+=lead_us > 5500;
            if(++dev.video_count==16) {
                if(dev.video_late>=10)
                    dev.video_reserve=SMALLER(dev.video_reserve+2000,16000);
                else if(dev.video_early>=12)
                    dev.video_reserve=LARGER(dev.video_reserve-1000,0);
                dev.video_count=dev.video_late=dev.video_early=0;
            }
        }
    }
    ReleaseSRWLockExclusive(&dev.lock);
}

// The playback-capture mixer may deliver 1024-frame periods in pairs.
// In balanced/stable mode reserve one delayed period only on sources with
// >=16 ms batches. Small, fast mixers keep the original latency budget.
// A shared callback can still use packets that arrive before its write
// deadline. Count that part of the *existing* period once. Do not apply
// this to short periods, fast mode, exclusive devices or the stable preset.
static int64_t writable_tail(int frames) {
    if(frames<768 || dev.tier!=5 || dev.state.exclusive || dev.period_us<8000)return 0;
    return bound(dev.period_us-2100,0,8000);
}
static int direct_fast(void) {
    return dev.state.exclusive && dev.period_us==3000 && dev.tier==0 &&
           !dev.state.missing && !dev.state.overruns && !dev.state.dropped;
}
static unsigned callback_quantum(unsigned n){
    if(!direct_fast() || n<144)return 0;
    unsigned divisor=144;
    while(n){unsigned r=divisor%n;divisor=n;n=r;}
    // Never postpone the first sound by more than 16 sample frames.
    return divisor<=16?divisor:0;
}
// When packets arrive at least twice per render period, part of a
// callback can already be committed from the preceding packet. Credit
// only the portion below the write deadline. Never take this credit
// after a real underrun, or from a user-selected sync offset.
static int64_t short_credit(int frames) {
    if(dev.tier>5 || dev.state.exclusive || dev.state.missing ||
       dev.state.overruns || dev.period_us<8000 || frames<=0 ||
       frames*1000/48>dev.period_us/2)return 0;
    return bound(dev.period_us/2-1500,0,3500);
}
// The period and the variation of the period are different. A regular
// 1024-frame producer need not pay for another late 1024 frames forever.
// Learn over contiguous windows on the phone clock. A paired batch,
// missing samples or a discontinuity restores the full protection. Never
// move the live cursor: changes feed only the drift controller below.
static void observe_mixer(int frames,int64_t age,int64_t now) {
    int64_t span=(int64_t)frames*1000/48;
    // Cumulative diagnostic counters are never cleared. A single startup
    // hiccup must not permanently pin a long, otherwise clean call.
    if(dev.state.missing!=dev.prior_missing || dev.state.dropped!=dev.prior_dropped ||
       dev.state.overruns!=dev.prior_overruns){
        dev.prior_missing=dev.state.missing;
        dev.prior_dropped=dev.state.dropped;
        dev.prior_overruns=dev.state.overruns;
        dev.recovery_until=now+5000000;
    }
    if(dev.tier!=5 || frames<768 || age<0 || now<dev.recovery_until || !dev.primed ||
       (dev.last_input && (now-dev.last_input<3000 || now-dev.last_input>span+10000))){
        dev.regular_since=dev.stable_reserve=dev.prior_spread=0;
        return;
    }
    if(!dev.regular_since || frames!=dev.mixer_frames){
        dev.mixer_frames=frames;
        dev.regular_since=now;
        dev.regular_floor=dev.regular_peak=age;
        dev.stable_reserve=dev.prior_spread=0;
        return;
    }
    dev.regular_floor=SMALLER(dev.regular_floor,age);
    dev.regular_peak=LARGER(dev.regular_peak,age);
    int64_t spread=dev.regular_peak-dev.regular_floor;
    if(spread>12000) {
        dev.regular_since=dev.stable_reserve=dev.prior_spread=0;
        return;
    }
    if(dev.stable_reserve || now-dev.regular_since>=3000000) {
        dev.stable_reserve=LARGER(10000,LARGER(dev.prior_spread,spread)+4000);
        if(now-dev.regular_since>=3000000){
            dev.prior_spread=spread;
            dev.regular_floor=dev.regular_peak=age;
            dev.regular_since=now;
        }
    }
}
static int64_t mixer_guard(int frames,int64_t age) {
    if(frames<768 || dev.tier<=0)return 0;
    // Balanced absorbs one mixer interval. Stable absorbs a second
    // when large periods repeatedly arrive in bursts during rotation.
    int64_t span=(int64_t)frames*1000/48;
    if(dev.tier>=10)return bound(2*span+13000,0,56000);
    int64_t tail=writable_tail(frames);
    // Late deliveries already include some of the mixer's next period.
    // Keep a full deadline for prompt arrivals and cap credit for outliers.
    int64_t paid=tail && age>span ? bound(age-span-2000,0,span/2):0;
    int64_t guard=bound(span+9000-tail-paid,0,35000);
    if(dev.stable_reserve && dev.mixer_frames==frames)
        guard=SMALLER(guard,dev.stable_reserve);
    return guard;
}

MC_AUDIO_API int mc_pcm_push(const int16_t *data,int frames,int64_t pts,int64_t age) {
    if(!atomic_load(&dev.alive) || frames<=0 || frames>MAX_BLOCK || pts<0 || pts>INT64_MAX/4)return 0;
    int64_t now=now_us();
    // The input and endpoint are both stereo at 48 kHz. Until the first
    // drift correction, unpack signed PCM straight into its destination.
    // Once the FIR is active it owns delayed samples, even at zero correction.
    int direct=!dev.resampling;
    int n=frames;
    int64_t first=pts,span=(int64_t)frames*1000/48;
    if(!direct){
        if(pts)first-=swr_get_delay(dev.swr,1000000);
        int64_t before=swr_get_delay(dev.swr,48000);
        uint8_t *out=(uint8_t*)dev.converted;
        const uint8_t *input=(const uint8_t*)data;
        n=swr_convert(dev.swr,&out,MAX_BLOCK+256,&input,frames);
        if(n<0)return 0;
        if(!n)return 1;
        span=(frames+before-swr_get_delay(dev.swr,48000))*1000/48;
        if(span<=0)span=n*1000/48;
    }
    AcquireSRWLockExclusive(&dev.lock);
    dev.source_age=age;
    dev.peak_age=LARGER(dev.peak_age,age);
    if(pts && dev.last_end && llabs(pts-dev.last_end)>llabs(dev.last_jump))dev.last_jump=pts-dev.last_end;
    dev.last_end=pts?pts+frames*1000/48:0;
    if(age>=0 && pts>0){dev.shift=now-age-pts;dev.mapped=1;}
    if(depth()+n>CAP) {
        unsigned lost=depth()+n-CAP;
        dev.tail+=lost;dev.state.dropped+=lost;
    }
    observe_mixer(frames,age,now);
    if(!dev.primed && !depth()) {
        // A late first packet does not prove that the NEXT packet is
        // already queued. Preserve the start reserve across slow Android
        // mixer periods, except when close to the absolute age budget.
        load_sample(now);
        if(dev.busy && !dev.state.exclusive) {
            dev.margin=LARGER(dev.margin,10900-short_credit(frames));
            dev.protect_until=now+3500000;
        }
        int64_t wait=LARGER(dev.margin+(frames>=768 && !dev.state.exclusive?1800:0),mixer_guard(frames,age));
        if(age>=0) {
            // Short startup overhead on the first PCM push can already
            // cover part of the reserve. Cap this credit even for huge
            // upstream stalls, keeping real protection for large mixers.
            int64_t credit=dev.state.exclusive?1400:(dev.busy?400:(frames<768?2500:1000));
            // The very first managed PCM call can pay the whole JIT cost.
            // Do not pay it again on top of the measured first-sample age.
            if(short_credit(frames))credit=LARGER(credit,wait-1800);
            if(direct_fast())credit=LARGER(credit,SMALLER(5600,wait-2200));
            wait-=bound(age-frames*1000/48-2000,0,SMALLER(wait,credit));
            wait=bound(83000-age-dev.pipeline,0,wait);
        }
        dev.window=0;
        dev.phase_quantum=callback_quantum((unsigned)frames);
        dev.packet_align=short_credit(frames) && frames>=192 ? (unsigned)frames:0;
        dev.start=now+wait;
        dev.wanted=dev.last_tune=0;
    }
    for(int i=0;i<n;i++){
        struct sample *z=&dev.ring[dev.head++&(CAP-1)];
        if(direct){
            z->l=data[2*i]*(1.0f/32768);z->r=data[2*i+1]*(1.0f/32768);
            z->pts=first?first+i*1000/48:0;
        }else{
            z->l=dev.converted[i][0];z->r=dev.converted[i][1];
            z->pts=first?first+span*i/n:0;
        }
    }
    // Maintain the arrival-to-playout headroom, independent of Android's
    // batch size. Drift correction uses FFmpeg's stereo resampler only when
    // the error persists. There is no pitch change on a stable clock.
    if(dev.last_input && now>dev.protect_until && dev.margin>dev.configured)
        dev.margin=LARGER(dev.configured,dev.margin-bound(now-dev.last_input,0,50000)/1000);
    // A second part of a burst shares the first part's arrival time.
    // Its higher PTS must not be interpreted as sustained clock drift.
    int continuation=dev.last_input && frames>=768 && now-dev.last_input<3000;
    if(dev.last_input)dev.peak_input=(int)LARGER(dev.peak_input,bound(now-dev.last_input,0,INT32_MAX));
    dev.last_input=now;
    int compensate=0,adjust=0;
    if(!continuation && pts && dev.state.observed && now-dev.state.observed<60000) {
        int64_t slack=pts+dev.state.phase-now-dev.pipeline;
        if(llabs(slack)<80000) {
            if(now-dev.video_at>1000000)dev.video_reserve=0;
            // Track the actual arrival spread relative to the device cursor.
            // The low end is how much time the latest packet left before
            // the callback. Ignore isolated clock jumps, hold protection
            // during sustained jitter and release at most 1 ms per second.
            if(!dev.window) {
                dev.window=now;
                dev.slack_low=dev.slack_high=slack;
            }
            dev.slack_low=SMALLER(dev.slack_low,slack);
            dev.slack_high=LARGER(dev.slack_high,slack);
            if(now-dev.window>=250000) {
                int64_t spread=dev.slack_high-dev.slack_low;
                if(spread>=2000 && spread<=40000 && dev.slack_low+writable_tail(frames)<4000) {
                    int64_t goal=bound(spread+(direct_fast()?1800:3000)-short_credit(frames),0,22000);
                    dev.margin=LARGER(dev.margin,goal);
                    dev.protect_until=now+3000000;
                }
                dev.window=0;
            }
            int64_t reserve=LARGER(dev.configured+dev.video_reserve,dev.margin)+
                            (frames>=768 && !dev.state.exclusive?1800:0);
            reserve=LARGER(reserve,mixer_guard(frames,age));
            // Avoid building reserve beyond the audio deadline on a slow
            // source. Keep the base protection for capture jitter.
            if(age>=0)reserve=SMALLER(reserve,LARGER(dev.configured,83000-age-dev.pipeline));
            dev.wanted+=(slack-reserve-dev.wanted)/48;
            if(!dev.last_tune)dev.last_tune=now;
            if(now-dev.last_tune>500000) {
                dev.last_tune=now;
                if(llabs(dev.wanted)>2000)
                    adjust=(int)bound(-dev.wanted*48/2000,-84,84);
                if(adjust || dev.correction) {
                    dev.correction=adjust;compensate=1;++dev.state.corrections;
                }
            }
        }
    }
    ReleaseSRWLockExclusive(&dev.lock);
    SetEvent(dev.pushed);
    if(compensate){
        if(swr_set_compensation(dev.swr,adjust,48000)<0)return 0;
        dev.resampling=1;
    }
    return 1;
}
