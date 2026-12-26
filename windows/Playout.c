// MashiroCast: drive ADB video deadlines from real SDL audio consumption.
#include "Playout.h"
#include "Continuity.h"
#include "AudioDevice.h"
#include "Cadence.h"
#include <stdlib.h>
#include <SDL3/SDL.h>
#include <stdatomic.h>
#include <inttypes.h>
#include "util/log.h"
#include "util/binary.h"
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

// Pass the optional pinned route privately over the paired audio socket.
// The normal ADB audio stream stays complete even if the LAN is unusable.
static HANDLE pcm_pipe, mirror_thread;
static atomic_bool mirroring;
static atomic_uint lane_early,lane_total;
static bool read_pcm_pipe(uint8_t *data,DWORD length) {
    while(length) {
        DWORD n;
        if(!ReadFile(pcm_pipe,data,length,&n,NULL) || !n)return false;
        data+=n;
        length-=n;
    }
    return true;
}
void mc_audio_cue(sc_socket fd) {
    uint8_t offer[257]={0x41};
    size_t length=1;
    const char *h=getenv("MC_AUDIO_PIPE");
    struct mc_clock_reading initial;
    if(h && *h && mc_pcm_read(&initial)) {
        pcm_pipe=(HANDLE)(uintptr_t)strtoull(h,NULL,10);
        if(pcm_pipe && GetFileType(pcm_pipe)==FILE_TYPE_PIPE &&
           read_pcm_pipe(offer+1,1) && offer[1] && read_pcm_pipe(offer+2,offer[1])) {
            offer[0]=0x42;
            length=2+offer[1];
        } else pcm_pipe=NULL;
    }
    net_send_all(fd,offer,length);
    SecureZeroMemory(offer,sizeof(offer));
}

// Translate Android CLOCK_MONOTONIC to the local microsecond timer. Select
// the shortest exchange to minimize bias from asymmetric queueing.
static atomic_int_fast64_t shift_us;
static int64_t clock_margin;
static bool mapped;
static atomic_int pressure, late_us;
static atomic_uint deadline_trims, source_geometry;
void mc_session_size(const uint8_t *header) {
    if (mapped) atomic_store(&source_geometry, sc_read32be(header) & 0x7ffffffeu);
}
uint32_t mc_source_size(void) { return atomic_load(&source_geometry); }
bool mc_clock_open(struct sc_intr *intr, sc_socket fd) {
    uint8_t probe = 0x53, bytes[8];
    const char *files=getenv("MC_FILE_ID");
    int64_t best = INT64_MAX;
    net_set_tcp_nodelay(fd, true);
    for (unsigned i = 0; i < 4; ++i) {
        if (i==3 && files && strlen(files)==32) probe=0x54;
        sc_tick sent = sc_tick_now();
        if (net_send_all_intr(intr, fd, &probe, 1) != 1 ||
            net_recv_all_intr(intr, fd, bytes, sizeof(bytes)) != sizeof(bytes)) return false;
        int64_t rtt = sc_tick_now() - sent;
        if (rtt < best) {
            best = rtt;
            atomic_store(&shift_us, sent + rtt / 2 - (int64_t) sc_read64be(bytes));
        }
    }
    if (probe==0x54 && net_send_all_intr(intr,fd,files,32)!=32) return false;
    clock_margin = MIN(best / 2, 10000);
    mapped = true;
    LOGI("MC_CLOCK best rtt=%" PRId64 "us", best);
    return true;
}

// The video socket owns clock markers. Do not move the time base forward
// with a growing network queue. Bound drift correction to 1 ms per window.
bool mc_pulse(sc_socket fd, const uint8_t *header) {
    if (!mapped || sc_read32be(header + 8) != UINT32_C(0xfffffffb)) return false;
    static int64_t minimum = INT64_MAX, window;
    static unsigned points;
    int64_t now = sc_tick_now();
    int64_t sample = now - (int64_t)sc_read64be(header);
    if (!window) window = now;
    minimum = MIN(minimum, sample);
    ++points;
    if (now-window >= 5000000) {
        int64_t err = minimum - clock_margin - atomic_load(&shift_us);
        if (points >= 4 && err < 4000)
            atomic_fetch_add(&shift_us, CLAMP(err, -1000, 1000));
        minimum = INT64_MAX;
        points = 0;
        window = now;
    }
    uint8_t code = (uint8_t)atomic_exchange(&pressure, 0);
    net_send(fd, &code, 1);
    return true;
}

bool mc_expired(sc_tick pts) {
    if (!mapped || pts <= 0) return false;
    static int64_t sum, peak;
    static unsigned frames, skipped;
    int64_t age = sc_tick_now() - pts - atomic_load(&shift_us);
    bool stale = age + clock_margin >= 92000;
    if (stale) {
        atomic_store(&pressure, 2);
        ++skipped;
    } else {
        // Intentional A/V alignment is not congestion. Only warn when
        // presentation is also falling behind the audio clock.
        if (age > 72000 && atomic_load(&late_us) > 5000 && !atomic_load(&pressure))
            atomic_store(&pressure, 1);
        peak = MAX(peak, age);
        sum += age;
    }
    if (++frames == 60) {
        LOGI("MC_AGE shown=%u mean=%" PRId64 "us peak=%" PRId64 "us expired=%u",
             frames-skipped, sum / MAX(1u, frames-skipped), peak, skipped);
        frames = skipped = 0;
        sum = peak = 0;
    }
    return stale;
}

// Producer and callback exchange a (ring cursor, source PTS) pair under ar->mutex.
// No allocations or waits on the renderer from the audio callback.
static uint32_t mark_cursor;
static int64_t mark_pts, output_us = 10000;
static atomic_int_fast64_t phase, observed;
static atomic_bool reanchor;
static uint32_t nominal, configured, period_samples, largest_period, since_adjust, loss, trims;
static atomic_int_fast64_t last_video;

// WASAPI's first open can take longer than the entire audio reserve. Prepare
// the device before the phone starts sending, so no startup samples are lost.
// SDL_Quit also closes this handle if the phone cannot supply audio.
static SDL_AudioDeviceID warm;
// SDL logging and a redirected stderr pipe may block behind video setup
// or a busy host. Never perform diagnostics on the PCM delivery worker.
static SDL_Thread *report_thread;
static SDL_Semaphore *report_stop;
static int SDLCALL report_audio(void *unused) {
    (void)unused;
    while(!SDL_WaitSemaphoreTimeout(report_stop,1000)){
        struct mc_clock_reading r;
        if(mc_pcm_read(&r) && r.observed){
            int64_t diag[5];mc_pcm_timing(diag);
            if(atomic_load(&lane_total))
                LOGI("MC_LANE first=%u received=%u",atomic_load(&lane_early),atomic_load(&lane_total));
            LOGI("MC_SINK delay=%" PRId64 " period=%d missing=%d dropped=%d overruns=%d scan=%d corrections=%d gap=%d"
                 " age=%" PRId64 " peakAge=%" PRId64 " lead=%" PRId64 " peakLead=%" PRId64 " jump=%" PRId64 " queued=%d",
                 r.delay,r.period,r.missing,r.dropped,r.overruns,r.scan,r.corrections,mc_pcm_gap_us(),
                 diag[0],diag[1],diag[2],diag[3],diag[4],r.queued);
        }
    }
    return 0;
}

void mc_preopen(void) {
    const char *extra=getenv("MC_AUDIO_EXTRA"),*offset=getenv("MC_AV_OFFSET_MS");
    if (extra) {
        int period=mc_pcm_open(atoi(extra),offset?atoi(offset):0);
        if (period) {
            struct mc_clock_reading start;
            if(mc_pcm_read(&start))
                LOGI("MC_OUTPUT %s period=%d",start.exclusive?"exclusive":"shared",period);
            LOGI("MC_DEVICE period=%d",period);
            report_stop=SDL_CreateSemaphore(0);
            if(report_stop)report_thread=SDL_CreateThread(report_audio,"audio-stats",NULL);
            return;
        }
    }
    SDL_AudioSpec wanted = {.freq=48000, .channels=2, .format=SDL_AUDIO_F32LE};
    SDL_SetHint(SDL_HINT_AUDIO_DEVICE_SAMPLE_FRAMES, "240");
    warm = SDL_OpenAudioDevice(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &wanted);
    if (warm) SDL_PauseAudioDevice(warm);
}

// scrcpy forwards decoded PCM in microseconds on the same phone clock.
static atomic_bool direct;
#include "AudioRace.h"
static SRWLOCK merge_lock=SRWLOCK_INIT;
static int64_t last_pcm;
static bool offer_pcm(const int16_t *data,int count,int64_t pts,bool mirror,int64_t previous) {
    // No I/O or logging under the lock. Each primary packet is ordered.
    // A secondary packet is allowed to win only when its predecessor was
    // actually consumed. Missing or slow copies cannot skip primary data.
    AcquireSRWLockExclusive(&merge_lock);
    bool ok=true;
    if(mc_will_play(last_pcm,pts,mirror,previous)) {
        int64_t age=pts && mapped ? sc_tick_now()-pts-atomic_load(&shift_us):-1;
        ok=mc_pcm_push(data,count,pts,age)!=0;
        if(ok) {
            last_pcm=pts;
            if(mirror)atomic_fetch_add(&lane_early,1);
        }
    }
    ReleaseSRWLockExclusive(&merge_lock);
    return ok;
}
static DWORD WINAPI read_mirror(void *unused) {
    (void)unused;
    void *task=mc_pcm_worker();
    uint8_t header[20];
    int16_t samples[2048];
    while(atomic_load(&mirroring) && read_pcm_pipe(header,sizeof(header))){
        uint32_t size=sc_read32be(header+16);
        if(!size || size>sizeof(samples) || (size&3) ||
           !read_pcm_pipe((uint8_t*)samples,size))break;
        atomic_fetch_add(&lane_total,1);
        if(!offer_pcm(samples,size/4,sc_read64be(header),true,sc_read64be(header+8)))break;
    }
    mc_pcm_done(task);
    return 0;
}
bool mc_direct_open(const AVCodecContext *ctx) {
    struct mc_clock_reading s;
    bool supported=ctx->codec_id==AV_CODEC_ID_PCM_S16LE && ctx->sample_rate==48000 &&
                   ctx->ch_layout.nb_channels==2 && mc_pcm_read(&s);
    if(supported && pcm_pipe && !mirror_thread){
        atomic_store(&mirroring,true);
        mirror_thread=CreateThread(NULL,0,read_mirror,NULL,0,NULL);
    }
    atomic_store(&direct,supported);
    return supported;
}
void mc_direct_stop(void) {
    atomic_store(&direct,false);
    if(mirror_thread){
        atomic_store(&mirroring,false);
        while(WaitForSingleObject(mirror_thread,5)==WAIT_TIMEOUT)
            CancelSynchronousIo(mirror_thread);
        CloseHandle(mirror_thread);
        mirror_thread=NULL;
    }
}
void mc_finish_sound(void) {
    mc_direct_stop();
    if(pcm_pipe){CloseHandle(pcm_pipe);pcm_pipe=NULL;}
    if(report_stop) {
        SDL_SignalSemaphore(report_stop);
        if(report_thread)SDL_WaitThread(report_thread,NULL);
        SDL_DestroySemaphore(report_stop);
        report_thread=NULL;report_stop=NULL;
    }
    mc_pcm_close();
}
bool mc_direct_push(const AVFrame *frame) {
    if (frame->format!=AV_SAMPLE_FMT_S16 || !frame->data[0])return false;
    int64_t pts=frame->pts>0?frame->pts:0;
    return offer_pcm((const int16_t*)frame->data[0],frame->nb_samples,pts,false,0);
}

void mc_audio_device(int frames, int rate) {
    if (warm) {
        SDL_CloseAudioDevice(warm);
        warm = 0;
    }
    if (rate > 0 && frames > 0)
        output_us = MIN(100000, (int64_t) frames * 1000000 / rate);
}

static struct mc_continuity continuity;
void mc_audio_continuity(uint8_t *out, uint32_t read, uint32_t requested, size_t sample_size) {
    if (sample_size == 2 * sizeof(float))
        mc_bridge(&continuity, (float *)out, read, requested);
}

void mc_audio_init(uint32_t target) {
    memset(&continuity, 0, sizeof(continuity));
    mark_pts = 0;
    nominal = configured = target;
    period_samples = largest_period = 0;
    loss = trims = since_adjust = 0;
    atomic_store(&observed, 0);
    atomic_store(&last_video, 0);
    atomic_store(&late_us, 0);
    atomic_store(&reanchor, true);
}

void mc_audio_mark(struct sc_audio_regulator *ar, int64_t end) {
    sc_mutex_lock(&ar->mutex);
    mark_cursor = atomic_load_explicit(&ar->buf.head, memory_order_relaxed);
    mark_pts = end;
    sc_mutex_unlock(&ar->mutex);
}

// Called with the ring's existing consumer lock, just before SDL reads samples.
void mc_audio_pull(struct sc_audio_regulator *ar, uint32_t requested) {
    if (!mark_pts || !requested) return;
    if (!sc_audiobuf_can_read(&ar->buf)) {
        atomic_store(&reanchor, true);
        return;
    }
    int tail = atomic_load_explicit(&ar->buf.tail, memory_order_relaxed);
    int capacity = ar->buf.alloc_size;
    int distance = (capacity + (int)mark_cursor - tail) % capacity;
    // The consumer can pass the previous mark while a new write is completing.
    if (distance > capacity / 2) distance -= capacity;
    int64_t first = mark_pts - (int64_t)distance * 1000000 / ar->sample_rate;
    sc_tick now = sc_tick_now();
    if (mapped) {
        int64_t over = now + output_us - first - atomic_load(&shift_us) + clock_margin - 86000;
        // 4 ms hysteresis for periodic device callbacks. If that reserve
        // is exhausted, return to 86 ms with one short crossfade.
        if (over > 4000) {
            uint32_t available = sc_audiobuf_can_read(&ar->buf);
            int64_t skip = (MIN(over, 1000000) * ar->sample_rate + 999999) / 1000000;
            uint32_t dropped = sc_audiobuf_read(&ar->buf, NULL, (uint32_t)MIN(skip, available));
            atomic_store(&reanchor, true);
            atomic_fetch_add(&deadline_trims, dropped);
            if (!continuity.gap) {
                continuity.period = mc_period(&continuity);
                continuity.gap = 1;
                continuity.blend = 0;
            }
            if (available - dropped < requested) return;
            first += (int64_t)dropped * 1000000 / ar->sample_rate;
        }
    }
    if (sc_audiobuf_can_read(&ar->buf) < requested) {
        atomic_store(&reanchor, true);
        return;
    }
    int64_t next = now + output_us - first;
    int64_t prev = atomic_load(&phase);
    int64_t delta = next - prev;
    if (!atomic_exchange(&reanchor, false) && llabs(delta) < 50000)
        next = prev + CLAMP(delta / 10, -1000, 1000);
    atomic_store(&phase, next);
    atomic_store(&observed, now);
}

// Protect the next few seconds after a short outage. Decay slowly on recovery.
void mc_audio_reserve(struct sc_audio_regulator *ar, uint32_t missing,
                      uint32_t dropped, uint32_t written) {
    loss += missing;
    trims += dropped;
    since_adjust += written;
    // scrcpy measures occupancy just AFTER a packet is written. A goal
    // smaller than a normal packet drains the ring before the next batch.
    // Follow recurring mixer periods, ignoring isolated large reads.
    uint32_t rate = ar->sample_rate;
    uint32_t period = MIN(written, rate * 24 / 1000);
    if (period_samples && period >= rate / 100) {
        uint32_t typical = MIN(period, period_samples);
        largest_period = MAX(largest_period, typical);
        uint32_t needed = typical + rate * 12 / 1000;
        if (needed > nominal) {
            nominal = MIN(needed, rate * 36 / 1000);
            if (ar->target_buffering < nominal) {
                sc_mutex_lock(&ar->mutex);
                ar->target_buffering = nominal;
                sc_mutex_unlock(&ar->mutex);
            }
        }
    }
    period_samples = period;
    uint32_t max_reserve = MIN(nominal + ar->sample_rate / 80, ar->sample_rate * 56 / 1000);
    if (missing) {
        sc_mutex_lock(&ar->mutex);
        ar->target_buffering = MIN(max_reserve,
                                   ar->target_buffering + ar->sample_rate / 100);
        sc_mutex_unlock(&ar->mutex);
    }
    if (since_adjust >= ar->sample_rate) {
        since_adjust = 0;
        // A mixer can renegotiate its period after audio route changes.
        nominal = MAX(configured, largest_period ? largest_period + rate * 12 / 1000 : 0);
        largest_period = 0;
        // The oldest part of a persistent video delay can be covered by
        // gradually retaining more audio. Ignore still images and isolated spikes.
        int late = atomic_load(&late_us);
        if (sc_tick_now() - atomic_load(&last_video) > 150000) late = 0;
        if (late > 8000 && ar->target_buffering < max_reserve) {
            sc_mutex_lock(&ar->mutex);
            ar->target_buffering = MIN(max_reserve,
                                       ar->target_buffering + ar->sample_rate / 100);
            sc_mutex_unlock(&ar->mutex);
        } else if (!loss && late < 3000 && ar->target_buffering > nominal) {
            sc_mutex_lock(&ar->mutex);
            ar->target_buffering = MAX(nominal, ar->target_buffering - ar->sample_rate / 1000);
            sc_mutex_unlock(&ar->mutex);
        }
        LOGD("MC_AUDIO missing=%u trimmed=%u expired=%u", loss, trims, atomic_exchange(&deadline_trims,0));
        loss = trims = 0;
    }
}

sc_tick mc_video_due(sc_tick pts, sc_tick fallback, sc_tick now) {
    // Video regulator thread only.
    static int mode, fps;
    static struct mc_cadence pace;
    static bool silent;
    static int64_t offset, start, peak;
    static unsigned samples;
    if (!mode) {
        const char *s = getenv("MC_AV_OFFSET_MS");
        mode = s ? 1 : -1;
        offset = s ? (int64_t)CLAMP(atoi(s), -20, 20) * 1000 : 0;
        const char *rate = getenv("MC_VIDEO_HZ");
        fps = rate ? atoi(rate) : 60;
        silent = getenv("MC_NO_AUDIO") != NULL;
        start = now;
    }
    int64_t limit = (mapped && pts > 0) ? pts + atomic_load(&shift_us) + 90000 - clock_margin
                                        : now + 85000;
    if (mode < 0) return MIN(fallback, limit);
    int64_t last = atomic_load(&observed);
    int64_t audioPhase=atomic_load(&phase);
    struct mc_clock_reading reading;
    bool priming=false;
    if(atomic_load(&direct) && mc_pcm_read(&reading)){
        priming=!reading.observed && reading.queued>0;
        last=reading.observed;
        audioPhase=reading.phase-reading.scan;
        if (now-last>70000)last=0;
    }
    if (pts <= 0) return now;
    // If the first audio packet is waiting for its scheduled slot,
    // poll for the device clock instead of submitting an early picture.
    if (!silent && priming && now-start<86000)return MIN(limit,now+3000);
    if (!last && !silent && now - start < 42000) return MIN(fallback, limit);
    if (silent || !last || now - last > 120000) {
        int64_t ready=mc_schedule(&pace,pts,now,now,fps,0);
        return MIN(ready, limit);
    }
    int64_t due = pts + audioPhase + offset;
    static bool found;
    if (due - now > 95000 || now - due > 1500000) {
        if (!found) LOGD("MC_AV outside window: %" PRId64 "us", due - now);
        return now;
    }
    if (pts!=pace.pts && atomic_load(&direct)) mc_pcm_picture(pts,due-now);
    due=mc_schedule(&pace,pts,now,due,fps,1);
    if (!found) {
        LOGD("MC_AV audio clock, initial wait=%" PRId64 "us", due - now);
        found = true;
    }
    if (due <= now) {
        int64_t prev = atomic_exchange(&last_video, now);
        int late = now - prev < 100000 ? (int)MIN(100000, now - due) : 0;
        atomic_store(&late_us, (atomic_load(&late_us) * 15 + late) / 16);
        peak = MAX(peak, now - due);
        if (++samples == 30) {
            LOGD("MC_AV audio clock, peak late=%" PRId64 "us", peak);
            peak = samples = 0;
        }
    }
    return MIN(due, limit);
}
