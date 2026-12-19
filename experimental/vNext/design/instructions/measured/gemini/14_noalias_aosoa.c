#include "common.h"

#define WARMUP 5
#define TRIALS 25
#define N_SMALL 256
#define N_LARGE 16384
#define MAX_FIXED INT64_MAX

// Slice constants (spec/arithmetic.md §2, worlds/slice/slice.puck)
#define DRAG  58982LL  // 0.9
#define ACCEL 262LL    // 0.004
#define UNIT  1LL      // 2^-16
#define ONE   65536LL  // 1.0

typedef struct {
    int64_t px, py, vx, vy;
    int64_t hp, mass, tag, flags; // cold fields in the same 64B struct
} body_aos_t;

typedef struct {
    int64_t px[4], py[4], vx[4], vy[4]; // hot AoSoA-4 tile (128B = 2 cache lines)
} tile4_t;

typedef struct {
    int64_t drag, accel, unit, one;
    int64_t dx, dy;
} sim_env_t;

static inline int64_t ref_mul(int64_t a, int64_t b) {
    __int128 p = (__int128)a * (__int128)b;
    int neg = p < 0;
    unsigned __int128 m = neg ? (unsigned __int128)(0 - p) : (unsigned __int128)p;
    unsigned __int128 q = m >> 16;
    if ((m & 0xFFFFu) > 0x8000u || ((m & 0xFFFFu) == 0x8000u && (q & 1u))) q++;
    if (q > (unsigned __int128)MAX_FIXED) return neg ? -MAX_FIXED : MAX_FIXED;
    return neg ? -(int64_t)q : (int64_t)q;
}

static inline int64_t ref_add(int64_t a, int64_t b) {
    __int128 s = (__int128)a + (__int128)b;
    if (s > MAX_FIXED) return MAX_FIXED;
    if (s < -MAX_FIXED) return -MAX_FIXED;
    return (int64_t)s;
}

static inline int64_t ref_sub(int64_t a, int64_t b) {
    __int128 s = (__int128)a - (__int128)b;
    if (s > MAX_FIXED) return MAX_FIXED;
    if (s < -MAX_FIXED) return -MAX_FIXED;
    return (int64_t)s;
}

static inline int64_t ref_clamp(int64_t x, int64_t lo, int64_t hi) {
    if (x < lo) x = lo;
    if (x > hi) x = hi;
    return x;
}

// 1. AoS C WITHOUT restrict, canonical 128-bit Q48.16 (models clang without no-alias/range proofs)
static NOINLINE void tick_aos_no_alias_off(body_aos_t *bodies, sim_env_t *env, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) {
        // Because bodies and env may alias, every env field must be reloaded after writes.
        int64_t vx = bodies[i].vx;
        int64_t nx = ref_add(ref_mul(vx, env->drag), ref_mul(env->dx, env->accel));
        nx = ref_sub(nx, ref_clamp(vx, -env->unit, env->unit));
        bodies[i].vx = nx;
        bodies[i].px = ref_clamp(ref_add(bodies[i].px, nx), -env->one, env->one);

        int64_t vy = bodies[i].vy;
        int64_t ny = ref_add(ref_mul(vy, env->drag), ref_mul(env->dy, env->accel));
        ny = ref_sub(ny, ref_clamp(vy, -env->unit, env->unit));
        bodies[i].vy = ny;
        bodies[i].py = ref_clamp(ref_add(bodies[i].py, ny), -env->one, env->one);
    }
}

// Exact range-proved scalar Q48.16 mul when |a|, |b| <= 2^31 - 1
static inline int64_t mul_r64(int64_t a, int64_t b) {
    int64_t p = a * b;
    __asm__("btq $16, %0\n\t"
            "adcq $0x7fff, %0\n\t"
            "sarq $16, %0"
            : "+r"(p)
            :
            : "cc");
    return p;
}

static inline int64_t clamp_i64(int64_t x, int64_t lo, int64_t hi) {
    x = (x < lo) ? lo : x;
    return (x > hi) ? hi : x;
}

// 2. AoS scalar WITH no-alias (hoisted env) + range-proved 64-bit Q48.16
static NOINLINE void tick_aos_proved(body_aos_t *RESTRICT bodies, const sim_env_t *RESTRICT env, int n) {
    int64_t drag = env->drag, unit = env->unit, one = env->one;
    int64_t step_x = mul_r64(env->dx, env->accel);
    int64_t step_y = mul_r64(env->dy, env->accel);
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) {
        int64_t vx = bodies[i].vx;
        int64_t vy = bodies[i].vy;
        int64_t nx = mul_r64(vx, drag) + step_x - clamp_i64(vx, -unit, unit);
        int64_t ny = mul_r64(vy, drag) + step_y - clamp_i64(vy, -unit, unit);
        bodies[i].vx = nx;
        bodies[i].vy = ny;
        bodies[i].px = clamp_i64(bodies[i].px + nx, -one, one);
        bodies[i].py = clamp_i64(bodies[i].py + ny, -one, one);
    }
}

static inline __m256i avx2_mul_r64(__m256i a, __m256i b) {
    const __m256i one = _mm256_set1_epi64x(1);
    const __m256i half_m1 = _mm256_set1_epi64x(0x7FFF);
    const __m256i sign63 = _mm256_set1_epi64x((int64_t)(1ULL << 63));
    const __m256i bias47 = _mm256_set1_epi64x((int64_t)(1ULL << 47));
    __m256i p = _mm256_mul_epi32(a, b);
    __m256i odd = _mm256_and_si256(_mm256_srli_epi64(p, 16), one);
    __m256i biased = _mm256_add_epi64(p, _mm256_add_epi64(odd, half_m1));
    return _mm256_sub_epi64(_mm256_srli_epi64(_mm256_xor_si256(biased, sign63), 16), bias47);
}

static inline __m256i avx2_clamp_i64(__m256i x, __m256i lo, __m256i hi) {
    __m256i lt = _mm256_cmpgt_epi64(lo, x);
    x = _mm256_blendv_epi8(x, lo, lt);
    __m256i gt = _mm256_cmpgt_epi64(x, hi);
    return _mm256_blendv_epi8(x, hi, gt);
}

// 3. Composer-owned AoSoA-4 layout + no-alias hoisted env + range-proved AVX2 4-lane Q48.16
static NOINLINE void tick_aosoa_avx2(tile4_t *RESTRICT tiles, const sim_env_t *RESTRICT env, int ntiles) {
    __m256i vdrag = _mm256_set1_epi64x(env->drag);
    __m256i vunit = _mm256_set1_epi64x(env->unit);
    __m256i vneg_unit = _mm256_set1_epi64x(-env->unit);
    __m256i vone = _mm256_set1_epi64x(env->one);
    __m256i vneg_one = _mm256_set1_epi64x(-env->one);
    __m256i vsx = _mm256_set1_epi64x(mul_r64(env->dx, env->accel));
    __m256i vsy = _mm256_set1_epi64x(mul_r64(env->dy, env->accel));
    for (int t = 0; t < ntiles; t++) {
        __m256i px = _mm256_load_si256((const __m256i *)tiles[t].px);
        __m256i py = _mm256_load_si256((const __m256i *)tiles[t].py);
        __m256i vx = _mm256_load_si256((const __m256i *)tiles[t].vx);
        __m256i vy = _mm256_load_si256((const __m256i *)tiles[t].vy);

        __m256i nx = _mm256_sub_epi64(_mm256_add_epi64(avx2_mul_r64(vx, vdrag), vsx),
                                      avx2_clamp_i64(vx, vneg_unit, vunit));
        __m256i ny = _mm256_sub_epi64(_mm256_add_epi64(avx2_mul_r64(vy, vdrag), vsy),
                                      avx2_clamp_i64(vy, vneg_unit, vunit));
        px = avx2_clamp_i64(_mm256_add_epi64(px, nx), vneg_one, vone);
        py = avx2_clamp_i64(_mm256_add_epi64(py, ny), vneg_one, vone);

        _mm256_store_si256((__m256i *)tiles[t].px, px);
        _mm256_store_si256((__m256i *)tiles[t].py, py);
        _mm256_store_si256((__m256i *)tiles[t].vx, nx);
        _mm256_store_si256((__m256i *)tiles[t].vy, ny);
    }
}

static void init_data(body_aos_t *b1, body_aos_t *b2, tile4_t *t4, int n, uint64_t *rng) {
    for (int i = 0; i < n; i++) {
        int64_t px = (int64_t)(splitmix64(rng) % (2u * ONE + 1u)) - ONE;
        int64_t py = (int64_t)(splitmix64(rng) % (2u * ONE + 1u)) - ONE;
        int64_t vx = (int64_t)(splitmix64(rng) % 16385u) - 8192;
        int64_t vy = (int64_t)(splitmix64(rng) % 16385u) - 8192;
        b1[i] = (body_aos_t){px, py, vx, vy, i, 100, i * 3, 1};
        b2[i] = b1[i];
        t4[i >> 2].px[i & 3] = px;
        t4[i >> 2].py[i & 3] = py;
        t4[i >> 2].vx[i & 3] = vx;
        t4[i >> 2].vy[i & 3] = vy;
    }
}

static void run_case(const char *label, int n, int reps, uint64_t *rng) {
    printf("--- %s (%d bodies, %.1f KiB AoS / %.1f KiB hot AoSoA) ---\n",
           label, n, (double)(n * sizeof(body_aos_t)) / 1024.0, (double)((n / 4) * sizeof(tile4_t)) / 1024.0);
    body_aos_t *b1 = aligned_alloc_bytes(64, (size_t)n * sizeof(body_aos_t));
    body_aos_t *b2 = aligned_alloc_bytes(64, (size_t)n * sizeof(body_aos_t));
    tile4_t *t4 = aligned_alloc_bytes(64, (size_t)(n / 4) * sizeof(tile4_t));
    sim_env_t env = {DRAG, ACCEL, UNIT, ONE, 24691LL, -65534LL}; // stick (12345, -32767) -> fixed

    init_data(b1, b2, t4, n, rng);
    // Verify 16 ticks produce bit-exact identical state across all 3 implementations
    for (int tick = 0; tick < 16; tick++) {
        tick_aos_no_alias_off(b1, &env, n);
        tick_aos_proved(b2, &env, n);
        tick_aosoa_avx2(t4, &env, n / 4);
    }
    for (int i = 0; i < n; i++) {
        if (b1[i].px != b2[i].px || b1[i].py != b2[i].py || b1[i].vx != b2[i].vx || b1[i].vy != b2[i].vy ||
            b1[i].px != t4[i >> 2].px[i & 3] || b1[i].py != t4[i >> 2].py[i & 3] ||
            b1[i].vx != t4[i >> 2].vx[i & 3] || b1[i].vy != t4[i >> 2].vy[i & 3]) {
            printf("FAIL mismatch at body %d\n", i);
            exit(1);
        }
    }
    printf("  Verified: %d bodies x 16 ticks, bit-exact across all 3 forms (0 mismatches)\n", n);

    double s1[TRIALS], s2[TRIALS], s3[TRIALS];
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        for (int r = 0; r < reps; r++) { tick_aos_no_alias_off(b1, &env, n); clobber_mem(); }
        uint64_t t1 = now_ns();
        if (t >= 0) s1[t] = (double)(t1 - t0) / (double)((double)reps * n);

        t0 = now_ns();
        for (int r = 0; r < reps; r++) { tick_aos_proved(b2, &env, n); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s2[t] = (double)(t1 - t0) / (double)((double)reps * n);

        t0 = now_ns();
        for (int r = 0; r < reps; r++) { tick_aosoa_avx2(t4, &env, n / 4); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s3[t] = (double)(t1 - t0) / (double)((double)reps * n);
    }
    clobber_ptr(b1); clobber_ptr(b2); clobber_ptr(t4);
    double m1 = stats_report("AoS, no-alias off, 128-bit sat", s1, TRIALS, "ns/body");
    double m2 = stats_report("AoS, no-alias + range64 proved", s2, TRIALS, "ns/body");
    double m3 = stats_report("AoSoA-4 + no-alias + AVX2 proved", s3, TRIALS, "ns/body");
    printf("  -> speedup vs AoS-unproved: range64 %.2fx, AoSoA-4+AVX2 %.2fx (AoSoA/range64=%.2fx)\n",
           m1 / m2, m1 / m3, m2 / m3);

    aligned_free_bytes(b1);
    aligned_free_bytes(b2);
    aligned_free_bytes(t4);
}

int main(void) {
    pin_core(0);
    print_cpu_brand();
    uint64_t rng = 0x42424242deadbeefULL;
    run_case("L1 working set", N_SMALL, 512, &rng);
    run_case("1 MiB AoS / 512 KiB hot AoSoA", N_LARGE, 16, &rng);
    return 0;
}
