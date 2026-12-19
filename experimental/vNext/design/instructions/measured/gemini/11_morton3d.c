#include "common.h"

#define N_ELEM 4096
#define WARMUP 5
#define TRIALS 31
#define VERIFY_N 2000000

// 1. Plain 21-bit loop
static inline uint64_t part1by2_loop(uint32_t x) {
    uint64_t out = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < 21; i++) {
        out |= ((uint64_t)((x >> i) & 1u)) << (3u * i);
    }
    return out;
}

static inline uint64_t morton3d_loop(uint32_t x, uint32_t y, uint32_t z) {
    return part1by2_loop(x) | (part1by2_loop(y) << 1) | (part1by2_loop(z) << 2);
}

// 2. Magic-bits shift-and-mask (portable scalar)
static inline uint64_t part1by2_magic(uint32_t x) {
    uint64_t v = x & 0x1fffffULL;
    v = (v | (v << 32)) & 0x1f00000000ffffULL;
    v = (v | (v << 16)) & 0x1f0000ff0000ffULL;
    v = (v | (v << 8))  & 0x100f00f00f00f00fULL;
    v = (v | (v << 4))  & 0x10c30c30c30c30c3ULL;
    v = (v | (v << 2))  & 0x1249249249249249ULL;
    return v;
}

static inline uint64_t morton3d_magic(uint32_t x, uint32_t y, uint32_t z) {
    return part1by2_magic(x) | (part1by2_magic(y) << 1) | (part1by2_magic(z) << 2);
}

// 3. Hardware pdep (fast on Zen 3+/Intel Haswell+, microcode trap on Steam Deck Zen 2!)
static inline uint64_t morton3d_pdep(uint32_t x, uint32_t y, uint32_t z) {
    const uint64_t mx = 0x1249249249249249ULL;
    const uint64_t my = 0x2492492492492492ULL;
    const uint64_t mz = 0x4924924924924924ULL;
    return _pdep_u64(x, mx) | _pdep_u64(y, my) | _pdep_u64(z, mz);
}

// 4. 256-entry L1 LUT (1 KiB table, 3 lookups per axis = 9 tiny loads, zero BMI2!)
static alignas(64) uint32_t g_lut[256];

static void init_lut(void) {
    for (uint32_t i = 0; i < 256; i++) {
        uint32_t v = 0;
        for (uint32_t b = 0; b < 8; b++) {
            v |= ((i >> b) & 1u) << (3u * b);
        }
        g_lut[i] = v;
    }
}

static inline uint64_t part1by2_lut(uint32_t x) {
    return (uint64_t)g_lut[x & 0xFFu] |
           ((uint64_t)g_lut[(x >> 8) & 0xFFu] << 24) |
           ((uint64_t)g_lut[(x >> 16) & 0x1Fu] << 48);
}

static inline uint64_t morton3d_lut(uint32_t x, uint32_t y, uint32_t z) {
    return part1by2_lut(x) | (part1by2_lut(y) << 1) | (part1by2_lut(z) << 2);
}

// 5. AVX2 4-wide nibble vpshufb dilation (zero memory loads, works on ALL 5 machines!)
// Each 4-bit nibble dilates to 10 bits (bits 0,3,6,9). Split into low byte (bits 0..7) and high byte (bits 8..9).
static inline __m256i avx2_dilate_21(__m256i v) {
    const __m256i lo_lut = _mm256_setr_epi8(
        0x00, 0x01, 0x08, 0x09, 0x40, 0x41, 0x48, 0x49,
        0x00, 0x01, 0x08, 0x09, 0x40, 0x41, 0x48, 0x49,
        0x00, 0x01, 0x08, 0x09, 0x40, 0x41, 0x48, 0x49,
        0x00, 0x01, 0x08, 0x09, 0x40, 0x41, 0x48, 0x49);
    const __m256i hi_lut = _mm256_setr_epi8(
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02, 0x02);
    const __m256i m0f = _mm256_set1_epi64x(0x0FULL);
    const __m256i mff = _mm256_set1_epi64x(0xFFFFULL);

    // 6 nibbles covering 21 bits: n0(0..3), n1(4..7), n2(8..11), n3(12..15), n4(16..19), n5(20)
    // Wait: vpshufb operates on every byte simultaneously!
    // Even simpler: unpack bytes/nibbles into 64-bit lanes directly? Better:
    // Use vpshufb on all 6 nibbles of each 64-bit lane in parallel:
    //   lo = vpshufb(lo_lut, n) gives 8-bit dilated value at byte k for nibble k.
    //   hi = vpshufb(hi_lut, n) gives bit 9 at byte k for nibble k.
    // Since nibble k needs to be shifted to bit 12*k (0, 12, 24, 36, 48, 60),
    // and they are already in byte 0, 1, 2... wait: we can extract 3 nibbles at a time:
    // Even cleaner: shift each 21-bit x into 4-bit nibbles sitting at bytes 0, 1, 2, 3, 4, 5:
    // Actually only 3 nibbles -> wait: nibble 0 (bits 0..3 -> 0..9), nibble 1 (4..7 -> 12..21),
    // nibble 2 (8..11 -> 24..33), nibble 3 (12..15 -> 36..45), nibble 4 (16..19 -> 48..57), nibble 5 (20 -> 60).
    // Notice 12*k = 12*k! In 16-bit halfwords: put nibbles at positions 0, 16, 32, 48? No, 6 nibbles -> 2 passes of vpshufb:
    // Pack even nibbles (n0 at bit 0, n2 at bit 24? No, simpler: vpshufb on nibble values shifted by 4):
    __m256i n0 = _mm256_and_si256(v, m0f);
    __m256i n1 = _mm256_and_si256(_mm256_srli_epi64(v, 4), m0f);
    __m256i n2 = _mm256_and_si256(_mm256_srli_epi64(v, 8), m0f);
    __m256i n3 = _mm256_and_si256(_mm256_srli_epi64(v, 12), m0f);
    __m256i n4 = _mm256_and_si256(_mm256_srli_epi64(v, 16), m0f);
    __m256i n5 = _mm256_and_si256(_mm256_srli_epi64(v, 20), m0f);
    // Combine lo/hi nibble bytes inside byte offsets 0, 2, 4, 6 (every 16 bits) -> zero collisions!
    // Wait: combine pairs (n0 -> byte 0, n1 -> byte 1, ...), then vpshufb once for lo and once for hi!
    __m256i nibs = _mm256_or_si256(
        _mm256_or_si256(n0, _mm256_slli_epi64(n1, 16)),
        _mm256_or_si256(_mm256_slli_epi64(n2, 32), _mm256_slli_epi64(n3, 48)));
    __m256i d_lo = _mm256_shuffle_epi8(lo_lut, nibs);
    __m256i d_hi = _mm256_shuffle_epi8(hi_lut, nibs);
    // Each 16-bit lane k now holds dilated(n_k) in bits [9:0]! Combine with shifts:
    __m256i d0123 = _mm256_or_si256(d_lo, _mm256_slli_epi16(d_hi, 8));
    // Shift lanes 0,1,2,3 from bit 0,16,32,48 to 0,12,24,36:
    __m256i r = _mm256_and_si256(d0123, mff);
    r = _mm256_or_si256(r, _mm256_and_si256(_mm256_srli_epi64(d0123, 4), _mm256_set1_epi64x(0xFFFULL << 12)));
    r = _mm256_or_si256(r, _mm256_and_si256(_mm256_srli_epi64(d0123, 8), _mm256_set1_epi64x(0xFFFULL << 24)));
    r = _mm256_or_si256(r, _mm256_and_si256(_mm256_srli_epi64(d0123, 12), _mm256_set1_epi64x(0xFFFULL << 36)));

    // Top 5 bits (n4 and n5)
    __m256i top_nibs = _mm256_or_si256(n4, _mm256_slli_epi64(n5, 16));
    __m256i t_lo = _mm256_shuffle_epi8(lo_lut, top_nibs);
    __m256i t_hi = _mm256_shuffle_epi8(hi_lut, top_nibs);
    __m256i t = _mm256_or_si256(t_lo, _mm256_slli_epi16(t_hi, 8));
    r = _mm256_or_si256(r, _mm256_slli_epi64(_mm256_and_si256(t, mff), 48));
    r = _mm256_or_si256(r, _mm256_slli_epi64(_mm256_srli_epi64(t, 16), 60));
    return r;
}

static NOINLINE void bench_avx2(const uint32_t *RESTRICT x, const uint32_t *RESTRICT y, const uint32_t *RESTRICT z,
                                uint64_t *RESTRICT out, int n) {
    for (int i = 0; i < n; i += 4) {
        __m256i vx = _mm256_cvtepu32_epi64(_mm_load_si128((const __m128i *)(x + i)));
        __m256i vy = _mm256_cvtepu32_epi64(_mm_load_si128((const __m128i *)(y + i)));
        __m256i vz = _mm256_cvtepu32_epi64(_mm_load_si128((const __m128i *)(z + i)));
        __m256i dx = avx2_dilate_21(vx);
        __m256i dy = _mm256_slli_epi64(avx2_dilate_21(vy), 1);
        __m256i dz = _mm256_slli_epi64(avx2_dilate_21(vz), 2);
        _mm256_store_si256((__m256i *)(out + i), _mm256_or_si256(_mm256_or_si256(dx, dy), dz));
    }
}

static NOINLINE void bench_loop(const uint32_t *x, const uint32_t *y, const uint32_t *z, uint64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = morton3d_loop(x[i], y[i], z[i]);
}

static NOINLINE void bench_magic(const uint32_t *x, const uint32_t *y, const uint32_t *z, uint64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = morton3d_magic(x[i], y[i], z[i]);
}

static NOINLINE void bench_pdep(const uint32_t *x, const uint32_t *y, const uint32_t *z, uint64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = morton3d_pdep(x[i], y[i], z[i]);
}

static NOINLINE void bench_lut(const uint32_t *x, const uint32_t *y, const uint32_t *z, uint64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = morton3d_lut(x[i], y[i], z[i]);
}

int main(void) {
    pin_core(0);
    print_cpu_brand();
    init_lut();

    uint64_t rng = 0x3141592653589793ULL;
    // Verify all 5 methods on corners + 2,000,000 random triples
    uint32_t c[] = {0, 1, 2, 15, 16, 255, 256, 0x10000u, 0x1FFFFEu, 0x1FFFFFu};
    uint32_t tx[4], ty[4], tz[4];
    uint64_t to[4];
    for (size_t i = 0; i < 10; i++) {
        for (size_t j = 0; j < 10; j++) {
            uint32_t x = c[i], y = c[j], z = c[(i + j) % 10];
            uint64_t ref = morton3d_loop(x, y, z);
            for (int k = 0; k < 4; k++) { tx[k] = x; ty[k] = y; tz[k] = z; }
            bench_avx2(tx, ty, tz, to, 4);
            if (morton3d_magic(x, y, z) != ref || morton3d_pdep(x, y, z) != ref ||
                morton3d_lut(x, y, z) != ref || to[0] != ref) {
                printf("FAIL corner x=%x y=%x z=%x ref=%llx avx=%llx\n",
                       x, y, z, (unsigned long long)ref, (unsigned long long)to[0]);
                return 1;
            }
        }
    }
    for (int i = 0; i < VERIFY_N; i += 4) {
        for (int k = 0; k < 4; k++) {
            tx[k] = (uint32_t)(splitmix64(&rng) & 0x1FFFFFu);
            ty[k] = (uint32_t)(splitmix64(&rng) & 0x1FFFFFu);
            tz[k] = (uint32_t)(splitmix64(&rng) & 0x1FFFFFu);
        }
        bench_avx2(tx, ty, tz, to, 4);
        for (int k = 0; k < 4; k++) {
            uint64_t ref = morton3d_magic(tx[k], ty[k], tz[k]);
            if (morton3d_pdep(tx[k], ty[k], tz[k]) != ref ||
                morton3d_lut(tx[k], ty[k], tz[k]) != ref || to[k] != ref) {
                printf("FAIL rand i=%d k=%d\n", i, k);
                return 1;
            }
        }
    }
    printf("Verified: 3D Morton (2M random + corners across all 5 methods), 0 mismatches\n");

    uint32_t *x = aligned_alloc_bytes(64, N_ELEM * sizeof(uint32_t));
    uint32_t *y = aligned_alloc_bytes(64, N_ELEM * sizeof(uint32_t));
    uint32_t *z = aligned_alloc_bytes(64, N_ELEM * sizeof(uint32_t));
    uint64_t *out = aligned_alloc_bytes(64, N_ELEM * sizeof(uint64_t));
    for (int i = 0; i < N_ELEM; i++) {
        x[i] = (uint32_t)(splitmix64(&rng) & 0x1FFFFFu);
        y[i] = (uint32_t)(splitmix64(&rng) & 0x1FFFFFu);
        z[i] = (uint32_t)(splitmix64(&rng) & 0x1FFFFFu);
    }

    const int REPS = 256;
    double s1[TRIALS], s2[TRIALS], s3[TRIALS], s4[TRIALS], s5[TRIALS];
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        for (int r = 0; r < REPS / 8; r++) bench_loop(x, y, z, out, N_ELEM);
        uint64_t t1 = now_ns();
        if (t >= 0) s1[t] = (double)(t1 - t0) / (double)((REPS / 8) * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_magic(x, y, z, out, N_ELEM);
        t1 = now_ns();
        if (t >= 0) s2[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_pdep(x, y, z, out, N_ELEM);
        t1 = now_ns();
        if (t >= 0) s3[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_lut(x, y, z, out, N_ELEM);
        t1 = now_ns();
        if (t >= 0) s4[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_avx2(x, y, z, out, N_ELEM);
        t1 = now_ns();
        if (t >= 0) s5[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);
    }
    clobber_ptr(out);
    double m1 = stats_report("Morton 3D (21-iter loop)", s1, TRIALS, "ns/key");
    double m2 = stats_report("Morton 3D (magic shift-mask)", s2, TRIALS, "ns/key");
    double m3 = stats_report("Morton 3D (pdep, microcode on Zen2)", s3, TRIALS, "ns/key");
    double m4 = stats_report("Morton 3D (256-entry L1 LUT)", s4, TRIALS, "ns/key");
    double m5 = stats_report("Morton 3D (AVX2 nibble vpshufb)", s5, TRIALS, "ns/key");
    printf("  -> vs loop: magic %.1fx, pdep %.1fx, LUT %.1fx, AVX2 %.1fx\n",
           m1 / m2, m1 / m3, m1 / m4, m1 / m5);

    aligned_free_bytes(x); aligned_free_bytes(y); aligned_free_bytes(z); aligned_free_bytes(out);
    return 0;
}
