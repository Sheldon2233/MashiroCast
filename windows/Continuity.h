// Short outage concealment for a 48 kHz stereo float playback callback.
// No allocation, blocking or change to the live PCM outside a recovery.
#pragma once
#include <stdint.h>
#include <string.h>

struct mc_continuity {
    float tail[2048][2];
    unsigned cursor, length, gap, period, blend, recovering;
};

// Find a common stereo period (4-20 ms) ending at a similar waveform.
// A coarse search plus a local refinement keeps callback work bounded.
static unsigned mc_period(const struct mc_continuity *s) {
    if (s->length < 288) return 0;
    unsigned end = s->length < 1056 ? s->length - 96 : 960;
    unsigned best = 192, start = 192;
    for (unsigned step = 4; step; step /= 4) {
        float error = 1e30f;
        for (unsigned d = start; d <= end; d += step) {
            float sum = 0;
            for (unsigned i = 1; i <= 96; i += step) {
                const float *a = s->tail[(s->cursor - i) & 2047];
                const float *b = s->tail[(s->cursor - i - d) & 2047];
                float l = a[0] - b[0], r = a[1] - b[1];
                sum += l*l + r*r;
            }
            if (sum < error) {error = sum; best = d;}
        }
        start = best > 195 ? best - 3 : 192;
        if (end > best + 3) end = best + 3;
    }
    return best;
}

static void mc_bridge(struct mc_continuity *s, float *out, unsigned live, unsigned frames) {
    // Blend back into real samples over 2 ms. Never drop the returning block.
    if (s->gap && live) {
        s->recovering=s->gap;
        s->gap=0;
        s->blend=0;
    }
    if (s->recovering && live) {
        // Even when a short callback straddles the boundary, keep both
        // channels on the exact same 96-sample return ramp.
        unsigned base=s->cursor-s->blend;
        for (unsigned i = 0; i < live && s->blend < 96; ++i) {
            unsigned n=s->recovering+s->blend;
            unsigned at=s->period ? (base-s->period+n%s->period)&2047 : 0;
            float level=!s->period || n>=2400 ? 0.0f
                       : n<720 ? 1.0f : (2400-n)/1680.0f;
            float alpha=++s->blend/96.0f;
            for (unsigned c=0;c<2;++c)
                out[2*i+c]=out[2*i+c]*alpha+s->tail[at][c]*level*(1-alpha);
        }
        if(s->blend==96)s->recovering=0;
    }
    for (unsigned i = 0; i < live; ++i) {
        memcpy(s->tail[s->cursor], out + 2*i, sizeof(s->tail[0]));
        s->cursor = (s->cursor + 1) & 2047;
        if (s->length < 2048) ++s->length;
    }
    if (live == frames) return;
    if (!s->gap) {s->period = mc_period(s); s->blend = 0;}
    // Retain energy for 15 ms, fade out by 50 ms. Never loop a stale sound.
    for (unsigned i = live; i < frames; ++i) {
        unsigned at = s->period ? (s->cursor - s->period + s->gap % s->period) & 2047 : 0;
        float level = !s->period || s->gap >= 2400 ? 0.0f
                    : s->gap < 720 ? 1.0f : (2400 - s->gap) / 1680.0f;
        for (unsigned c = 0; c < 2; ++c) out[2*i+c] = s->tail[at][c] * level;
        if (s->gap < 2400) ++s->gap;
    }
}
