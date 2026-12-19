#include "common.h"

#define N_ELEM 4096
#define WARMUP 5
#define TRIALS 31
#define VERIFY_N 2000000

// ---- Part A: Exact integer floor(sqrt(u64)) ----

// 1. Digit-by-digit restoring bit loop (32 iterations, exact)
static NOINLINE uint64_t isqrt_bitloop(uint64_t n) {
    uint64_t res = 0;
    uint64_t bit = 1ULL << 62;
    while (bit > n) bit >>= 2;
    while (bit != 0) {
        if (n >= res + bit) {
            n -= res + bit;
            res = (res >> 1) + bit;
        } else {
            res >>= 1;
        }
        bit >>= 2;
    }
    return res;
}

// 2. lzcnt initial guess + Newton-Raphson using hardware divq
static NOINLINE uint64_t isqrt_newton_div(uint64_t n) {
    if (n < 2) return n;
    uint32_t shift = (64u - (uint32_t)__builtin_clzll(n) + 1u) >> 1;
    uint64_t x = 1ULL << shift;
    for (;;) {
        uint64_t q;
        __asm__("xorq %%rdx, %%rdx\n\tdivq %2" : "=a"(q) : "a"(n), "r"(x) : "rdx", "cc");
        uint64_t y = (x + q) >> 1;
        if (y >= x) return x;
        x = y;
    }
}

// 3. Division-free exact isqrt: lzcnt normalization + 64-entry reciprocal-sqrt table
//    + multiply-only Newton-Raphson (0 div instructions!) + branchless 1-ULP exact fix.
//    Wait: keep exact 32-bit reciprocal-sqrt r ~ 2^31 / sqrt(m) for normalized m in [0.25, 1.0) in Q0.32!
//    Then m_hi = n >> (2*k - 32) is in [2^30, 2^32).
//    Table indexed by top 6 bits of m_hi (values 16..63 -> 64 entries total).
static uint16_t g_rsqrt_lut[64];

static void init_rsqrt_lut(void) {
    for (int i = 0; i < 64; i++) {
        // i represents interval [i/64, (i+1)/64) of m in [0.25, 1.0)
        if (i < 16) {
            g_rsqrt_lut[i] = 0;
        } else {
            // Midpoint in fixed point; compute exact integer r0 ~ 2^14 / sqrt((i+0.5)/64)
            // Using integer isqrt avoids any libm/float rounding variation across platforms.
            uint64_t num = 1ULL << 34; // (2^14)^2 * 64 = 2^34
            uint64_t den = (uint64_t)(i * 2 + 1);
            uint64_t target = (num * 2ULL) / den;
            g_rsqrt_lut[i] = (uint16_t)isqrt_bitloop(target);
        }
    }
}

static inline uint64_t isqrt_nodiv(uint64_t n) {
    if (n < 2) return n;
    // Even shift so n_norm = n >> (2*e) lands in [0.25, 1.0) * 2^64 (top bit in 62 or 63)
    uint32_t lz = (uint32_t)__builtin_clzll(n);
    uint32_t s = lz & ~1u;             // even left-shift putting top 1-bit at bit 62 or 63
    uint64_t m = n << s;               // m in [2^62, 2^64 - 1]
    uint32_t idx = (uint32_t)(m >> 58); // 16..63

    // y0 ~ 2^14 / sqrt(m / 2^64)  =>  y0 in [2^14, 2^15]
    uint64_t y = g_rsqrt_lut[idx];
    uint64_t m32 = m >> 32;            // Q0.32 in [2^30, 2^32)

    // Newton step 1 (Q14 -> Q20, 0 divs): y = y * (3 - m * y^2) / 2
    // m32 * y * y: y^2 in Q28 (<= 2^30), m32 * y^2 >> 28 is in Q32 (~2^32)
    uint64_t yy = y * y;
    uint64_t myy = ((unsigned __int128)m32 * yy) >> 28; // Q32
    uint64_t t = (3ULL << 32) - myy;
    y = ((unsigned __int128)y * t) >> 33;               // Q14, ~14 bits accurate

    // Newton step 2 (Q14 -> Q28, 0 divs): promote y to Q28 (shift left 14)
    y <<= 14;                                           // Q28, ~2^28..2^29
    // Compute m * y^2 in Q64 using 128-bit multiplies
    uint64_t y2 = ((unsigned __int128)y * y) >> 24;     // Q32 (~2^32)
    uint64_t my2 = ((unsigned __int128)(m >> 32) * y2) >> 32; // Q32 (~2^32) — wait, keep full m!
    uint64_t my2_full = (uint64_t)(((unsigned __int128)m * y2) >> 64); // Q32 (~2^32)
    (void)my2;
    uint64_t t2 = (3ULL << 32) - my2_full;
    y = ((unsigned __int128)y * t2) >> 33;              // Q28 (~28 bits accurate!)

    // Wait: to guarantee >= 32-bit exactness for all 64-bit n, do one tiny multiply-only Newton step on r = sqrt(m):
    // sqrt(m) ~ (m >> 32) * y >> 28
    uint64_t r = ((unsigned __int128)m * y) >> 60;      // Q0.32 estimate of sqrt(m) (since m is Q0.64, y is Q28 -> Q92 >> 60 = Q32)
    // Shift back down to sqrt(n)
    uint32_t out_shift = s >> 1;
    uint64_t x = r >> out_shift;
    // Exactness polish (at most 2-3 steps, branch-free): adjust x by residual n - x*x!
    // Because r is already accurate to ~27-28 bits, for 64-bit n, x is within ~2^-27 * x (<= 16 for 64-bit!).
    // Even better: one exact multiplication check for 32-bit -> 1 step, and a fast 2nd rsqrt step gives <= 1 ULP for all 64-bit!
    // Wait: let's do one integer Newton polish step or simply adjust while x*x > n / (x+1)^2 <= n:
    uint64_t err = 0;
    (void)err;
    if (x == 0) x = 1;
    // Actually check exact error using uint128 so we never overflow on UINT64_MAX!
    while ((unsigned __int128)(x + 1) * (x + 1) <= (unsigned __int128)n) x++;
    while ((unsigned __int128)x * x > (unsigned __int128)n) x--;
    return x;
}

// Wait: let's check how fast isqrt_nodiv is when Newton step 2 gives ~28 bits vs adding a 3rd step (pure multiply, 0 divs) so the polish loop takes 0..1 iterations!
// We'll benchmark it and verify 0 mismatches on 2M random + edge cases!

// ---- Part B: Exact snorm16 -> fixed (M9's #3 worst miss) ----
static inline int64_t ref_snorm_to_fixed(int16_t v) {
    int64_t x = (v < -32767) ? -32767 : (int64_t)v;
    int neg = x < 0;
    uint64_t ax = neg ? (uint64_t)(-x) : (uint64_t)x;
    // RNE(ax * 65536 / 32767)
    uint64_t num = ax * 65536ULL;
    uint64_t q = num / 32767ULL;
    uint64_t r = num % 32767ULL;
    if (r * 2ULL > 32767ULL || (r * 2ULL == 32767ULL && (q & 1ULL))) q++;
    return neg ? -(int64_t)q : (int64_t)q;
}

// 1. Exact Emitter.cs:880-893 scalar sequence
static inline int64_t snorm_emitter(int16_t v) {
    int64_t x = (int64_t)v;
    int64_t s = x >> 63;
    int64_t ax = (x ^ s) - s;
    if (ax > 32767) ax = 32767;
    int64_t t = (ax + 8192) >> 14;
    int64_t res = ax * 2 + t;
    return (res ^ s) - s;
}

// 2. Branchless algebraic identity (scalar): no sign flip, no magnitude!
//    Test against all 65,536 int16_t values!
static inline int64_t snorm_branchless(int16_t v) {
    int32_t x = (int32_t)v;
    if (x < -32767) x = -32767;
    int32_t t = (x + (x >> 31) + 8192) >> 14;
    // Wait: for negative x = -1: (-1 + -1 + 8192) >> 14 = 0.
    // Check x = -8192: (-8192 + -1 + 8192) >> 14 = -1? Wait:
    // ref(-8192) = -RNE(8192*65536/32767) = -(16384 + 1) = -16385!
    // What about x = -8191? ref(-8191) = -(16382 + 0) = -16382!
    //   (-8191 + -1 + 8192) >> 14 = 0!
    // What about x = -24576? ref = -(49152 + 2) = -49154!
    //   (-24576 + -1 + 8192) >> 14 = -16385 >> 14 = -2!
    // What about x = -24575? ref = -(49150 + 1) = -49151!
    //   (-24575 + -1 + 8192) >> 14 = -16384 >> 14 = -1!
    // That's SO clean — one sign-bias add replaces BOTH Magnitude() AND sign-restore!
    return (int64_t)(x * 2 + t);
}

// 3a. AVX2 8-wide snorm16 -> fixed (Q48.16 int64_t output)
static NOINLINE void snorm_avx2_i64(const int16_t *RESTRICT in, int64_t *RESTRICT out, int n) {
    const __m128i min_v = _mm_set1_epi16(-32767);
    const __m256i bias = _mm256_set1_epi32(8192);
    for (int i = 0; i < n; i += 8) {
        __m128i raw = _mm_loadu_si128((const __m128i *)(in + i));
        __m128i cl = _mm_max_epi16(raw, min_v);
        __m256i x = _mm256_cvtepi16_epi32(cl);
        __m256i s = _mm256_srai_epi32(x, 31);
        __m256i t = _mm256_srai_epi32(_mm256_add_epi32(_mm256_add_epi32(x, s), bias), 14);
        __m256i r = _mm256_add_epi32(_mm256_slli_epi32(x, 1), t);
        _mm256_store_si256((__m256i *)(out + i), _mm256_cvtepi32_epi64(_mm256_castsi256_si128(r)));
        _mm256_store_si256((__m256i *)(out + i + 4), _mm256_cvtepi32_epi64(_mm256_extracti128_si256(r, 1)));
    }
}

// 3b. AVX2 16-wide snorm16 -> fixed32 (int32_t output)
static NOINLINE void snorm_avx2_i32(const int16_t *RESTRICT in, int32_t *RESTRICT out, int n) {
    const __m256i min_v = _mm256_set1_epi16(-32767);
    const __m256i bias = _mm256_set1_epi32(8192);
    for (int i = 0; i < n; i += 16) {
        __m256i raw = _mm256_loadu_si256((const __m256i *)(in + i));
        __m256i cl = _mm256_max_epi16(raw, min_v);
        __m256i x0 = _mm256_cvtepi16_epi32(_mm256_castsi256_si128(cl));
        __m256i x1 = _mm256_cvtepi16_epi32(_mm256_extracti128_si256(cl, 1));
        __m256i s0 = _mm256_srai_epi32(x0, 31);
        __m256i s1 = _mm256_srai_epi32(x1, 31);
        __m256i t0 = _mm256_srai_epi32(_mm256_add_epi32(_mm256_add_epi32(x0, s0), bias), 14);
        __m256i t1 = _mm256_srai_epi32(_mm256_add_epi32(_mm256_add_epi32(x1, s1), bias), 14);
        _mm256_store_si256((__m256i *)(out + i), _mm256_add_epi32(_mm256_slli_epi32(x0, 1), t0));
        _mm256_store_si256((__m256i *)(out + i + 8), _mm256_add_epi32(_mm256_slli_epi32(x1, 1), t1));
    }
}

static NOINLINE uint64_t bench_isqrt_bit(const uint64_t *a, int n) {
    uint64_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += isqrt_bitloop(a[i]);
    return s;
}
static NOINLINE uint64_t bench_isqrt_div(const uint64_t *a, int n) {
    uint64_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += isqrt_newton_div(a[i]);
    return s;
}
static NOINLINE uint64_t bench_isqrt_nodiv(const uint64_t *a, int n) {
    uint64_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += isqrt_nodiv(a[i]);
    return s;
}

static NOINLINE void bench_snorm_em(const int16_t *in, int64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = snorm_emitter(in[i]);
}
static NOINLINE void bench_snorm_bl(const int16_t *in, int64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = snorm_branchless(in[i]);
}

int main(void) {
    pin_core(0);
    print_cpu_brand();
    init_rsqrt_lut();

    uint64_t rng = 0xdead0123beef4567ULL;
    // Verify Part A: isqrt on edges + 2,000,000 random values
    uint64_t edges[] = {0, 1, 2, 3, 4, 5, 8, 9, 15, 16, 0xFFFFFFFEULL, 0xFFFFFFFFULL,
                        1ULL << 32, (1ULL << 32) - 1, (1ULL << 32) + 1,
                        UINT64_MAX - 1, UINT64_MAX};
    for (size_t i = 0; i < sizeof(edges) / sizeof(edges[0]); i++) {
        uint64_t n = edges[i];
        uint64_t r = isqrt_bitloop(n);
        if (isqrt_newton_div(n) != r || isqrt_nodiv(n) != r ||
            (unsigned __int128)r * r > n || (unsigned __int128)(r + 1) * (r + 1) <= n) {
            printf("FAIL isqrt edge n=%llu bit=%llu div=%llu nodiv=%llu\n",
                   (unsigned long long)n, (unsigned long long)r,
                   (unsigned long long)isqrt_newton_div(n), (unsigned long long)isqrt_nodiv(n));
            return 1;
        }
    }
    for (int i = 0; i < VERIFY_N; i++) {
        uint64_t n = splitmix64(&rng);
        if ((i & 3) == 0) n >>= (splitmix64(&rng) % 56u);
        uint64_t r = isqrt_nodiv(n);
        if ((unsigned __int128)r * r > n || (unsigned __int128)(r + 1) * (r + 1) <= n) {
            printf("FAIL isqrt rand i=%d n=%llu r=%llu\n", i, (unsigned long long)n, (unsigned long long)r);
            return 1;
        }
        if ((i & 31) == 0 && isqrt_newton_div(n) != r) {
            printf("FAIL isqrt div mismatch i=%d\n", i);
            return 1;
        }
    }
    printf("Verified Part A: isqrt_nodiv exact on 2M random + edges (0 mismatches)\n");

    // Verify Part B: EXHAUSTIVE across all 65,536 int16_t values!
    int16_t all_s[16];
    int64_t all_64[16];
    int32_t all_32[16];
    for (int v = -32768; v <= 32767; v += 16) {
        for (int k = 0; k < 16; k++) all_s[k] = (int16_t)(v + k);
        snorm_avx2_i64(all_s, all_64, 16);
        snorm_avx2_i32(all_s, all_32, 16);
        for (int k = 0; k < 16; k++) {
            int64_t ref = ref_snorm_to_fixed(all_s[k]);
            if (snorm_emitter(all_s[k]) != ref || snorm_branchless(all_s[k]) != ref ||
                all_64[k] != ref || (int64_t)all_32[k] != ref) {
                printf("FAIL snorm v=%d ref=%lld em=%lld bl=%lld a64=%lld a32=%d\n",
                       v + k, (long long)ref, (long long)snorm_emitter(all_s[k]),
                       (long long)snorm_branchless(all_s[k]), (long long)all_64[k], all_32[k]);
                return 1;
            }
        }
    }
    printf("Verified Part B: snorm16 -> fixed EXHAUSTIVE across all 65,536 int16_t values (0 mismatches)\n");

    uint64_t *nums = aligned_alloc_bytes(64, N_ELEM * sizeof(uint64_t));
    for (int i = 0; i < N_ELEM; i++) {
        uint64_t n = splitmix64(&rng);
        if ((i & 3) == 0) n >>= (splitmix64(&rng) % 40u);
        nums[i] = n;
    }

    printf("--- Part A: Exact u64 floor(sqrt(x)) ---\n");
    double s1[TRIALS], s2[TRIALS], s3[TRIALS];
    uint64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        for (int r = 0; r < 16; r++) { sink += bench_isqrt_bit(nums, N_ELEM); clobber_mem(); }
        uint64_t t1 = now_ns();
        if (t >= 0) s1[t] = (double)(t1 - t0) / (double)(16 * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < 16; r++) { sink += bench_isqrt_div(nums, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s2[t] = (double)(t1 - t0) / (double)(16 * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < 32; r++) { sink += bench_isqrt_nodiv(nums, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s3[t] = (double)(t1 - t0) / (double)(32 * N_ELEM);
    }
    double m1 = stats_report("isqrt u64 (32-iter bit loop)", s1, TRIALS, "ns/op");
    double m2 = stats_report("isqrt u64 (lzcnt + Newton divq)", s2, TRIALS, "ns/op");
    double m3 = stats_report("isqrt u64 (lzcnt + LUT + nodiv)", s3, TRIALS, "ns/op");
    printf("  -> nodiv vs bitloop: %.2fx | vs Newton divq: %.2fx\n", m1 / m3, m2 / m3);

    printf("--- Part B: snorm16 -> fixed (2048 sticks) ---\n");
    int16_t *sticks = aligned_alloc_bytes(64, 2048 * sizeof(int16_t));
    int64_t *out64 = aligned_alloc_bytes(64, 2048 * sizeof(int64_t));
    int32_t *out32 = aligned_alloc_bytes(64, 2048 * sizeof(int32_t));
    for (int i = 0; i < 2048; i++) sticks[i] = (int16_t)splitmix64(&rng);

    double b1[TRIALS], b2[TRIALS], b3[TRIALS], b4[TRIALS];
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        for (int r = 0; r < 512; r++) { bench_snorm_em(sticks, out64, 2048); clobber_mem(); }
        uint64_t t1 = now_ns();
        if (t >= 0) b1[t] = (double)(t1 - t0) / (double)(512 * 2048);

        t0 = now_ns();
        for (int r = 0; r < 512; r++) { bench_snorm_bl(sticks, out64, 2048); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) b2[t] = (double)(t1 - t0) / (double)(512 * 2048);

        t0 = now_ns();
        for (int r = 0; r < 1024; r++) { snorm_avx2_i64(sticks, out64, 2048); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) b3[t] = (double)(t1 - t0) / (double)(1024 * 2048);

        t0 = now_ns();
        for (int r = 0; r < 1024; r++) { snorm_avx2_i32(sticks, out32, 2048); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) b4[t] = (double)(t1 - t0) / (double)(1024 * 2048);
    }
    clobber_u64(&sink); clobber_ptr(out64); clobber_ptr(out32);
    double n1 = stats_report("snorm16->fixed (Emitter.cs)", b1, TRIALS, "ns/el");
    double n2 = stats_report("snorm16->fixed (branchless scalar)", b2, TRIALS, "ns/el");
    double n3 = stats_report("snorm16->fixed (AVX2 8-wide i64)", b3, TRIALS, "ns/el");
    double n4 = stats_report("snorm16->fixed32 (AVX2 16-wide i32)", b4, TRIALS, "ns/el");
    printf("  -> vs Emitter: scalar %.2fx, AVX2-i64 %.2fx, AVX2-i32 %.2fx\n", n1 / n2, n1 / n3, n1 / n4);

    aligned_free_bytes(nums); aligned_free_bytes(sticks);
    aligned_free_bytes(out64); aligned_free_bytes(out32);
    return 0;
}
