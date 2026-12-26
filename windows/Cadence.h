// One scheduler per stream. All times are in microseconds. Never insert
// an artificial frame or keep sleeping for an old target after a pause.
#pragma once
#include <stdint.h>
#ifndef MC_VIEW_API
#define MC_VIEW_API static
#endif
struct mc_cadence {
    int64_t pts, due, last_now, floor, jitter;
    int fps, audio;
};
static int64_t mc_clamp_time(int64_t v,int64_t lo,int64_t hi) {
    return v<lo?lo:v>hi?hi:v;
}
// The clock target may vary with the audio callback. During steady motion
// steer towards that target rather than moving the full variation to video.
MC_VIEW_API int64_t mc_schedule(struct mc_cadence *p,int64_t pts,int64_t now,
                                int64_t target,int fps,int audio) {
    if (pts<=0 || fps<15 || fps>240) return target;
    if (pts==p->pts && p->audio==audio && p->fps==fps) return p->due;
    int64_t cycle=(1000000+fps/2)/fps;
    int64_t step=pts-p->pts, elapsed=now-p->last_now;
    int64_t lag=now-pts;
    int reset=!p->pts || p->audio!=audio || p->fps!=fps || elapsed>120000 ||
              step<=0 || step>cycle*3 || elapsed<0;
    if (reset) {
        p->floor=lag;
        p->jitter=500;
    } else {
        // Estimate the lower envelope of decode-ready times. Rise slowly:
        // a late delivery must not increase all following delays.
        int64_t err=elapsed-step;
        if (err<0) err=-err;
        p->jitter+=(mc_clamp_time(err,0,8000)-p->jitter)/10;
        p->floor+=mc_clamp_time(lag-p->floor,-50000,cycle/200);
    }
    if (!audio) {
        int64_t margin=mc_clamp_time(1000+2*p->jitter,1500,5500);
        target=reset?now:pts+p->floor+margin;
        target=mc_clamp_time(target,now,now+6000);
    }
    // Smooth a 90 -> 60 conversion as well as sub-millisecond audio jitter.
    // Respect genuinely skipped source frames and sparse updates.
    if (!reset && step*10>=cycle*5 && step*10<=cycle*15) {
        int64_t slot=p->due+cycle;
        int64_t change=mc_clamp_time((target-slot)/16,-350,350);
        int64_t radius=mc_clamp_time(cycle/3,1500,5600);
        int64_t proposed=mc_clamp_time(slot+change,target-radius,target+radius);
        target=audio?proposed:mc_clamp_time(proposed,now,now+6000);
    }
    p->pts=pts; p->due=target; p->last_now=now; p->fps=fps; p->audio=audio;
    return target;
}
