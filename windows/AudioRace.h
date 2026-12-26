#pragma once
#include <stdbool.h>
#include <stdint.h>

// The primary is ordered. Opportunistic copies must link to the last
// committed block. A copy can arrive early, late, twice or never.
static inline bool mc_will_play(int64_t last,int64_t pts,bool mirror,int64_t previous) {
    if(pts<=0)return !mirror;
    return pts>last && (!mirror || previous==last);
}
