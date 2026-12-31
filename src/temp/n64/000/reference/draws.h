/* What the reference and the port ask the same questions with: numbers drawn from one word, and a digest of the
 * answers. probes.puck has the same, line for line. */
#include <stdint.h>
#include <stdio.h>
#include <string.h>

static uint32_t draw_state;
static uint32_t digest;
static int shows;

static void begin_case(uint32_t group, uint32_t n) { draw_state = group * 0x9E3779B1u + n * 0x85EBCA77u; }

static uint32_t draw(void) {
    uint32_t z = (draw_state += 0x9E3779B9u);
    z = (z ^ (z >> 16)) * 0x21F0AAADu;
    z = (z ^ (z >> 15)) * 0x735A2D97u;
    return z ^ (z >> 15);
}

static void fold(uint32_t w) {
    int i;
    if (shows) printf("%08x\n", w);
    for (i = 0; i < 4; i++) digest = (digest ^ ((w >> (i * 8)) & 255)) * 16777619u;
}

static uint32_t bits_of(float x) { uint32_t b; memcpy(&b, &x, 4); return b; }
static float float_of(uint32_t b) { float x; memcpy(&x, &b, 4); return x; }
static uint64_t bits_of_double(double x) { uint64_t b; memcpy(&b, &x, 8); return b; }
static double double_of(uint64_t b) { double x; memcpy(&x, &b, 8); return x; }

/* All that is no number is one. */
static void fold_float(float x) { fold(x != x ? 0x7FC00000u : bits_of(x)); }
static void fold_double(double x) {
    uint64_t b = x != x ? 0x7FF8000000000000ull : bits_of_double(x);
    fold((uint32_t)b);
    fold((uint32_t)(b >> 32));
}

static const uint32_t special[16] = {
    0x00000000, 0x80000000, 0x3F800000, 0xBF800000, 0x7F800000, 0xFF800000, 0x7FC00000, 0x00000001,
    0x807FFFFF, 0x00800000, 0x7F7FFFFF, 0x3F7FFFFF, 0x3F800001, 0x4B000000, 0xCF000000, 0x4EFFFFFF };

/* Any number: a special one, any bits, or one near [beside], where sums cancel and ties are made. */
static uint32_t draw_any(uint32_t beside) {
    uint32_t r = draw();
    uint32_t b = draw();
    switch (r & 7) {
    case 0: return special[b & 15];
    case 1: return beside ^ (b & 0x80000007u);
    case 2: return beside + (b & 0x07FFFFFFu) - 0x04000000u;
    case 3: return (b & 0xFFFF0000u);
    case 4: return (beside & 0x7F800000u) | (b & 0x807FFFFFu);
    default: return b;
    }
}
static uint64_t draw_any_double(uint64_t beside) {
    uint32_t r = draw();
    uint64_t b = draw();
    b |= (uint64_t)draw() << 32;
    switch (r & 7) {
    case 0: return bits_of_double((double)float_of(special[b & 15]));
    case 1: return beside ^ (b & 0x8000000000000007ull);
    case 2: return beside + (b & 0x00FFFFFFFFFFFFFFull) - 0x0080000000000000ull;
    case 3: return b & 0xFFFFFFFF00000000ull;
    case 4: return (beside & 0x7FF0000000000000ull) | (b & 0x800FFFFFFFFFFFFFull);
    default: return b;
    }
}

/* A number from -most to most in 2^20 steps, where [most] is a power of two. */
static float draw_within(float most) { return (float)((int32_t)draw() >> 11) * (most / 1048576.0f); }
