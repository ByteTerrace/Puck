#pragma once
#include "bench.h"
typedef int64_t fixed;
typedef __int128 exact;
static inline fixed limit(exact x) {
    return x > INT64_MAX ? INT64_MAX : x < -INT64_MAX ? -INT64_MAX : (fixed)x;
}
// specification §2, as in bootstrap/Laws/M9/kernels.c (signed shifts are arithmetic)
static inline fixed times(fixed a, fixed b) {
    exact p = (exact)a*b;
    return limit((p + 32767 + ((p >> 16)&1)) >> 16);
}
static inline fixed random_fixed(void) {
    fixed x = (fixed)draw();
    return x == INT64_MIN ? 0 : x;
}
