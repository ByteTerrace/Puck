// M9. The integer subset of ABI §1 matches System V, with frame pointers and no red zone.
// Arithmetic §2. Inputs are valid fixed values, in particular never INT64_MIN.
#include <stdint.h>
#include <immintrin.h>
typedef int64_t fixed;
typedef uint64_t word;
typedef unsigned __int128 wide;
enum { batch = 2048 };

static fixed clamp(fixed a, fixed lo, fixed hi) {
    return a < lo ? lo : a > hi ? hi : a;
}

static fixed sat(__int128 a) {
    return a > INT64_MAX ? INT64_MAX : a < -INT64_MAX ? -INT64_MAX : (fixed)a;
}

static fixed plus(fixed a, fixed b) {
    return sat((__int128)a + b);
}

static fixed times(fixed a, fixed b) {
    __int128 p = (__int128)a * b;
    // Add half less one, plus one if the floor is odd. Clang shifts signed values arithmetically.
    return sat((p + 32767 + ((p >> 16) & 1)) >> 16);
}

static fixed quotient(fixed a, fixed b) {
    word x = a < 0 ? -a : a, d = b < 0 ? -b : b; // d != 0
    word hi = x >> 48, lo = x << 16;
    word q, r;
    // A wider quotient saturates. Use the x86 128/64 operation directly to avoid __udivti3.
    if (hi >= d) q = INT64_MAX;
    else {
        __asm__("divq %4" : "=a"(q), "=d"(r) : "a"(lo), "d"(hi), "r"(d) : "cc");
        if (q >= INT64_MAX) q = INT64_MAX;
        else q += 2*r > d || (2*r == d && (q & 1));
    }
    return (a < 0) != (b < 0) ? -(fixed)q : (fixed)q;
}

static fixed axis(int16_t v) {
    // 32767 is odd, so there is no halfway case.
    int x = v == -32768 ? -32767 : v;
    return x < 0 ? -((-x * 65536 + 16383) / 32767) : (x * 65536 + 16383) / 32767;
}

void add_all(const fixed *p, fixed *out) {
    for (int i = 0; i < batch; ++i) out[i] = plus(p[2*i], p[2*i+1]);
}
void mul_all(const fixed *p, fixed *out) {
    for (int i = 0; i < batch; ++i) out[i] = times(p[2*i], p[2*i+1]);
}
void div_all(const fixed *p, fixed *out) {
    for (int i = 0; i < batch; ++i) out[i] = quotient(p[2*i], p[2*i+1]);
}
void clamp_all(const fixed *p, fixed *out) {
    for (int i = 0; i < batch; ++i) out[i] = clamp(p[3*i], p[3*i+1], p[3*i+2]);
}
void snorm_all(const int16_t *p, fixed *out) {
    for (int i = 0; i < batch; ++i) out[i] = axis(p[i]);
}

// worlds/slice/slice.puck, one real call per tick as at the module boundary.
typedef struct { word tick; const void *world; uint32_t reads, writes; const int16_t *stick; } Env;
__attribute__((noinline)) static void tick(fixed *self, const Env *env) {
    for (int i = 0; i < 2; ++i) {
        fixed v = self[2+i];
        fixed next = plus(plus(times(v, 58982), times(axis(env->stick[i]), 262)), -clamp(v, -1, 1));
        self[2+i] = next;
        self[i] = clamp(plus(self[i], next), -65536, 65536);
    }
}
void ticks(fixed *self, const Env *env) {
    for (int i = 0; i < batch; ++i) tick(self, env);
}

// Same three workloads as engine.puck.
typedef struct { uint32_t flags, value, step; } Item;
void update(Item *items) {
    for (int i = 0; i < 2048; ++i)
        if (items[i].flags & 1) items[i].value += items[i].step;
}

word parse(const uint8_t *p, word n) {
    word at = 0, sum = 0;
    for (unsigned i = 0; i < 1024; ++i) {
        if (at >= n) return sum;
        word size = p[at++];
        if (size < 2 || size > n - at) return UINT64_MAX;
        sum += p[at] + 256u*p[at+1];
        at += size;
    }
    return sum;
}

void matrix(const fixed *in, fixed *out) {
    for (int i = 0; i < 256; ++i) {
        const fixed *a = in + 8*i, *b = a + 4;
        out[4*i]   = plus(times(a[0], b[0]), times(a[1], b[2]));
        out[4*i+1] = plus(times(a[0], b[1]), times(a[1], b[3]));
        out[4*i+2] = plus(times(a[2], b[0]), times(a[3], b[2]));
        out[4*i+3] = plus(times(a[2], b[1]), times(a[3], b[3]));
    }
}

#include "sha.h"
#include "p384.h"
#include "xxh3.h"
