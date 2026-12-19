#include "common.h"

#define ARENA_WORDS 8192u      // 64 KiB
#define PAGES 1024u            // 4 MiB = 1024 * 4 KiB
#define PAGE_BYTES 4096u
#define WARMUP 5
#define TRIALS 25

// Precomputed vpermd table for 4 x 64-bit lane compaction (16 masks * 8 int32 indices)
static alignas(32) int32_t g_perm_table[16][8];

static void init_perm_table(void) {
    for (int mask = 0; mask < 16; mask++) {
        int out = 0;
        for (int lane = 0; lane < 4; lane++) {
            if ((mask >> lane) & 1) {
                g_perm_table[mask][out * 2 + 0] = lane * 2;
                g_perm_table[mask][out * 2 + 1] = lane * 2 + 1;
                out++;
            }
        }
        while (out < 4) {
            g_perm_table[mask][out * 2 + 0] = 0;
            g_perm_table[mask][out * 2 + 1] = 1;
            out++;
        }
    }
}

// Plain scalar delta compaction: emit 4-bit mask nibble (or byte) per 4 words + XOR words
static NOINLINE uint32_t delta_plain(const uint64_t *prev, const uint64_t *cur, uint32_t nwords,
                                     uint8_t *masks, uint64_t *out_vals) {
    uint32_t count = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < nwords; i += 4) {
        uint8_t m = 0;
        for (uint32_t k = 0; k < 4; k++) {
            uint64_t d = prev[i + k] ^ cur[i + k];
            if (d != 0) {
                m |= (uint8_t)(1u << k);
                out_vals[count++] = d;
            }
        }
        masks[i >> 2] = m;
    }
    return count;
}

// AVX2 branchless compaction using vpcmpeqq + vmovmskpd + vpermd table
static NOINLINE uint32_t delta_avx2(const uint64_t *RESTRICT prev, const uint64_t *RESTRICT cur, uint32_t nwords,
                                    uint8_t *RESTRICT masks, uint64_t *RESTRICT out_vals) {
    uint32_t count = 0;
    for (uint32_t i = 0; i < nwords; i += 4) {
        __m256i vp = _mm256_load_si256((const __m256i *)(prev + i));
        __m256i vc = _mm256_load_si256((const __m256i *)(cur + i));
        __m256i diff = _mm256_xor_si256(vp, vc);
        __m256i zero = _mm256_setzero_si256();
        __m256i eq = _mm256_cmpeq_epi64(diff, zero);
        uint32_t m = (uint32_t)_mm256_movemask_pd(_mm256_castsi256_pd(eq)) ^ 0xFu;
        masks[i >> 2] = (uint8_t)m;
        if (m != 0) {
            __m256i perm = _mm256_load_si256((const __m256i *)g_perm_table[m]);
            __m256i compacted = _mm256_permutevar8x32_epi32(diff, perm);
            _mm256_storeu_si256((__m256i *)(out_vals + count), compacted);
            count += (uint32_t)__builtin_popcount(m);
        }
    }
    return count;
}

// AVX-512F+VL vpcompressq (8 x 64-bit lanes directly)
#if defined(__GNUC__) || defined(__clang__)
__attribute__((target("avx512f,avx512vl")))
#endif
static NOINLINE uint32_t delta_avx512(const uint64_t *RESTRICT prev, const uint64_t *RESTRICT cur, uint32_t nwords,
                                      uint8_t *RESTRICT masks, uint64_t *RESTRICT out_vals) {
    uint32_t count = 0;
    for (uint32_t i = 0; i < nwords; i += 8) {
        __m512i vp = _mm512_load_si512((const void *)(prev + i));
        __m512i vc = _mm512_load_si512((const void *)(cur + i));
        __m512i diff = _mm512_xor_si512(vp, vc);
        __mmask8 m = _mm512_cmpneq_epi64_mask(vp, vc);
        masks[i >> 2] = (uint8_t)(m & 0xFu);
        masks[(i >> 2) + 1] = (uint8_t)(m >> 4);
        if (m != 0) {
            _mm512_mask_compressstoreu_epi64(out_vals + count, m, diff);
            count += (uint32_t)__builtin_popcount(m);
        }
    }
    return count;
}

// AVX-512F+VL vpcompressq to register + unaligned store (tests whether masked MEMORY store was the Zen 4 bottleneck)
#if defined(__GNUC__) || defined(__clang__)
__attribute__((target("avx512f,avx512vl")))
#endif
static NOINLINE uint32_t delta_avx512_reg(const uint64_t *RESTRICT prev, const uint64_t *RESTRICT cur, uint32_t nwords,
                                          uint8_t *RESTRICT masks, uint64_t *RESTRICT out_vals) {
    uint32_t count = 0;
    for (uint32_t i = 0; i < nwords; i += 8) {
        __m512i vp = _mm512_load_si512((const void *)(prev + i));
        __m512i vc = _mm512_load_si512((const void *)(cur + i));
        __m512i diff = _mm512_xor_si512(vp, vc);
        __mmask8 m = _mm512_cmpneq_epi64_mask(vp, vc);
        masks[i >> 2] = (uint8_t)(m & 0xFu);
        masks[(i >> 2) + 1] = (uint8_t)(m >> 4);
        if (m != 0) {
            __m512i compacted = _mm512_maskz_compress_epi64(m, diff);
            _mm512_storeu_si512((void *)(out_vals + count), compacted);
            count += (uint32_t)__builtin_popcount(m);
        }
    }
    return count;
}

// ---- Part B: XXH3-128 exact match with src/std/xxh3.puck for 4 KiB blocks ----
static const uint8_t XXH3_SECRET[192] = {
    0xb8, 0xfe, 0x6c, 0x39, 0x23, 0xa4, 0x4b, 0xbe, 0x7c, 0x01, 0x81, 0x2c, 0xf7, 0x21, 0xad, 0x1c,
    0xde, 0xd4, 0x6d, 0xe9, 0x83, 0x90, 0x97, 0xdb, 0x72, 0x40, 0xa4, 0xa4, 0xb7, 0xb3, 0x67, 0x1f,
    0xcb, 0x79, 0xe6, 0x4e, 0xcc, 0xc0, 0xe5, 0x78, 0x82, 0x5a, 0xd0, 0x7d, 0xcc, 0xff, 0x72, 0x21,
    0xb8, 0x08, 0x46, 0x74, 0xf7, 0x43, 0x24, 0x8e, 0xe0, 0x35, 0x90, 0xe6, 0x81, 0x3a, 0x26, 0x4c,
    0x3c, 0x28, 0x52, 0xbb, 0x91, 0xc3, 0x00, 0xcb, 0x88, 0xd0, 0x65, 0x8b, 0x1b, 0x53, 0x2e, 0xa3,
    0x71, 0x64, 0x48, 0x97, 0xa2, 0x0d, 0xf9, 0x4e, 0x38, 0x19, 0xef, 0x46, 0xa9, 0xde, 0xac, 0xd8,
    0xa8, 0xfa, 0x76, 0x3f, 0xe3, 0x9c, 0x34, 0x3f, 0xf9, 0xdc, 0xbb, 0xc7, 0xc7, 0x0b, 0x4f, 0x1d,
    0x8a, 0x51, 0xe0, 0x4b, 0xcd, 0xb4, 0x59, 0x31, 0xc8, 0x9f, 0x7e, 0xc9, 0xd9, 0x78, 0x73, 0x64,
    0xea, 0xc5, 0xac, 0x83, 0x34, 0xd3, 0xeb, 0xc3, 0xc5, 0x81, 0xa0, 0xff, 0xfa, 0x13, 0x63, 0xeb,
    0x17, 0x0d, 0xdd, 0x51, 0xb7, 0xf0, 0xda, 0x49, 0xd3, 0x16, 0x55, 0x26, 0x29, 0xd4, 0x68, 0x9e,
    0x2b, 0x16, 0xbe, 0x58, 0x7d, 0x47, 0xa1, 0xfc, 0x8f, 0xf8, 0xb8, 0xd1, 0x7a, 0xd0, 0x31, 0xce,
    0x45, 0xcb, 0x3a, 0x8f, 0x95, 0x16, 0x04, 0x28, 0xaf, 0xd7, 0xfb, 0xca, 0xbb, 0x4b, 0x40, 0x7e
};

static const uint64_t XXH3_INIT[8] = {
    0xc2b2ae3dULL, 0x9e3779b185ebca87ULL, 0xc2b2ae3d27d4eb4fULL, 0x165667b19e3779f9ULL,
    0x85ebca77c2b2ae63ULL, 0x85ebca77ULL, 0x27d4eb2f165667c5ULL, 0x9e3779b1ULL
};

static inline uint64_t r64(const void *p) { uint64_t v; memcpy(&v, p, 8); return v; }
static inline uint64_t xxh_fold(uint64_t a, uint64_t b) {
    unsigned __int128 p = (unsigned __int128)a * (unsigned __int128)b;
    return (uint64_t)p ^ (uint64_t)(p >> 64);
}
static inline uint64_t xxh_avalanche(uint64_t x) {
    x = (x ^ (x >> 37)) * 0x165667919e3779f9ULL;
    return x ^ (x >> 32);
}
static inline uint64_t xxh_merge(const uint64_t lanes[8], uint64_t start, const uint8_t *k) {
    uint64_t sum = start;
    for (int i = 0; i < 4; i++) {
        sum += xxh_fold(lanes[i * 2] ^ r64(k + i * 16), lanes[i * 2 + 1] ^ r64(k + i * 16 + 8));
    }
    return xxh_avalanche(sum);
}

static NOINLINE void xxh3_4k_scalar(const uint8_t *data, uint64_t out[2]) {
    uint64_t acc[8];
    memcpy(acc, XXH3_INIT, 64);
    for (int blk = 0; blk < 4; blk++) {
        const uint8_t *b = data + blk * 1024;
        for (int s = 0; s < 16; s++) {
            const uint8_t *d = b + s * 64;
            const uint8_t *k = XXH3_SECRET + s * 8;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
            for (int i = 0; i < 8; i++) {
                uint64_t x = r64(d + i * 8);
                uint64_t kv = x ^ r64(k + i * 8);
                acc[i ^ 1] += x;
                acc[i] += (uint64_t)(uint32_t)kv * (kv >> 32);
            }
        }
        if (blk < 3) {
            for (int i = 0; i < 8; i++) {
                uint64_t x = acc[i];
                acc[i] = (x ^ (x >> 47) ^ r64(XXH3_SECRET + 128 + i * 8)) * 0x9e3779b1ULL;
            }
        }
    }
    // Last stripe: bytes 4032..4095 under secret + 121 (matches Xxh3.close for 4096)
    const uint8_t *d = data + 4032;
    const uint8_t *k = XXH3_SECRET + 121;
    for (int i = 0; i < 8; i++) {
        uint64_t x = r64(d + i * 8);
        uint64_t kv = x ^ r64(k + i * 8);
        acc[i ^ 1] += x;
        acc[i] += (uint64_t)(uint32_t)kv * (kv >> 32);
    }
    out[0] = xxh_merge(acc, 4096ULL * 0x9e3779b185ebca87ULL, XXH3_SECRET + 11);
    out[1] = xxh_merge(acc, ~(4096ULL * 0xc2b2ae3d27d4eb4fULL), XXH3_SECRET + 117);
}

static inline void xxh3_stripe_avx2(__m256i *a0, __m256i *a1, const uint8_t *d, const uint8_t *k) {
    __m256i d0 = _mm256_loadu_si256((const __m256i *)d);
    __m256i k0 = _mm256_loadu_si256((const __m256i *)k);
    __m256i x0 = _mm256_xor_si256(d0, k0);
    __m256i s0 = _mm256_shuffle_epi32(d0, _MM_SHUFFLE(1, 0, 3, 2));
    *a0 = _mm256_add_epi64(*a0, s0);
    *a0 = _mm256_add_epi64(*a0, _mm256_mul_epu32(x0, _mm256_srli_epi64(x0, 32)));

    __m256i d1 = _mm256_loadu_si256((const __m256i *)(d + 32));
    __m256i k1 = _mm256_loadu_si256((const __m256i *)(k + 32));
    __m256i x1 = _mm256_xor_si256(d1, k1);
    __m256i s1 = _mm256_shuffle_epi32(d1, _MM_SHUFFLE(1, 0, 3, 2));
    *a1 = _mm256_add_epi64(*a1, s1);
    *a1 = _mm256_add_epi64(*a1, _mm256_mul_epu32(x1, _mm256_srli_epi64(x1, 32)));
}

static NOINLINE void xxh3_4k_avx2(const uint8_t *data, uint64_t out[2]) {
    __m256i a0 = _mm256_loadu_si256((const __m256i *)XXH3_INIT);
    __m256i a1 = _mm256_loadu_si256((const __m256i *)(XXH3_INIT + 4));
    const __m256i prime = _mm256_set1_epi32((int32_t)0x9e3779b1u);
    for (int blk = 0; blk < 4; blk++) {
        const uint8_t *b = data + blk * 1024;
        for (int s = 0; s < 16; s++) {
            xxh3_stripe_avx2(&a0, &a1, b + s * 64, XXH3_SECRET + s * 8);
        }
        if (blk < 3) {
            __m256i sk0 = _mm256_loadu_si256((const __m256i *)(XXH3_SECRET + 128));
            __m256i sk1 = _mm256_loadu_si256((const __m256i *)(XXH3_SECRET + 160));
            a0 = _mm256_xor_si256(_mm256_xor_si256(a0, _mm256_srli_epi64(a0, 47)), sk0);
            a1 = _mm256_xor_si256(_mm256_xor_si256(a1, _mm256_srli_epi64(a1, 47)), sk1);
            __m256i l0 = _mm256_mul_epu32(a0, prime);
            __m256i h0 = _mm256_slli_epi64(_mm256_mul_epu32(_mm256_srli_epi64(a0, 32), prime), 32);
            a0 = _mm256_add_epi64(l0, h0);
            __m256i l1 = _mm256_mul_epu32(a1, prime);
            __m256i h1 = _mm256_slli_epi64(_mm256_mul_epu32(_mm256_srli_epi64(a1, 32), prime), 32);
            a1 = _mm256_add_epi64(l1, h1);
        }
    }
    xxh3_stripe_avx2(&a0, &a1, data + 4032, XXH3_SECRET + 121);
    uint64_t acc[8];
    _mm256_storeu_si256((__m256i *)acc, a0);
    _mm256_storeu_si256((__m256i *)(acc + 4), a1);
    out[0] = xxh_merge(acc, 4096ULL * 0x9e3779b185ebca87ULL, XXH3_SECRET + 11);
    out[1] = xxh_merge(acc, ~(4096ULL * 0xc2b2ae3d27d4eb4fULL), XXH3_SECRET + 117);
}

static inline int page_dirty_avx2(const uint8_t *p, const uint8_t *q) {
    __m256i acc0 = _mm256_setzero_si256();
    __m256i acc1 = _mm256_setzero_si256();
    for (int i = 0; i < (int)PAGE_BYTES; i += 64) {
        acc0 = _mm256_or_si256(acc0, _mm256_xor_si256(
            _mm256_load_si256((const __m256i *)(p + i)),
            _mm256_load_si256((const __m256i *)(q + i))));
        acc1 = _mm256_or_si256(acc1, _mm256_xor_si256(
            _mm256_load_si256((const __m256i *)(p + i + 32)),
            _mm256_load_si256((const __m256i *)(q + i + 32))));
    }
    return !_mm256_testz_si256(_mm256_or_si256(acc0, acc1), _mm256_or_si256(acc0, acc1));
}

static NOINLINE uint64_t hash_pages_all_scalar(const uint8_t *cur, uint64_t (*hashes)[2]) {
    uint64_t s = 0;
    for (uint32_t i = 0; i < PAGES; i++) {
        xxh3_4k_scalar(cur + i * PAGE_BYTES, hashes[i]);
        s ^= hashes[i][0];
    }
    return s;
}

static NOINLINE uint64_t hash_pages_all_avx2(const uint8_t *cur, uint64_t (*hashes)[2]) {
    uint64_t s = 0;
    for (uint32_t i = 0; i < PAGES; i++) {
        xxh3_4k_avx2(cur + i * PAGE_BYTES, hashes[i]);
        s ^= hashes[i][0];
    }
    return s;
}

static NOINLINE uint64_t hash_pages_dirty_avx2(const uint8_t *prev, const uint8_t *cur, uint64_t (*hashes)[2]) {
    uint64_t s = 0;
    for (uint32_t i = 0; i < PAGES; i++) {
        const uint8_t *cp = cur + i * PAGE_BYTES;
        if (page_dirty_avx2(prev + i * PAGE_BYTES, cp)) {
            xxh3_4k_avx2(cp, hashes[i]);
        }
        s ^= hashes[i][0];
    }
    return s;
}

int main(void) {
    pin_core(0);
    print_cpu_brand();
    init_perm_table();

    uint64_t rng = 0xfedcba9876543210ULL;
    uint64_t *prev = aligned_alloc_bytes(64, ARENA_WORDS * sizeof(uint64_t));
    uint64_t *cur = aligned_alloc_bytes(64, ARENA_WORDS * sizeof(uint64_t));
    uint64_t *vals1 = aligned_alloc_bytes(64, (ARENA_WORDS + 16) * sizeof(uint64_t));
    uint64_t *vals2 = aligned_alloc_bytes(64, (ARENA_WORDS + 16) * sizeof(uint64_t));
    uint64_t *vals3 = aligned_alloc_bytes(64, (ARENA_WORDS + 16) * sizeof(uint64_t));
    uint8_t *m1 = aligned_alloc_bytes(64, ARENA_WORDS);
    uint8_t *m2 = aligned_alloc_bytes(64, ARENA_WORDS);
    uint8_t *m3 = aligned_alloc_bytes(64, ARENA_WORDS);

    for (uint32_t i = 0; i < ARENA_WORDS; i++) prev[i] = splitmix64(&rng);
    int avx512 = has_avx512f_vl();

    printf("--- Part A: 64 KiB tick delta compaction ---\n");
    const uint32_t rates[] = {1, 5, 20, 50};
    for (int ri = 0; ri < 4; ri++) {
        uint32_t rate = rates[ri];
        memcpy(cur, prev, ARENA_WORDS * sizeof(uint64_t));
        for (uint32_t i = 0; i < ARENA_WORDS; i++) {
            if ((splitmix64(&rng) % 100u) < rate) cur[i] ^= splitmix64(&rng) | 1ULL;
        }
        uint32_t c1 = delta_plain(prev, cur, ARENA_WORDS, m1, vals1);
        uint32_t c2 = delta_avx2(prev, cur, ARENA_WORDS, m2, vals2);
        if (c1 != c2 || memcmp(m1, m2, ARENA_WORDS / 4) != 0 || memcmp(vals1, vals2, c1 * 8) != 0) {
            printf("FAIL delta_avx2 rate=%u c1=%u c2=%u\n", rate, c1, c2);
            return 1;
        }
        if (avx512) {
            uint32_t c3 = delta_avx512(prev, cur, ARENA_WORDS, m3, vals3);
            if (c1 != c3 || memcmp(m1, m3, ARENA_WORDS / 4) != 0 || memcmp(vals1, vals3, c1 * 8) != 0) {
                printf("FAIL delta_avx512 rate=%u c1=%u c3=%u\n", rate, c1, c3);
                return 1;
            }
            uint32_t c4 = delta_avx512_reg(prev, cur, ARENA_WORDS, m3, vals3);
            if (c1 != c4 || memcmp(m1, m3, ARENA_WORDS / 4) != 0 || memcmp(vals1, vals3, c1 * 8) != 0) {
                printf("FAIL delta_avx512_reg rate=%u c1=%u c4=%u\n", rate, c1, c4);
                return 1;
            }
        }
        // Round-trip reconstruction check
        uint32_t pos = 0;
        for (uint32_t i = 0; i < ARENA_WORDS; i += 4) {
            uint8_t m = m2[i >> 2];
            for (uint32_t k = 0; k < 4; k++) {
                uint64_t rec = prev[i + k] ^ (((m >> k) & 1u) ? vals2[pos++] : 0ULL);
                if (rec != cur[i + k]) { printf("FAIL roundtrip\n"); return 1; }
            }
        }

        double t_p[TRIALS], t_2[TRIALS], t_5[TRIALS], t_5r[TRIALS];
        uint64_t sink = 0;
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < 64; r++) { sink += delta_plain(prev, cur, ARENA_WORDS, m1, vals1); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) t_p[t] = (double)(t1 - t0) / 64000.0;

            t0 = now_ns();
            for (int r = 0; r < 64; r++) { sink += delta_avx2(prev, cur, ARENA_WORDS, m2, vals2); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) t_2[t] = (double)(t1 - t0) / 64000.0;

            if (avx512) {
                t0 = now_ns();
                for (int r = 0; r < 64; r++) { sink += delta_avx512(prev, cur, ARENA_WORDS, m3, vals3); clobber_mem(); }
                t1 = now_ns();
                if (t >= 0) t_5[t] = (double)(t1 - t0) / 64000.0;

                t0 = now_ns();
                for (int r = 0; r < 64; r++) { sink += delta_avx512_reg(prev, cur, ARENA_WORDS, m3, vals3); clobber_mem(); }
                t1 = now_ns();
                if (t >= 0) t_5r[t] = (double)(t1 - t0) / 64000.0;
            }
        }
        clobber_u64(&sink);
        char l1[64], l2[64], l3[64], l4[64];
        snprintf(l1, sizeof(l1), "delta 64K @%u%% dirty (plain)", rate);
        snprintf(l2, sizeof(l2), "delta 64K @%u%% dirty (AVX2 vpermd)", rate);
        double mp = stats_report(l1, t_p, TRIALS, "us");
        double m_2 = stats_report(l2, t_2, TRIALS, "us");
        if (avx512) {
            snprintf(l3, sizeof(l3), "delta 64K @%u%% dirty (AVX-512 mem)", rate);
            snprintf(l4, sizeof(l4), "delta 64K @%u%% dirty (AVX-512 reg)", rate);
            double m_5 = stats_report(l3, t_5, TRIALS, "us");
            double m_5r = stats_report(l4, t_5r, TRIALS, "us");
            printf("  -> speedup: AVX2 %.2fx, AVX-512 mem %.2fx, AVX-512 reg %.2fx\n",
                   mp / m_2, mp / m_5, mp / m_5r);
        } else {
            printf("  -> speedup: AVX2 %.2fx\n", mp / m_2);
        }
    }

    aligned_free_bytes(prev); aligned_free_bytes(cur);
    aligned_free_bytes(vals1); aligned_free_bytes(vals2); aligned_free_bytes(vals3);
    aligned_free_bytes(m1); aligned_free_bytes(m2); aligned_free_bytes(m3);

    // ---- Part B ----
    printf("--- Part B: 4 MiB state hash (1024 x 4 KiB XXH3-128) ---\n");
    uint8_t *pA = aligned_alloc_bytes(64, (size_t)PAGES * PAGE_BYTES);
    uint8_t *pB = aligned_alloc_bytes(64, (size_t)PAGES * PAGE_BYTES);
    uint64_t (*h1)[2] = aligned_alloc_bytes(64, PAGES * sizeof(uint64_t[2]));
    uint64_t (*h2)[2] = aligned_alloc_bytes(64, PAGES * sizeof(uint64_t[2]));
    for (size_t i = 0; i < (size_t)PAGES * PAGE_BYTES; i += 8) {
        uint64_t v = splitmix64(&rng);
        memcpy(pA + i, &v, 8);
    }
    memcpy(pB, pA, (size_t)PAGES * PAGE_BYTES);

    // Verify XXH3 scalar == AVX2 on random pages
    for (uint32_t i = 0; i < 64; i++) {
        uint64_t s1[2], s2[2];
        xxh3_4k_scalar(pA + i * PAGE_BYTES, s1);
        xxh3_4k_avx2(pA + i * PAGE_BYTES, s2);
        if (s1[0] != s2[0] || s1[1] != s2[1]) {
            printf("FAIL XXH3 mismatch page %u\n", i);
            return 1;
        }
    }
    printf("Verified: XXH3-128 4 KiB scalar == AVX2 (64 pages), 0 mismatches\n");

    double ts_all[TRIALS], ta_all[TRIALS];
    uint64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        sink ^= hash_pages_all_scalar(pB, h1);
        uint64_t t1 = now_ns();
        if (t >= 0) ts_all[t] = (double)(t1 - t0) / 1000.0;

        t0 = now_ns();
        sink ^= hash_pages_all_avx2(pB, h2);
        t1 = now_ns();
        if (t >= 0) ta_all[t] = (double)(t1 - t0) / 1000.0;
    }
    double m_sall = stats_report("hash 4 MiB all pages (scalar XXH3)", ts_all, TRIALS, "us");
    double m_aall = stats_report("hash 4 MiB all pages (AVX2 XXH3)", ta_all, TRIALS, "us");
    printf("  -> AVX2 XXH3 speedup over scalar: %.2fx\n", m_sall / m_aall);

    const uint32_t dpcts[] = {0, 1, 5, 20, 50};
    for (int di = 0; di < 5; di++) {
        uint32_t pct = dpcts[di];
        memcpy(pB, pA, (size_t)PAGES * PAGE_BYTES);
        for (uint32_t i = 0; i < PAGES; i++) {
            if ((i * 100u) / PAGES < pct) pB[i * PAGE_BYTES + 17] ^= 0x5Au;
        }
        hash_pages_all_avx2(pB, h1);
        hash_pages_all_avx2(pA, h2);
        hash_pages_dirty_avx2(pA, pB, h2);
        if (memcmp(h1, h2, PAGES * sizeof(uint64_t[2])) != 0) {
            printf("FAIL dirty hash mismatch pct=%u\n", pct);
            return 1;
        }
        double td[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            sink ^= hash_pages_dirty_avx2(pA, pB, h2);
            uint64_t t1 = now_ns();
            if (t >= 0) td[t] = (double)(t1 - t0) / 1000.0;
        }
        char ld[64];
        snprintf(ld, sizeof(ld), "dirty-scan+AVX2 XXH3 @%u%% dirty", pct);
        double md = stats_report(ld, td, TRIALS, "us");
        printf("  -> vs all-scalar %.2fx, vs all-AVX2 %.2fx\n", m_sall / md, m_aall / md);
    }
    clobber_u64(&sink);

    aligned_free_bytes(pA); aligned_free_bytes(pB);
    aligned_free_bytes(h1); aligned_free_bytes(h2);
    return 0;
}
