// Shared by viewer.exe and the ADB player. One 48 kHz stereo stream per process.
#pragma once
#include <stdint.h>
#ifdef MC_AUDIO_BUILD
#define MC_AUDIO_API __declspec(dllexport)
#else
#define MC_AUDIO_API __declspec(dllimport)
#endif
struct mc_clock_reading {
    int64_t phase, observed, delay, sample_at;
    int period, gaps, missing, dropped, recoveries, overruns, corrections, queued, scan, exclusive;
};
// Called and reverted on the same input worker, never the UI or GPU thread.
MC_AUDIO_API void *mc_pcm_worker(void);
MC_AUDIO_API void mc_pcm_done(void *handle);
MC_AUDIO_API int mc_pcm_open(int margin_ms, int offset_ms);
MC_AUDIO_API int mc_pcm_push(const int16_t *samples, int frames, int64_t pts, int64_t age);
MC_AUDIO_API void mc_pcm_timing(int64_t *fields);
MC_AUDIO_API int mc_pcm_gap_us(void);
MC_AUDIO_API int mc_pcm_read(struct mc_clock_reading *out);
MC_AUDIO_API void mc_pcm_picture(int64_t pts, int64_t lead_us);
MC_AUDIO_API void mc_pcm_close(void);
