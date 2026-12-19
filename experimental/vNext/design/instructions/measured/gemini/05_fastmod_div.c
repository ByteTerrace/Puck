#include "common.h"

#define N_ELEM 4096
#define WARMUP 5
#define TRIALS 31
#define VERIFY_N 2000000

// Hardware 32-bit unsigned remainder (prevents clang from constant-folding)
static inline uint32_t hw_mod_u32(uint32_t n, uint32_t d) {
    uint32_t q, r;
    __asm__("xorl %%edx, %%edx\n\t"
            "divl %2"
            : "=a"(q), "=d"(r)
            : "r"(d), "a"(n)
            : "cc");
    return r;
}

static inline uint64_t hw_mod_u64(uint64_t n, uint64_t d) {
    uint64_t q, r;
    __asm__("xorq %%rdx, %%rdx\n\t"
            "divq %2"
            : "=a"(q), "=d"(r)
            : "r"(d), "a"(n)
            : "cc");
    return r;
}

static inline uint64_t hw_div_u64(uint64_t n, uint64_t d) {
    uint64_t q, r;
    __asm__("xorq %%rdx, %%rdx\n\t"
            "divq %2"
            : "=a"(q), "=d"(r)
            : "r"(d), "a"(n)
            : "cc");
    return q;
}

// Lemire direct fastmod (Lemire, Kaser, Kurz 2019): exact for all 32-bit n and d >= 1
static inline uint64_t fastmod_compute_c32(uint32_t d) {
    return (uint64_t)0xFFFFFFFFFFFFFFFFULL / d + 1ULL;
}

static inline uint32_t fastmod_u32(uint32_t n, uint64_t c, uint32_t d) {
    uint64_t lowbits = c * (uint64_t)n;
    return (uint32_t)(((unsigned __int128)lowbits * (unsigned __int128)d) >> 64);
}

// Granlund-Montgomery style exact remainder via quotient multiply-shift (works for u32 d >= 2)
typedef struct { uint64_t magic; uint32_t shift; uint32_t d; } gm32_t;
static inline gm32_t gm32_init(uint32_t d) {
    if (d == 1u) return (gm32_t){0, 0, 1};
    uint32_t l = 32u - (uint32_t)__builtin_clz(d - 1u);
    uint64_t rem = 0;
    uint64_t hi = (l >= 32u) ? (1ULL << (l - 32u)) : 0ULL;
    uint64_t lo = (l >= 32u) ? 0ULL : (1ULL << (32u + l));
    uint64_t m = udiv128_by_u64(hi, lo, d, &rem) + 1ULL;
    return (gm32_t){m, 32u + l, d};
}
static inline uint32_t gm32_mod(uint32_t n, gm32_t g) {
    uint32_t q = (uint32_t)(((unsigned __int128)n * g.magic) >> g.shift);
    return n - q * g.d;
}

// Precomputed 128-bit reciprocal for runtime u64 t % rate (Scheduler.kept)
typedef struct { uint64_t mul; uint32_t shift; uint64_t d; } div64_t;
static inline div64_t div64_init(uint64_t d) {
    uint32_t l = (d <= 1) ? 0u : (64u - (uint32_t)__builtin_clzll(d - 1u));
    // Compute ceil(2^(64+l) / d) mod 2^64 (for d in [3..2^63], non-power-of-two).
    // Note: 2^(64+l) / d = 2^64 * (2^l / d). Divide 2^l by d first, then remainder * 2^64 by d.
    uint64_t hi = 1ULL << l;
    uint64_t r1 = hi % d;
    uint64_t r2 = 0;
    uint64_t qlo = udiv128_by_u64(r1, 0ULL, d, &r2);
    if (r2 != 0) qlo++;
    return (div64_t){qlo, l, d};
}

static inline uint64_t div64_mod(uint64_t n, div64_t p) {
    uint64_t t1 = (uint64_t)(((unsigned __int128)n * p.mul) >> 64);
    uint64_t q = (t1 + ((n - t1) >> 1)) >> (p.shift - 1u);
    return n - q * p.d;
}

// Bytes.decimal: plain (src/std/bytes.puck:88-102) with hardware div/mod vs clang magic vs 2-digit table
static const char DIGITS2[201] =
    "0001020304050607080910111213141516171819"
    "2021222324252627282930313233343536373839"
    "4041424344454647484950515253545556575859"
    "6061626364656667686970717273747576777879"
    "8081828384858687888990919293949596979899";

static NOINLINE uint64_t decimal_hwdiv(char *to, uint64_t v) {
    char scratch[24];
    uint64_t n = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint64_t i = 0; i < 20; i++) {
        uint64_t r = hw_mod_u64(v, 10);
        v = hw_div_u64(v, 10);
        scratch[i] = (char)('0' + r);
        n = i + 1;
        if (v == 0) break;
    }
    for (uint64_t i = 0; i < n; i++) to[i] = scratch[n - 1 - i];
    to[n] = '\0';
    return n;
}

static NOINLINE uint64_t decimal_clang(char *to, uint64_t v) {
    char scratch[24];
    uint64_t n = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint64_t i = 0; i < 20; i++) {
        scratch[i] = (char)('0' + (v % 10));
        v /= 10;
        n = i + 1;
        if (v == 0) break;
    }
    for (uint64_t i = 0; i < n; i++) to[i] = scratch[n - 1 - i];
    to[n] = '\0';
    return n;
}

static NOINLINE uint64_t decimal_2digit(char *to, uint64_t v) {
    char scratch[24];
    char *p = scratch + 22;
    *p = '\0';
    while (v >= 100) {
        uint64_t q = v / 100;
        uint64_t r = v - q * 100;
        v = q;
        p -= 2;
        memcpy(p, DIGITS2 + r * 2, 2);
    }
    if (v >= 10) {
        p -= 2;
        memcpy(p, DIGITS2 + v * 2, 2);
    } else {
        *--p = (char)('0' + v);
    }
    uint64_t n = (uint64_t)((scratch + 22) - p);
    memcpy(to, p, n + 1);
    return n;
}

static NOINLINE uint32_t bench_hw_mod32(const uint32_t *a, int n, uint32_t d) {
    uint32_t s = 0;
    for (int i = 0; i < n; i++) s += hw_mod_u32(a[i], d);
    return s;
}

static NOINLINE uint32_t bench_gm32(const uint32_t *a, int n, gm32_t g) {
    uint32_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += gm32_mod(a[i], g);
    return s;
}

static NOINLINE uint32_t bench_fm32(const uint32_t *a, int n, uint64_t c, uint32_t d) {
    uint32_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += fastmod_u32(a[i], c, d);
    return s;
}

static NOINLINE uint64_t bench_hw_mod64(const uint64_t *a, int n, uint64_t d) {
    uint64_t s = 0;
    for (int i = 0; i < n; i++) s += hw_mod_u64(a[i], d);
    return s;
}

static NOINLINE uint64_t bench_div64_mod(const uint64_t *a, int n, div64_t p) {
    uint64_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += div64_mod(a[i], p);
    return s;
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    uint64_t rng = 0x1122334455667788ULL;
    const uint32_t d32s[] = {3, 6, 60, 1000};
    const uint64_t d64s[] = {30, 60, 90, 120, 144};

    // Verify fastmod & gm32 & div64_mod
    for (int di = 0; di < 4; di++) {
        uint32_t d = d32s[di];
        uint64_t c = fastmod_compute_c32(d);
        gm32_t g = gm32_init(d);
        uint32_t edges[] = {0, 1, d - 1, d, d + 1, UINT32_MAX - 1, UINT32_MAX};
        for (size_t e = 0; e < sizeof(edges) / sizeof(edges[0]); e++) {
            uint32_t n = edges[e];
            if (fastmod_u32(n, c, d) != n % d || gm32_mod(n, g) != n % d) {
                printf("FAIL mod32 edge d=%u n=%u\n", d, n);
                return 1;
            }
        }
        for (int i = 0; i < VERIFY_N / 4; i++) {
            uint32_t n = (uint32_t)splitmix64(&rng);
            if (fastmod_u32(n, c, d) != n % d || gm32_mod(n, g) != n % d) {
                printf("FAIL mod32 d=%u n=%u fm=%u gm=%u ref=%u\n",
                       d, n, fastmod_u32(n, c, d), gm32_mod(n, g), n % d);
                return 1;
            }
        }
    }
    for (int di = 0; di < 5; di++) {
        uint64_t d = d64s[di];
        div64_t p = div64_init(d);
        uint64_t edges[] = {0, 1, d - 1, d, d + 1, UINT64_MAX - 1, UINT64_MAX};
        for (size_t e = 0; e < sizeof(edges) / sizeof(edges[0]); e++) {
            uint64_t n = edges[e];
            if (div64_mod(n, p) != n % d) {
                printf("FAIL mod64 edge d=%llu n=%llu got=%llu ref=%llu\n",
                       (unsigned long long)d, (unsigned long long)n,
                       (unsigned long long)div64_mod(n, p), (unsigned long long)(n % d));
                return 1;
            }
        }
        for (int i = 0; i < VERIFY_N / 5; i++) {
            uint64_t n = splitmix64(&rng);
            if (div64_mod(n, p) != n % d) {
                printf("FAIL mod64 d=%llu n=%llu\n", (unsigned long long)d, (unsigned long long)n);
                return 1;
            }
        }
    }
    // Verify decimal
    char b1[32], b2[32], b3[32];
    uint64_t dec_edges[] = {0, 1, 9, 10, 99, 100, 999, 1000, 999999, 1234567890123456789ULL, UINT64_MAX};
    for (size_t i = 0; i < sizeof(dec_edges) / sizeof(dec_edges[0]); i++) {
        uint64_t n1 = decimal_hwdiv(b1, dec_edges[i]);
        uint64_t n2 = decimal_clang(b2, dec_edges[i]);
        uint64_t n3 = decimal_2digit(b3, dec_edges[i]);
        if (n1 != n2 || n1 != n3 || strcmp(b1, b2) != 0 || strcmp(b1, b3) != 0) {
            printf("FAIL decimal edge %llu: '%s' '%s' '%s'\n", (unsigned long long)dec_edges[i], b1, b2, b3);
            return 1;
        }
    }
    for (int i = 0; i < 100000; i++) {
        uint64_t v = splitmix64(&rng);
        if ((i & 3) == 0) v %= 1000000ULL;
        uint64_t n1 = decimal_hwdiv(b1, v);
        uint64_t n3 = decimal_2digit(b3, v);
        if (n1 != n3 || strcmp(b1, b3) != 0) {
            printf("FAIL decimal rand %llu\n", (unsigned long long)v);
            return 1;
        }
    }
    printf("Verified: mod32/mod64 (%d random + edges) and decimal (100K + edges), 0 mismatches\n", VERIFY_N);

    uint32_t *a32 = aligned_alloc_bytes(64, N_ELEM * sizeof(uint32_t));
    uint64_t *a64 = aligned_alloc_bytes(64, N_ELEM * sizeof(uint64_t));
    uint64_t *adec = aligned_alloc_bytes(64, N_ELEM * sizeof(uint64_t));
    for (int i = 0; i < N_ELEM; i++) {
        a32[i] = (uint32_t)splitmix64(&rng);
        a64[i] = splitmix64(&rng);
        // Mix of realistic timestamps/counts and huge u64
        adec[i] = (i & 3) == 0 ? splitmix64(&rng) : (splitmix64(&rng) % 100000000ULL);
    }

    printf("--- Part A: u32 modulo (3, 6, 60, 1000) ---\n");
    const int REPS = 256;
    uint64_t sink = 0;
    for (int di = 0; di < 4; di++) {
        uint32_t d = d32s[di];
        uint64_t c = fastmod_compute_c32(d);
        gm32_t g = gm32_init(d);
        double sh[TRIALS], sg[TRIALS], sf[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < REPS / 2; r++) { sink += bench_hw_mod32(a32, N_ELEM, d); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) sh[t] = (double)(t1 - t0) / (double)((REPS / 2) * N_ELEM);

            t0 = now_ns();
            for (int r = 0; r < REPS; r++) { sink += bench_gm32(a32, N_ELEM, g); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) sg[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

            t0 = now_ns();
            for (int r = 0; r < REPS; r++) { sink += bench_fm32(a32, N_ELEM, c, d); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) sf[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);
        }
        char l1[48], l2[48], l3[48];
        snprintf(l1, sizeof(l1), "u32 %% %u (hw div)", d);
        snprintf(l2, sizeof(l2), "u32 %% %u (Granlund-Montgomery)", d);
        snprintf(l3, sizeof(l3), "u32 %% %u (Lemire fastmod)", d);
        double mh = stats_report(l1, sh, TRIALS, "ns/op");
        double mg = stats_report(l2, sg, TRIALS, "ns/op");
        double mf = stats_report(l3, sf, TRIALS, "ns/op");
        printf("  -> vs hw div: GM %.2fx, fastmod %.2fx (GM/fm=%.2fx)\n", mh / mg, mh / mf, mg / mf);
    }

    printf("--- Part B: u64 runtime t %% rate (rate=60) ---\n");
    {
        uint64_t d = 60;
        div64_t p = div64_init(d);
        double sh[TRIALS], sp[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < REPS / 4; r++) { sink += bench_hw_mod64(a64, N_ELEM, d); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) sh[t] = (double)(t1 - t0) / (double)((REPS / 4) * N_ELEM);

            t0 = now_ns();
            for (int r = 0; r < REPS; r++) { sink += bench_div64_mod(a64, N_ELEM, p); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) sp[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);
        }
        double mh = stats_report("u64 t % 60 (hw divq)", sh, TRIALS, "ns/op");
        double mp = stats_report("u64 t % 60 (precomputed reciprocal)", sp, TRIALS, "ns/op");
        printf("  -> speedup: %.2fx\n", mh / mp);
    }

    printf("--- Part C: Bytes.decimal (u64) ---\n");
    {
        char buf[32];
        double sd1[TRIALS], sd2[TRIALS], sd3[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < 16; r++) for (int i = 0; i < N_ELEM; i++) sink += decimal_hwdiv(buf, adec[i]);
            uint64_t t1 = now_ns();
            if (t >= 0) sd1[t] = (double)(t1 - t0) / (double)(16 * N_ELEM);

            t0 = now_ns();
            for (int r = 0; r < 16; r++) for (int i = 0; i < N_ELEM; i++) sink += decimal_clang(buf, adec[i]);
            t1 = now_ns();
            if (t >= 0) sd2[t] = (double)(t1 - t0) / (double)(16 * N_ELEM);

            t0 = now_ns();
            for (int r = 0; r < 32; r++) for (int i = 0; i < N_ELEM; i++) sink += decimal_2digit(buf, adec[i]);
            t1 = now_ns();
            if (t >= 0) sd3[t] = (double)(t1 - t0) / (double)(32 * N_ELEM);
        }
        double m1 = stats_report("Bytes.decimal (hw divq /10)", sd1, TRIALS, "ns/val");
        double m2 = stats_report("Bytes.decimal (clang magic /10)", sd2, TRIALS, "ns/val");
        double m3 = stats_report("Bytes.decimal (2-digit table /100)", sd3, TRIALS, "ns/val");
        printf("  -> speedup: vs hwdiv %.2fx, vs clang-magic %.2fx\n", m1 / m3, m2 / m3);
    }

    clobber_u64(&sink);
    aligned_free_bytes(a32);
    aligned_free_bytes(a64);
    aligned_free_bytes(adec);
    return 0;
}
