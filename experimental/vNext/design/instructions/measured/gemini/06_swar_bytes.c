#include "common.h"

#define N_STR 4096
#define WARMUP 5
#define TRIALS 31

// Plain Bytes.number (src/std/bytes.puck:105-116)
// Note: matches saturating arithmetic semantics and 0xFFFFFFFFFFFFFFFF on invalid
static NOINLINE uint64_t number_plain(const char *s, uint64_t count) {
    if (count == 0 || count > 19) return UINT64_MAX;
    if (count > 1 && s[0] == '0') return UINT64_MAX;
    uint64_t v = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint64_t i = 0; i < count; i++) {
        uint8_t c = (uint8_t)s[i];
        if (c < '0' || c > '9') return UINT64_MAX;
        unsigned __int128 next = (unsigned __int128)v * 10u + (uint32_t)(c - '0');
        v = (next > UINT64_MAX) ? UINT64_MAX : (uint64_t)next;
    }
    return v;
}

// Branchless 8-digit SWAR chunk check & parse (Lemire / Langdale)
static inline bool swar_is_8_digits(uint64_t val) {
    return (((val + 0x4646464646464646ULL) | (val - 0x3030303030303030ULL)) & 0x8080808080808080ULL) == 0ULL;
}

static inline uint64_t swar_parse_8_digits(uint64_t val) {
    val -= 0x3030303030303030ULL;
    val = ((val * 2561ULL) >> 8) & 0x00ff00ff00ff00ffULL;
    val = ((val * 6553601ULL) >> 16) & 0x0000ffff0000ffffULL;
    return (val * 42949672960001ULL) >> 32;
}

// Note: uses exact 19-digit safety (max value 9,999,999,999,999,999,999 < UINT64_MAX = 18,446,744,073,709,551,615)
// Wait: 19 digits starting with '1'..'9' can exceed UINT64_MAX (e.g. 1999999999999999999), in which case plain saturates!
static NOINLINE uint64_t number_swar(const char *s, uint64_t count) {
    if (count == 0 || count > 19) return UINT64_MAX;
    if (count > 1 && s[0] == '0') return UINT64_MAX;
    uint64_t v = 0;
    uint64_t i = 0;
    if (count >= 16) {
        uint64_t c0, c1;
        memcpy(&c0, s, 8);
        memcpy(&c1, s + 8, 8);
        if (!swar_is_8_digits(c0) || !swar_is_8_digits(c1)) return UINT64_MAX;
        v = swar_parse_8_digits(c0) * 100000000ULL + swar_parse_8_digits(c1);
        i = 16;
    } else if (count >= 8) {
        uint64_t c0;
        memcpy(&c0, s, 8);
        if (!swar_is_8_digits(c0)) return UINT64_MAX;
        v = swar_parse_8_digits(c0);
        i = 8;
    }
    for (; i < count; i++) {
        uint8_t c = (uint8_t)s[i];
        if (c < '0' || c > '9') return UINT64_MAX;
        unsigned __int128 next = (unsigned __int128)v * 10u + (uint32_t)(c - '0');
        v = (next > UINT64_MAX) ? UINT64_MAX : (uint64_t)next;
    }
    return v;
}

// ---- Part B: Bytes.equal / blank / order ----
static NOINLINE bool equal_plain(const uint8_t *a, const uint8_t *b, uint64_t n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint64_t i = 0; i < n; i++) {
        if (a[i] != b[i]) return false;
    }
    return true;
}

static NOINLINE bool blank_plain(const uint8_t *a, uint64_t n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint64_t i = 0; i < n; i++) {
        if (a[i] != 0) return false;
    }
    return true;
}

static NOINLINE int order_plain(const uint8_t *a, uint64_t na, const uint8_t *b, uint64_t nb) {
    uint64_t m = na < nb ? na : nb;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint64_t i = 0; i < m; i++) {
        if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
    }
    return na == nb ? 0 : (na < nb ? -1 : 1);
}

static NOINLINE bool equal_fast(const uint8_t *a, const uint8_t *b, uint64_t n) {
    if (n <= 8) {
        if (n >= 4) {
            uint32_t a0, a1, b0, b1;
            memcpy(&a0, a, 4); memcpy(&a1, a + n - 4, 4);
            memcpy(&b0, b, 4); memcpy(&b1, b + n - 4, 4);
            return ((a0 ^ b0) | (a1 ^ b1)) == 0;
        }
        for (uint64_t i = 0; i < n; i++) if (a[i] != b[i]) return false;
        return true;
    }
    if (n <= 32) {
        if (n <= 16) {
            uint64_t a0, a1, b0, b1;
            memcpy(&a0, a, 8); memcpy(&a1, a + n - 8, 8);
            memcpy(&b0, b, 8); memcpy(&b1, b + n - 8, 8);
            return ((a0 ^ b0) | (a1 ^ b1)) == 0;
        }
        __m128i x0 = _mm_xor_si128(_mm_loadu_si128((const __m128i *)a), _mm_loadu_si128((const __m128i *)b));
        __m128i x1 = _mm_xor_si128(_mm_loadu_si128((const __m128i *)(a + n - 16)), _mm_loadu_si128((const __m128i *)(b + n - 16)));
        __m128i x = _mm_or_si128(x0, x1);
        return _mm_testz_si128(x, x) != 0;
    }
    uint64_t i = 0;
    for (; i + 32 <= n; i += 32) {
        __m256i va = _mm256_loadu_si256((const __m256i *)(a + i));
        __m256i vb = _mm256_loadu_si256((const __m256i *)(b + i));
        __m256i eq = _mm256_cmpeq_epi8(va, vb);
        if (_mm256_movemask_epi8(eq) != -1) return false;
    }
    if (i < n) {
        __m256i va = _mm256_loadu_si256((const __m256i *)(a + n - 32));
        __m256i vb = _mm256_loadu_si256((const __m256i *)(b + n - 32));
        return _mm256_movemask_epi8(_mm256_cmpeq_epi8(va, vb)) == -1;
    }
    return true;
}

static NOINLINE bool blank_fast(const uint8_t *a, uint64_t n) {
    if (n <= 8) {
        if (n >= 4) {
            uint32_t a0, a1;
            memcpy(&a0, a, 4); memcpy(&a1, a + n - 4, 4);
            return (a0 | a1) == 0;
        }
        for (uint64_t i = 0; i < n; i++) if (a[i] != 0) return false;
        return true;
    }
    if (n <= 32) {
        if (n <= 16) {
            uint64_t a0, a1;
            memcpy(&a0, a, 8); memcpy(&a1, a + n - 8, 8);
            return (a0 | a1) == 0;
        }
        __m128i x = _mm_or_si128(_mm_loadu_si128((const __m128i *)a), _mm_loadu_si128((const __m128i *)(a + n - 16)));
        return _mm_testz_si128(x, x) != 0;
    }
    uint64_t i = 0;
    for (; i + 32 <= n; i += 32) {
        __m256i va = _mm256_loadu_si256((const __m256i *)(a + i));
        if (!_mm256_testz_si256(va, va)) return false;
    }
    if (i < n) {
        __m256i va = _mm256_loadu_si256((const __m256i *)(a + n - 32));
        return _mm256_testz_si256(va, va) != 0;
    }
    return true;
}

static NOINLINE int order_fast(const uint8_t *a, uint64_t na, const uint8_t *b, uint64_t nb) {
    uint64_t m = na < nb ? na : nb;
    uint64_t i = 0;
    for (; i + 32 <= m; i += 32) {
        __m256i va = _mm256_loadu_si256((const __m256i *)(a + i));
        __m256i vb = _mm256_loadu_si256((const __m256i *)(b + i));
        uint32_t neq = (uint32_t)~_mm256_movemask_epi8(_mm256_cmpeq_epi8(va, vb));
        if (neq != 0) {
            uint64_t idx = i + (uint32_t)__builtin_ctz(neq);
            return a[idx] < b[idx] ? -1 : 1;
        }
    }
    for (; i < m; i++) {
        if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
    }
    return na == nb ? 0 : (na < nb ? -1 : 1);
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    uint64_t rng = 0x55aa55aa12345678ULL;
    // 1. Verify SWAR Bytes.number on 200,000 random strings (valid, leading zero, invalid char, >UINT64_MAX)
    char tmp[32];
    for (int t = 0; t < 200000; t++) {
        uint64_t len = (splitmix64(&rng) % 21u);
        for (uint64_t i = 0; i < len; i++) tmp[i] = (char)('0' + (splitmix64(&rng) % 10u));
        if (len > 0 && (t % 7) == 0) tmp[0] = '0';
        if (len > 0 && (t % 11) == 0) tmp[splitmix64(&rng) % len] = 'a';
        if (len > 0 && (t % 13) == 0) tmp[splitmix64(&rng) % len] = '/';
        if (len > 0 && (t % 17) == 0) tmp[splitmix64(&rng) % len] = ':';
        if (number_plain(tmp, len) != number_swar(tmp, len)) {
            printf("FAIL number len=%llu\n", (unsigned long long)len);
            return 1;
        }
    }
    // Verify equal / blank / order across lengths 0..64 + 4096
    uint8_t *ba = aligned_alloc_bytes(64, 4096);
    uint8_t *bb = aligned_alloc_bytes(64, 4096);
    for (int t = 0; t < 50000; t++) {
        uint64_t len = (t < 1000) ? (uint64_t)(t % 65) : (uint64_t)(splitmix64(&rng) % 128u);
        for (uint64_t i = 0; i < len; i++) { ba[i] = (uint8_t)splitmix64(&rng); bb[i] = ba[i]; }
        if ((t & 1) && len > 0) bb[splitmix64(&rng) % len] ^= (uint8_t)((splitmix64(&rng) % 255u) + 1u);
        if (equal_plain(ba, bb, len) != equal_fast(ba, bb, len)) { printf("FAIL equal len=%llu\n", (unsigned long long)len); return 1; }
        if (order_plain(ba, len, bb, len) != order_fast(ba, len, bb, len)) { printf("FAIL order len=%llu\n", (unsigned long long)len); return 1; }
        if ((t & 3) == 0) memset(ba, 0, len);
        if (blank_plain(ba, len) != blank_fast(ba, len)) { printf("FAIL blank len=%llu\n", (unsigned long long)len); return 1; }
    }
    printf("Verified: Bytes.number (200K) + equal/blank/order (50K), 0 mismatches\n");

    // 2. Benchmark Bytes.number (lengths 8..19, 90% valid, 10% invalid)
    char (*strs)[24] = aligned_alloc_bytes(64, N_STR * 24);
    uint8_t *lens = aligned_alloc_bytes(64, N_STR);
    for (int i = 0; i < N_STR; i++) {
        uint8_t len = (uint8_t)(8u + (splitmix64(&rng) % 12u)); // 8..19
        lens[i] = len;
        strs[i][0] = (char)('1' + (splitmix64(&rng) % 9u));
        for (uint8_t j = 1; j < len; j++) strs[i][j] = (char)('0' + (splitmix64(&rng) % 10u));
        if ((i % 10) == 0) strs[i][splitmix64(&rng) % len] = 'x';
    }
    printf("--- Part A: Bytes.number (8-19 digits, 10%% invalid) ---\n");
    double sn1[TRIALS], sn2[TRIALS];
    uint64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        for (int r = 0; r < 16; r++) for (int i = 0; i < N_STR; i++) sink ^= number_plain(strs[i], lens[i]);
        uint64_t t1 = now_ns();
        if (t >= 0) sn1[t] = (double)(t1 - t0) / (double)(16 * N_STR);

        t0 = now_ns();
        for (int r = 0; r < 16; r++) for (int i = 0; i < N_STR; i++) sink ^= number_swar(strs[i], lens[i]);
        t1 = now_ns();
        if (t >= 0) sn2[t] = (double)(t1 - t0) / (double)(16 * N_STR);
    }
    double mn1 = stats_report("Bytes.number (plain byte loop)", sn1, TRIALS, "ns/str");
    double mn2 = stats_report("Bytes.number (SWAR 8-digit)", sn2, TRIALS, "ns/str");
    printf("  -> speedup: %.2fx\n", mn1 / mn2);

    // 3. Benchmark equal / blank / order at 6, 16, 32, 4096 bytes
    printf("--- Part B: Bytes.equal / blank / order ---\n");
    const uint64_t sizes[] = {6, 16, 32, 4096};
    for (int si = 0; si < 4; si++) {
        uint64_t sz = sizes[si];
        for (uint64_t i = 0; i < sz; i++) { ba[i] = (uint8_t)splitmix64(&rng); bb[i] = ba[i]; }
        int reps = (sz == 4096) ? 2048 : 65536;
        double se1[TRIALS], se2[TRIALS], sb1[TRIALS], sb2[TRIALS], so1[TRIALS], so2[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < reps; r++) { sink += (uint64_t)equal_plain(ba, bb, sz); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) se1[t] = (double)(t1 - t0) / (double)reps;

            t0 = now_ns();
            for (int r = 0; r < reps; r++) { sink += (uint64_t)equal_fast(ba, bb, sz); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) se2[t] = (double)(t1 - t0) / (double)reps;
        }
        memset(ba, 0, sz);
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < reps; r++) { sink += (uint64_t)blank_plain(ba, sz); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) sb1[t] = (double)(t1 - t0) / (double)reps;

            t0 = now_ns();
            for (int r = 0; r < reps; r++) { sink += (uint64_t)blank_fast(ba, sz); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) sb2[t] = (double)(t1 - t0) / (double)reps;
        }
        for (uint64_t i = 0; i < sz; i++) { ba[i] = (uint8_t)splitmix64(&rng); bb[i] = ba[i]; }
        if (sz == 4096) bb[sz - 5] ^= 1;
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < reps; r++) { sink += (uint64_t)order_plain(ba, sz, bb, sz); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) so1[t] = (double)(t1 - t0) / (double)reps;

            t0 = now_ns();
            for (int r = 0; r < reps; r++) { sink += (uint64_t)order_fast(ba, sz, bb, sz); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) so2[t] = (double)(t1 - t0) / (double)reps;
        }
        char l1[48], l2[48];
        snprintf(l1, sizeof(l1), "equal %lluB (plain)", (unsigned long long)sz);
        snprintf(l2, sizeof(l2), "equal %lluB (head+tail/AVX2)", (unsigned long long)sz);
        double me1 = stats_report(l1, se1, TRIALS, "ns");
        double me2 = stats_report(l2, se2, TRIALS, "ns");
        printf("  -> equal speedup: %.1fx\n", me1 / me2);
        snprintf(l1, sizeof(l1), "blank %lluB (plain)", (unsigned long long)sz);
        snprintf(l2, sizeof(l2), "blank %lluB (head+tail/AVX2)", (unsigned long long)sz);
        double mb1 = stats_report(l1, sb1, TRIALS, "ns");
        double mb2 = stats_report(l2, sb2, TRIALS, "ns");
        printf("  -> blank speedup: %.1fx\n", mb1 / mb2);
        if (sz >= 32) {
            snprintf(l1, sizeof(l1), "order %lluB (plain)", (unsigned long long)sz);
            snprintf(l2, sizeof(l2), "order %lluB (AVX2+tzcnt)", (unsigned long long)sz);
            double mo1 = stats_report(l1, so1, TRIALS, "ns");
            double mo2 = stats_report(l2, so2, TRIALS, "ns");
            printf("  -> order speedup: %.1fx\n", mo1 / mo2);
        }
    }

    clobber_u64(&sink);
    aligned_free_bytes(strs); aligned_free_bytes(lens);
    aligned_free_bytes(ba); aligned_free_bytes(bb);
    return 0;
}
