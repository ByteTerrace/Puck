// Each piece once as a plain loop (W undefined) and once by name, W bytes at a time. build.sh makes the forms.
#include "pieces.h"
#include <string.h>
#include <immintrin.h>
#define JOIN_(a, b) a##b
#define JOIN(a, b) JOIN_(a, b)
#define F(name) JOIN(name##_, FORM)
#define TEXT_(a) #a
#define TEXT(a) TEXT_(a)
static const int64_t MAX = INT64_MAX, WALL = 100ll << 16, PULL = 655, DRAG = 64225;   // 100, 0.01 and 0.98 in Q48.16

static const uint64_t P32_1 = 0x9e3779b1, P64_1 = 0x9e3779b185ebca87, P64_2 = 0xc2b2ae3d27d4eb4f, MX1 = 0x165667919e3779f9;
static const uint64_t START[8] = {0xc2b2ae3d, 0x9e3779b185ebca87, 0xc2b2ae3d27d4eb4f, 0x165667b19e3779f9, 0x85ebca77c2b2ae63, 0x85ebca77, 0x27d4eb2f165667c5, 0x9e3779b1};
static inline uint64_t word(const uint8_t *p) { uint64_t v; memcpy(&v, p, 8); return v; }
static uint64_t merge(const uint64_t *l, uint64_t sum, const uint8_t *k) {
    for (int i = 0; i < 4; i++) {
        unsigned __int128 p = (unsigned __int128)(l[2 * i] ^ word(k + 16 * i)) * (l[2 * i + 1] ^ word(k + 16 * i + 8));
        sum += (uint64_t)p ^ (uint64_t)(p >> 64);
    }
    sum = (sum ^ sum >> 37) * MX1;
    return sum ^ sum >> 32;
}
static void merged(const uint64_t *l, uint64_t out[2]) {
    out[0] = merge(l, 4096 * P64_1, secret + 11);
    out[1] = merge(l, ~(4096 * P64_2), secret + 117);
}

#ifndef W
// ---- plain loops, as their author would write them; the compiler may take them many at a time where the build lets it (auto)
static size_t F(line_end)(const uint8_t *text, size_t count, uint8_t stop) {
    if (count > UINT32_MAX) return SIZE_MAX;
    for (size_t i = 0; i < count; i++) if (text[i] == stop) return i;
    return count;
}
#define padded_plain line_end_plain
#define padded_auto line_end_auto
static inline uint8_t digit(uint8_t c) { return c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : 255; }
static int F(unhex)(uint8_t *restrict out, const uint8_t *restrict text) {
    uint8_t bad = 0;
    for (int i = 0; i < 32; i++) {
        uint8_t h = digit(text[2 * i]), l = digit(text[2 * i + 1]);
        bad |= h | l;
        out[i] = (uint8_t)(h << 4 | l);
    }
    return bad < 16;
}
static size_t F(below)(uint32_t *restrict out, size_t room, const uint32_t *restrict list, size_t count, uint32_t limit) {
    if (count > UINT32_MAX) return SIZE_MAX;
    size_t n = 0;
    for (size_t i = 0; i < count; i++) if (list[i] < limit) {
        if (n == room) return SIZE_MAX;
        out[n++] = list[i];
    }
    return n;
}
static size_t F(scratch)(uint32_t *restrict out, const uint32_t *restrict list, size_t count, uint32_t limit) {
    size_t n = 0;
    for (size_t i = 0; i < count; i++) { out[n] = list[i]; n += list[i] < limit; }
    return n;
}
static void F(step)(uint8_t *restrict now, const uint8_t *restrict was) {
    for (int y = 1; y < HIGH - 1; y++) {
        const uint8_t *up = was + (y - 1) * WIDE, *here = up + WIDE, *down = here + WIDE;
        uint8_t *to = now + y * WIDE;
        for (int x = 1; x < WIDE - 1; x++) {
            uint8_t n = up[x - 1] + up[x] + up[x + 1] + here[x - 1] + here[x + 1] + down[x - 1] + down[x] + down[x + 1];
            to[x] = (n | here[x]) == 3;
        }
    }
}
static inline int64_t add(int64_t a, int64_t b) {
    int64_t s = (int64_t)((uint64_t)a + (uint64_t)b);
    s = ((a ^ s) & (b ^ s)) < 0 ? (a < 0 ? -MAX : MAX) : s;
    return s < -MAX ? -MAX : s;
}
static inline int64_t dragged(int64_t v) { __int128 p = (__int128)v * DRAG; return (int64_t)((p + 0x7fff + ((p >> 16) & 1)) >> 16); }
#define BODY(name, DRAGGED) \
static void F(name)(int64_t *restrict x, int64_t *restrict y, int64_t *restrict vx, int64_t *restrict vy) { \
    for (int i = 0; i < BODIES; i++) { \
        int64_t a = DRAGGED(vx[i]), b = add(DRAGGED(vy[i]), -PULL), p = add(x[i], a), q = add(y[i], b); \
        vx[i] = p > WALL || p < -WALL ? -a : a; \
        vy[i] = q > WALL || q < -WALL ? -b : b; \
        x[i] = p > WALL ? WALL : p < -WALL ? -WALL : p; \
        y[i] = q > WALL ? WALL : q < -WALL ? -WALL : q; \
    } }
#define SAME(v) (v)
BODY(move, SAME)
BODY(drag, dragged)
static void stripe(uint64_t *restrict l, const uint8_t *restrict d, const uint8_t *restrict k) {
    for (int i = 0; i < 8; i++) {
        uint64_t v = word(d + 8 * i), m = v ^ word(k + 8 * i);
        l[i] += word(d + 8 * (i ^ 1)) + (m & 0xffffffff) * (m >> 32);
    }
}
static void F(page)(const uint8_t *p, uint64_t out[2]) {
    uint64_t l[8];
    memcpy(l, START, 64);
    for (int s = 0; s < 63; s++) {
        stripe(l, p + 64 * s, secret + 8 * (s & 15));
        if ((s & 15) == 15) for (int i = 0; i < 8; i++) l[i] = (l[i] ^ l[i] >> 47 ^ word(secret + 128 + 8 * i)) * P32_1;
    }
    stripe(l, p + 4032, secret + 121);
    merged(l, out);
}
#else
// ---- by name: one line of intrinsics for one operation of the language
#if W == 32
typedef __m256i V;
#define OP(name) _mm256_##name
#define WHOLE(name) _mm256_##name##_si256
#define BITS8(v) (uint32_t)_mm256_movemask_epi8(v)
#else
typedef __m128i V;
#define OP(name) _mm_##name
#define WHOLE(name) _mm_##name##_si128
#define BITS8(v) (uint32_t)_mm_movemask_epi8(v)
#endif
static inline V load(const void *p) { return WHOLE(loadu)((const V *)p); }
static inline void store(void *p, V v) { WHOLE(storeu)((V *)p, v); }
static inline V choose(V m, V a, V b) { return OP(blendv_epi8)(b, a, m); }

// "as many lanes as the view has, and zeros": reads no byte past the end
static __attribute__((noinline)) V load_part(const uint8_t *p, size_t n) {
    _Alignas(W) uint8_t t[W];
    store(t, WHOLE(setzero)());
    if (n >= 16) { __m128i a = _mm_loadu_si128((const __m128i *)p), b = _mm_loadu_si128((const __m128i *)(p + n - 16)); _mm_storeu_si128((__m128i *)(t + n - 16), b); _mm_storeu_si128((__m128i *)t, a); }
    else if (n >= 8) { uint64_t a = word(p), b = word(p + n - 8); memcpy(t + n - 8, &b, 8); memcpy(t, &a, 8); }
    else if (n >= 4) { uint32_t a, b; memcpy(&a, p, 4); memcpy(&b, p + n - 4, 4); memcpy(t + n - 4, &b, 4); memcpy(t, &a, 4); }
    else if (n) { uint8_t a = p[0], b = p[n / 2], c = p[n - 1]; t[n - 1] = c; t[n / 2] = b; t[0] = a; }
    return load(t);
}
static inline size_t find(const uint8_t *text, size_t count, uint8_t stop, int pad) {
    if (count > UINT32_MAX) return SIZE_MAX;
    V want = OP(set1_epi8)((char)stop);
    size_t i = 0;
    for (; i + W <= count; i += W) {
        uint32_t hit = BITS8(OP(cmpeq_epi8)(load(text + i), want));
        if (hit) return i + (size_t)__builtin_ctz(hit);
    }
    if (!pad) {
        for (; i < count; i++) if (text[i] == stop) return i;
        return count;
    }
    if (i == count) return count;
    uint32_t hit = BITS8(OP(cmpeq_epi8)(load_part(text + i, count - i), want));
    size_t at = i + (hit ? (size_t)__builtin_ctz(hit) : W);
    return at < count ? at : count;
}
static size_t F(line_end)(const uint8_t *p, size_t n, uint8_t stop) { return find(p, n, stop, 0); }
static size_t F(padded)(const uint8_t *p, size_t n, uint8_t stop) { return find(p, n, stop, 1); }
static inline V digits(V c) {
    V d = OP(sub_epi8)(c, OP(set1_epi8)('0')), a = OP(sub_epi8)(c, OP(set1_epi8)('a'));
    V number = OP(cmpeq_epi8)(OP(min_epu8)(d, OP(set1_epi8)(9)), d), letter = OP(cmpeq_epi8)(OP(min_epu8)(a, OP(set1_epi8)(5)), a);
    V fallback = choose(letter, OP(add_epi8)(a, OP(set1_epi8)(10)), OP(set1_epi8)(-1));
    return choose(number, d, fallback);
}
static inline V low_bytes(V a, V b) {   // every other byte of two vectors
#if W == 32
    return _mm256_permute4x64_epi64(_mm256_packus_epi16(a, b), 0xd8);
#else
    return _mm_packus_epi16(a, b);
#endif
}
static int F(unhex)(uint8_t *out, const uint8_t *text) {
    V low = OP(set1_epi16)(255), bad = WHOLE(setzero)();
    for (int i = 0; i < 64; i += 2 * W) {
        V a = load(text + i), b = load(text + i + W);
        V high = digits(low_bytes(WHOLE(and)(a, low), WHOLE(and)(b, low)));
        V rest = digits(low_bytes(OP(srli_epi16)(a, 8), OP(srli_epi16)(b, 8)));
        bad = WHOLE(or)(bad, WHOLE(or)(high, rest));
        store(out + i / 2, WHOLE(or)(WHOLE(and)(OP(slli_epi16)(high, 4), OP(set1_epi8)((char)0xf0)), rest));
    }
    return !BITS8(bad); // every digit is 0..15 or 255
}
#if W == 32
#define N32 8
#define BITS32(v) (uint32_t)_mm256_movemask_ps(_mm256_castsi256_ps(v))
#define INDEX _mm256_setr_epi32(0, 1, 2, 3, 4, 5, 6, 7)
#ifdef V4
static inline V pack(V v, uint32_t bits) { return _mm256_maskz_compress_epi32((__mmask8)bits, v); }
#else
static uint64_t order[256];
__attribute__((constructor)) static void orders(void) {
    for (int m = 0; m < 256; m++) {
        int n = 0;
        for (int i = 0; i < 8; i++) if (m >> i & 1) order[m] |= (uint64_t)i << (8 * n++);
    }
}
static inline V pack(V v, uint32_t bits) {
    return _mm256_permutevar8x32_epi32(v, _mm256_cvtepu8_epi32(_mm_loadl_epi64((const __m128i *)&order[bits])));
}
#endif
#else
#define N32 4
#define BITS32(v) (uint32_t)_mm_movemask_ps(_mm_castsi128_ps(v))
#define INDEX _mm_setr_epi32(0, 1, 2, 3)
static uint8_t order[16][16];
__attribute__((constructor)) static void orders(void) {
    for (int m = 0; m < 16; m++) {
        int n = 0;
        for (int i = 0; i < 4; i++) if (m >> i & 1)
            for (int b = 0; b < 4; b++) order[m][n++] = (uint8_t)(4 * i + b);
    }
}
static inline V pack(V v, uint32_t bits) { return _mm_shuffle_epi8(v, load(order[bits])); }
#endif
static inline size_t filter(uint32_t *out, size_t room, const uint32_t *list, size_t count, uint32_t limit, int scratch) {
    if (count > UINT32_MAX) return SIZE_MAX;
    size_t n = 0, i = 0;
    V least = OP(set1_epi32)((int)limit);
    for (; i + N32 <= count; i += N32) {
        V v = load(list + i);
        uint32_t low = ~BITS32(OP(cmpeq_epi32)(OP(max_epu32)(v, least), v)) & ((1u << N32) - 1);
        int k = __builtin_popcount(low);
        if (scratch) store(out + n, pack(v, low));
        else {
            if ((size_t)k > room - n) break;
#ifdef V4
            // Compress to a register, then write just its prefix. GCC 13 keeps vpmaskmovd
            // for the AVX2 intrinsic below even on v4.
            _mm256_mask_storeu_epi32(out + n, (__mmask8)((1u << k) - 1), pack(v, low));
#else
            OP(maskstore_epi32)((int *)(out + n), OP(cmpgt_epi32)(OP(set1_epi32)(k), INDEX), pack(v, low));
#endif
        }
        n += (size_t)k;
    }
    for (; i < count; i++) {
        if (scratch) { out[n] = list[i]; n += list[i] < limit; }
        else if (list[i] < limit) {
            if (n == room) return SIZE_MAX;
            out[n++] = list[i];
        }
    }
    return n;
}
static size_t F(below)(uint32_t *out, size_t room, const uint32_t *list, size_t count, uint32_t limit) {
    return filter(out, room, list, count, limit, 0);
}
static size_t F(scratch)(uint32_t *out, const uint32_t *list, size_t count, uint32_t limit) {
    return filter(out, count, list, count, limit, 1);
}
static void F(step)(uint8_t *now, const uint8_t *was) {
    V three = OP(set1_epi8)(3), one = OP(set1_epi8)(1);
    for (int y = 1; y < HIGH - 1; y++) {
        const uint8_t *up = was + (y - 1) * WIDE, *here = up + WIDE, *down = here + WIDE;
        uint8_t *to = now + y * WIDE;
        for (int x = 1; x < WIDE - 1; x += W) {
            V a = OP(add_epi8)(OP(add_epi8)(load(up + x - 1), load(up + x)), load(up + x + 1));
            V c = OP(add_epi8)(OP(add_epi8)(load(down + x - 1), load(down + x)), load(down + x + 1));
            V n = OP(add_epi8)(OP(add_epi8)(a, c), OP(add_epi8)(load(here + x - 1), load(here + x + 1)));
            store(to + x, WHOLE(and)(OP(cmpeq_epi8)(WHOLE(or)(n, load(here + x)), three), one));
        }
    }
}
static inline V sat(V a, V b) {
    V most = OP(set1_epi64x)(MAX), least = OP(set1_epi64x)(INT64_MIN), s = OP(add_epi64)(a, b);
    V over = WHOLE(and)(WHOLE(xor)(a, s), WHOLE(xor)(b, s)), limit = OP(add_epi64)(OP(srli_epi64)(a, 63), most);
#if W == 32
    V r = _mm256_castpd_si256(_mm256_blendv_pd(_mm256_castsi256_pd(s), _mm256_castsi256_pd(limit), _mm256_castsi256_pd(over)));
#else
    V r = _mm_castpd_si128(_mm_blendv_pd(_mm_castsi128_pd(s), _mm_castsi128_pd(limit), _mm_castsi128_pd(over)));
#endif
    return OP(sub_epi64)(r, OP(cmpeq_epi64)(r, least));
}
// Exact for a factor from 0 to 1 and any fixed: Codex, design/instructions/codex.md 3
static inline V dragged(V v) {
    V k = OP(set1_epi64x)(DRAG), high = OP(slli_epi64)(OP(mul_epi32)(OP(srli_epi64)(v, 32), k), 16), p = OP(mul_epu32)(v, k);
    V odd = WHOLE(and)(OP(srli_epi64)(p, 16), OP(set1_epi64x)(1));
    return OP(add_epi64)(high, OP(srli_epi64)(OP(add_epi64)(OP(add_epi64)(p, OP(set1_epi64x)(0x7fff)), odd), 16));
}
static inline void bounce(int64_t *at, int64_t *speed, V v) {
    V wall = OP(set1_epi64x)(WALL), other = OP(set1_epi64x)(-WALL), p = sat(load(at), v);
    V right = OP(cmpgt_epi64)(p, wall), left = OP(cmpgt_epi64)(other, p);
    store(speed, choose(WHOLE(or)(right, left), OP(sub_epi64)(WHOLE(setzero)(), v), v));
    store(at, choose(right, wall, choose(left, other, p)));
}
#define BODY(name, DRAGGED) \
static void F(name)(int64_t *x, int64_t *y, int64_t *vx, int64_t *vy) { \
    for (int i = 0; i < BODIES; i += W / 8) { \
        bounce(x + i, vx + i, DRAGGED(load(vx + i))); \
        bounce(y + i, vy + i, sat(DRAGGED(load(vy + i)), OP(set1_epi64x)(-PULL))); \
    } }
#define SAME(v) (v)
BODY(move, SAME)
BODY(drag, dragged)
static inline V cross(V sum, V d, V k) {
    V m = WHOLE(xor)(d, k);
    return OP(add_epi64)(OP(add_epi64)(sum, OP(shuffle_epi32)(d, 0x4e)), OP(mul_epu32)(m, OP(srli_epi64)(m, 32)));
}
static void F(page)(const uint8_t *p, uint64_t out[2]) {
    enum { N = 64 / W };
    V l[N], prime = OP(set1_epi64x)((int64_t)P32_1);
    for (int i = 0; i < N; i++) l[i] = load((const uint8_t *)START + W * i);
    for (int s = 0; s < 63; s++) {
        for (int i = 0; i < N; i++) l[i] = cross(l[i], load(p + 64 * s + W * i), load(secret + 8 * (s & 15) + W * i));
        if ((s & 15) == 15) for (int i = 0; i < N; i++) {
            V m = WHOLE(xor)(WHOLE(xor)(l[i], OP(srli_epi64)(l[i], 47)), load(secret + 128 + W * i));
            l[i] = OP(add_epi64)(OP(mul_epu32)(m, prime), OP(slli_epi64)(OP(mul_epu32)(OP(srli_epi64)(m, 32), prime), 32));
        }
    }
    for (int i = 0; i < N; i++) l[i] = cross(l[i], load(p + 4032 + W * i), load(secret + 121 + W * i));
    uint64_t lanes[8];
    for (int i = 0; i < N; i++) store((uint8_t *)lanes + W * i, l[i]);
    merged(lanes, out);
}
#endif
const Form JOIN(form_, FORM) = {TEXT(FORM), F(line_end), F(padded), F(unhex), F(below), F(scratch), F(step), F(move), F(drag), F(page)};
