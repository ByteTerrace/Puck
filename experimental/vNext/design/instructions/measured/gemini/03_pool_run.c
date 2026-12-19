#include "common.h"

#define POOL_PAGES 1048576u
#define POOL_BYTES (POOL_PAGES / 8u)
#define POOL_WORDS (POOL_PAGES / 64u)
#define WALK_BITS 65536u
#define WALK_WORDS (WALK_BITS / 64u)
#define WARMUP 5
#define TRIALS 25

// Plain bit-by-bit first-fit run search (src/stub/pool.puck:47-59)
static NOINLINE int64_t find_run_plain(const uint8_t *bm, uint32_t pages, uint32_t want) {
    uint32_t run = 0, start = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t p = 0; p < pages; p++) {
        if ((bm[p >> 3] >> (p & 7)) & 1u) {
            run = 0;
        } else {
            if (run == 0) start = p;
            run++;
            if (run == want) return (int64_t)start;
        }
    }
    return -1;
}

// Bit-parallel word + AVX2 full-chunk skip + doubling shift-AND for contiguous zero bits
static NOINLINE int64_t find_run_simd(const uint64_t *words, uint32_t nwords, uint32_t want) {
    if (want == 0) return 0;
    const __m256i all_one = _mm256_set1_epi64x(-1LL);
    uint32_t run = 0;
    uint32_t i = 0;
    while (i < nwords) {
        // Fast AVX2 skip of 256-bit (4-word) full chunks when no cross-word run is active
        if (run == 0 && i + 4 <= nwords) {
            __m256i v = _mm256_loadu_si256((const __m256i *)(words + i));
            __m256i eq = _mm256_cmpeq_epi64(v, all_one);
            if (_mm256_movemask_epi8(eq) == -1) {
                i += 4;
                continue;
            }
        }
        uint64_t w = words[i];
        if (w == ~0ULL) {
            run = 0;
            i++;
            continue;
        }
        uint64_t free = ~w;
        // 1. Check run bridging from previous word (trailing 1-bits of free == trailing 0-bits of w)
        if (run > 0) {
            uint32_t lead = (w == 0) ? 64u : (uint32_t)__builtin_ctzll(w);
            if (run + lead >= want) return (int64_t)(i * 64u - run);
            if (free == ~0ULL) {
                run += 64u;
                i++;
                continue;
            }
        }
        // 2. Check run completely inside this word using doubling shift-AND
        if (want == 1) {
            return (int64_t)(i * 64u + (uint32_t)__builtin_ctzll(free));
        }
        if (want < 64u) {
            uint64_t m = free;
            uint32_t k = want - 1u;
            uint32_t shift = 1u;
            while (k > 0) {
                uint32_t s = (k < shift) ? k : shift;
                m &= (m >> s);
                if (m == 0) break;
                k -= s;
                shift <<= 1;
            }
            if (m != 0) return (int64_t)(i * 64u + (uint32_t)__builtin_ctzll(m));
        } else if (free == ~0ULL) {
            run = 64u;
            i++;
            continue;
        }
        // 3. Update trailing-free count at the top of this word
        run = (free & (1ULL << 63)) ? (uint32_t)__builtin_clzll(w) : 0u;
        i++;
    }
    return -1;
}

// Pool.in_use plain bit loop (src/stub/pool.puck:76-78)
static NOINLINE uint64_t popcount_plain(const uint8_t *bm, uint32_t pages) {
    uint64_t n = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t p = 0; p < pages; p++) {
        if ((bm[p >> 3] >> (p & 7)) & 1u) n++;
    }
    return n;
}

// Unrolled 64-bit hardware popcnt
static NOINLINE uint64_t popcount_u64(const uint64_t *w, uint32_t nw) {
    uint64_t c0 = 0, c1 = 0, c2 = 0, c3 = 0;
    uint32_t i = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (; i + 4 <= nw; i += 4) {
        c0 += (uint64_t)__builtin_popcountll(w[i]);
        c1 += (uint64_t)__builtin_popcountll(w[i + 1]);
        c2 += (uint64_t)__builtin_popcountll(w[i + 2]);
        c3 += (uint64_t)__builtin_popcountll(w[i + 3]);
    }
    for (; i < nw; i++) c0 += (uint64_t)__builtin_popcountll(w[i]);
    return c0 + c1 + c2 + c3;
}

// AVX2 Harley-Seal / vpshufb popcount (Mula, Kurz, Lemire 2018)
static inline __m256i avx2_popcnt_vec(__m256i v) {
    const __m256i lut = _mm256_setr_epi8(
        0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4,
        0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4);
    const __m256i mask = _mm256_set1_epi8(0x0F);
    __m256i lo = _mm256_and_si256(v, mask);
    __m256i hi = _mm256_and_si256(_mm256_srli_epi16(v, 4), mask);
    __m256i sum = _mm256_add_epi8(_mm256_shuffle_epi8(lut, lo), _mm256_shuffle_epi8(lut, hi));
    return _mm256_sad_epu8(sum, _mm256_setzero_si256());
}

static NOINLINE uint64_t popcount_avx2(const uint8_t *bytes, uint32_t nbytes) {
    __m256i acc = _mm256_setzero_si256();
    for (uint32_t i = 0; i < nbytes; i += 32) {
        acc = _mm256_add_epi64(acc, avx2_popcnt_vec(_mm256_load_si256((const __m256i *)(bytes + i))));
    }
    uint64_t tmp[4];
    _mm256_storeu_si256((__m256i *)tmp, acc);
    return tmp[0] + tmp[1] + tmp[2] + tmp[3];
}

// Sparse occupancy walk: plain vs tzcnt+blsr
static NOINLINE uint64_t walk_plain(const uint8_t *bm, const uint32_t *vals, uint32_t nbits) {
    uint64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < nbits; i++) {
        if ((bm[i >> 3] >> (i & 7)) & 1u) sum += vals[i];
    }
    return sum;
}

static NOINLINE uint64_t walk_tzcnt(const uint64_t *w, const uint32_t *vals, uint32_t nwords) {
    uint64_t sum = 0;
    for (uint32_t i = 0; i < nwords; i++) {
        uint64_t bits = w[i];
        uint32_t base = i * 64u;
        while (bits) {
            uint32_t tz = (uint32_t)__builtin_ctzll(bits);
            sum += vals[base + tz];
            bits &= bits - 1ULL; // blsr
        }
    }
    return sum;
}

// Trap check: Pool.mark / Win.key register load-or-store vs memory-operand bts [mem], reg
static NOINLINE void mark_reg_or(uint8_t *bm, const uint32_t *idx, uint32_t n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < n; i++) {
        uint32_t p = idx[i];
        uint64_t *w = (uint64_t *)bm + (p >> 6);
        *w |= (1ULL << (p & 63u));
    }
}

static NOINLINE void mark_bts_mem(uint8_t *bm, const uint32_t *idx, uint32_t n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < n; i++) {
        uint64_t p = idx[i];
        __asm__ volatile("btsq %1, (%0)" : : "r"(bm), "r"(p) : "cc", "memory");
    }
}

static void fill_fragmented(uint64_t *words, uint32_t nw, uint64_t *rng, uint32_t pct_used) {
    for (uint32_t i = 0; i < nw; i++) {
        uint64_t w = 0;
        for (uint32_t b = 0; b < 64; b++) {
            if ((splitmix64(rng) % 100u) < pct_used) w |= (1ULL << b);
        }
        words[i] = w;
    }
}

static void clear_range(uint64_t *words, uint32_t start, uint32_t len) {
    for (uint32_t p = start; p < start + len; p++) {
        words[p >> 6] &= ~(1ULL << (p & 63u));
    }
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    uint64_t rng = 0xabcdef0123456789ULL;
    uint8_t *bm = aligned_alloc_bytes(64, POOL_BYTES);
    uint64_t *words = (uint64_t *)bm;

    // 1. Verify find_run_simd on 2,000 randomized bitmaps including straddling runs
    uint64_t *small = aligned_alloc_bytes(64, 64 * sizeof(uint64_t)); // 4,096 pages
    for (int t = 0; t < 2000; t++) {
        fill_fragmented(small, 64, &rng, 70);
        uint32_t want = (uint32_t)((splitmix64(&rng) % 150u) + 1u);
        if ((t & 3) == 0) {
            uint32_t pos = (uint32_t)(splitmix64(&rng) % (4096u - want));
            clear_range(small, pos, want);
        } else if ((t & 3) == 1) {
            // Force boundary straddle at 64 or 256
            uint32_t bnd = (t & 4) ? 256u : 64u;
            uint32_t pre = (want > 1) ? ((uint32_t)(splitmix64(&rng) % (want - 1)) + 1u) : 0u;
            if (bnd >= pre && bnd - pre + want <= 4096u) clear_range(small, bnd - pre, want);
        }
        int64_t r1 = find_run_plain((const uint8_t *)small, 4096u, want);
        int64_t r2 = find_run_simd(small, 64u, want);
        if (r1 != r2) {
            printf("FAIL find_run t=%d want=%u plain=%lld simd=%lld\n", t, want, (long long)r1, (long long)r2);
            return 1;
        }
    }
    aligned_free_bytes(small);
    printf("Verified: find_run_simd (2000 random + straddling bitmaps), 0 mismatches\n");

    // 2. Benchmark Pool.take (want = 1, 4, 16, 64, 256) on 95%-full 1M-page bitmap, run at 75%
    const uint32_t wants[] = {1, 4, 16, 64, 256};
    for (int wi = 0; wi < 5; wi++) {
        uint32_t want = wants[wi];
        fill_fragmented(words, POOL_WORDS, &rng, 95);
        clear_range(words, (POOL_PAGES * 3u) / 4u + 13u, want);
        int64_t chk1 = find_run_plain(bm, POOL_PAGES, want);
        int64_t chk2 = find_run_simd(words, POOL_WORDS, want);
        if (chk1 != chk2) { printf("FAIL full run want=%u\n", want); return 1; }
        double sp[TRIALS], ss[TRIALS];
        uint64_t sink = 0;
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < 16; r++) { sink += (uint64_t)find_run_plain(bm, POOL_PAGES, want); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) sp[t] = (double)(t1 - t0) / 16000.0;

            t0 = now_ns();
            for (int r = 0; r < 64; r++) { sink += (uint64_t)find_run_simd(words, POOL_WORDS, want); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) ss[t] = (double)(t1 - t0) / 64000.0;
        }
        clobber_u64(&sink);
        char lp[64], ls[64];
        snprintf(lp, sizeof(lp), "Pool.take want=%u (plain)", want);
        snprintf(ls, sizeof(ls), "Pool.take want=%u (AVX2+shift-AND)", want);
        double mp = stats_report(lp, sp, TRIALS, "us");
        double ms = stats_report(ls, ss, TRIALS, "us");
        printf("  -> speedup: %.1fx\n", mp / ms);
    }

    // 3. Benchmark Pool.in_use popcount
    uint64_t p_ref = popcount_plain(bm, POOL_PAGES);
    if (popcount_u64(words, POOL_WORDS) != p_ref || popcount_avx2(bm, POOL_BYTES) != p_ref) {
        printf("FAIL popcount mismatch\n");
        return 1;
    }
    double pc1[TRIALS], pc2[TRIALS], pc3[TRIALS];
    uint64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        sink += popcount_plain(bm, POOL_PAGES); clobber_mem();
        uint64_t t1 = now_ns();
        if (t >= 0) pc1[t] = (double)(t1 - t0) / 1000.0;

        t0 = now_ns();
        for (int r = 0; r < 64; r++) { sink += popcount_u64(words, POOL_WORDS); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) pc2[t] = (double)(t1 - t0) / 64000.0;

        t0 = now_ns();
        for (int r = 0; r < 64; r++) { sink += popcount_avx2(bm, POOL_BYTES); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) pc3[t] = (double)(t1 - t0) / 64000.0;
    }
    clobber_u64(&sink);
    double mp1 = stats_report("Pool.in_use 1M bits (plain)", pc1, TRIALS, "us");
    double mp2 = stats_report("Pool.in_use 1M bits (popcnt u64x4)", pc2, TRIALS, "us");
    double mp3 = stats_report("Pool.in_use 1M bits (AVX2 vpshufb)", pc3, TRIALS, "us");
    printf("  -> speedup: popcnt %.1fx, AVX2 %.1fx\n", mp1 / mp2, mp1 / mp3);

    // 4. Sparse occupancy walk (5% and 25% over 65,536 bits)
    uint32_t *vals = aligned_alloc_bytes(64, WALK_BITS * sizeof(uint32_t));
    for (uint32_t i = 0; i < WALK_BITS; i++) vals[i] = (uint32_t)splitmix64(&rng);
    const uint32_t pcts[] = {5, 25};
    for (int pi = 0; pi < 2; pi++) {
        uint32_t pct = pcts[pi];
        fill_fragmented(words, WALK_WORDS, &rng, pct);
        if (walk_plain(bm, vals, WALK_BITS) != walk_tzcnt(words, vals, WALK_WORDS)) {
            printf("FAIL walk pct=%u\n", pct);
            return 1;
        }
        double w1[TRIALS], w2[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < 16; r++) { sink += walk_plain(bm, vals, WALK_BITS); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) w1[t] = (double)(t1 - t0) / 16000.0;

            t0 = now_ns();
            for (int r = 0; r < 16; r++) { sink += walk_tzcnt(words, vals, WALK_WORDS); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) w2[t] = (double)(t1 - t0) / 16000.0;
        }
        char l1[64], l2[64];
        snprintf(l1, sizeof(l1), "Sparse walk 64K @%u%% (plain)", pct);
        snprintf(l2, sizeof(l2), "Sparse walk 64K @%u%% (tzcnt+blsr)", pct);
        double mw1 = stats_report(l1, w1, TRIALS, "us");
        double mw2 = stats_report(l2, w2, TRIALS, "us");
        printf("  -> speedup: %.2fx\n", mw1 / mw2);
    }

    // 5. Trap check: bts [mem], reg vs register load-or-store
    uint32_t *idx = aligned_alloc_bytes(64, WALK_BITS * sizeof(uint32_t));
    for (uint32_t i = 0; i < WALK_BITS; i++) idx[i] = (uint32_t)(splitmix64(&rng) % POOL_PAGES);
    double b1[TRIALS], b2[TRIALS];
    for (int t = -WARMUP; t < TRIALS; t++) {
        memset(bm, 0, POOL_BYTES);
        uint64_t t0 = now_ns();
        mark_reg_or(bm, idx, WALK_BITS);
        uint64_t t1 = now_ns();
        if (t >= 0) b1[t] = (double)(t1 - t0) / (double)WALK_BITS;

        memset(bm, 0, POOL_BYTES);
        t0 = now_ns();
        mark_bts_mem(bm, idx, WALK_BITS);
        t1 = now_ns();
        if (t >= 0) b2[t] = (double)(t1 - t0) / (double)WALK_BITS;
    }
    double mb1 = stats_report("mark 64K random (load+or+store)", b1, TRIALS, "ns/op");
    double mb2 = stats_report("mark 64K random (bts [mem], reg)", b2, TRIALS, "ns/op");
    printf("  -> bts/reg ratio: %.2fx (lower = faster)\n", mb2 / mb1);

    aligned_free_bytes(bm);
    aligned_free_bytes(vals);
    aligned_free_bytes(idx);
    return 0;
}
