#include "Continuity.h"
#include <stdio.h>
#include <math.h>

int main(void) {
    struct mc_continuity s = {0};
    float pcm[960], before[960];
    for (unsigned j = 0; j < 12; ++j) {
        for (unsigned i = 0; i < 480; ++i) {
            float x = ((int)((j * 480 + i) % 240) - 120) / 128.0f;
            pcm[2*i] = x; pcm[2*i+1] = -x;
        }
        memcpy(before, pcm, sizeof(pcm));
        mc_bridge(&s, pcm, 480, 480);
        if (memcmp(pcm, before, sizeof(pcm))) return 1;
    }
    for (unsigned j = 0; j < 3; ++j) {
        memset(pcm, 0, sizeof(pcm));
        mc_bridge(&s, pcm, 0, 480);
        float energy = 0;
        for (unsigned i = 0; i < 480; ++i) {
            if (pcm[2*i] != -pcm[2*i+1] || fabsf(pcm[2*i]) > 1) return 2;
            energy += pcm[2*i] * pcm[2*i];
        }
        if (energy < 20) return 3;
    }
    memcpy(pcm, before, sizeof(pcm));
    mc_bridge(&s, pcm, 480, 480);
    if (memcmp(pcm + 192, before + 192, sizeof(pcm) - 192*sizeof(float))) return 4;
    for (unsigned i = 0; i < 8; ++i) mc_bridge(&s, pcm, 0, 480);
    for (unsigned i = 0; i < 960; ++i) if (pcm[i]) return 5;
    struct mc_continuity split=s;
    memcpy(pcm,before,sizeof(pcm));
    mc_bridge(&s,pcm,480,480);
    mc_bridge(&split,before,37,37);
    mc_bridge(&split,before+74,443,443);
    if(memcmp(pcm,before,sizeof(pcm)))return 6;
    puts("PASS stereo return ramp across a 37-sample callback boundary");
    puts("PASS native PCM identity, 30 ms outage, stereo phase, crossfade, long outage fade");
    return 0;
}
