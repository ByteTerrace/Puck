#include "common.h"

#define N_ELEM 2048
#define WARMUP 5
#define TRIALS 31
#define VERIFY_N 2000000
#define MAX_FIXED INT64_MAX

static inline int64_t ref_fixed_mul(int64_t a, int64_t b) {
    __int128 p = (__int128)a * (__int128)b;
    int neg = p < 0;
    unsigned __int128 m = neg ? (unsigned __int128)(0 - p) : (unsigned __int128)p;
    unsigned __int128 q = m >> 16;
    unsigned __int128 r = m & 0xFFFFu;
    if (r > 0x8000u || (r == 0x8000u && (q & 1u))) q++;
    if (q > (unsigned __int128)MAX_FIXED) return neg ? -MAX_FIXED : MAX_FIXED;
    return neg ? -(int64_t)q : (int64_t)q;
}

static inline int64_t ref_fixed_add(int64_t a, int64_t b) {
    __int128 s = (__int128)a + (__int128)b;
    if (s > MAX_FIXED) return MAX_FIXED;
    if (s < -MAX_FIXED) return -MAX_FIXED;
    return (int64_t)s;
}

static inline int64_t fixed_mul_128(int64_t a, int64_t b) {
    int64_t lo, hi, r10;
    __asm__("imulq %3\n\t"
            "movq %%rax, %2\n\t"
            "shrq $16, %2\n\t"
            "andl $1, %k2\n\t"
            "addq $0x7fff, %2\n\t"
            "addq %2, %%rax\n\t"
            "adcq $0, %%rdx\n\t"
            "movq %%rdx, %2\n\t"
            "shrdq $16, %%rdx, %%rax\n\t"
            "sarq $63, %2\n\t"
            "sarq $15, %%rdx\n\t"
            "cmpq %2, %%rdx\n\t"
            "jne 1f\n\t"
            "cmpq $1, %%rax\n\t"
            "jo 1f\n\t"
            "jmp 2f\n\t"
            "1:\n\t"
            "movabsq $0x7fffffffffffffff, %%rax\n\t"
            "xorq %2, %%rax\n\t"
            "subq %2, %%rax\n\t"
            "2:"
            : "=a"(lo), "=d"(hi), "=&r"(r10)
            : "r"(b), "a"(a)
            : "cc");
    return lo;
}

// Range-proved scalar Q48.16 mul when |a|, |b| <= 2^31 - 1 (product fits signed 64-bit, never saturates).
// Exact RNE: bt bit 16 -> CF=(p>>16)&1; adc 0x7fff adds 0x7fff + CF; sar 16.
// Wait: check negative two's complement!
// Suppose p = -0x0001_8000 (-1.5 * 2^16). Exact RNE = -2.
//   In two's complement: p = ...FFFE_8000. bit 16 = 0 (even!).
//   p + 0x7fff = ...FFFE_FFFF. sar 16 = -2! Correct!
// Suppose p = -0x0002_8000 (-2.5 * 2^16). Exact RNE = -2.
//   In two's complement: p = ...FFFD_8000. bit 16 = 1 (odd!).
//   p + 0x8000 = ...FFFE_0000. sar 16 = -2! Correct!
// Suppose p = -0x0001_8001 (-1.500015 * 2^16). Exact RNE = -2.
//   p + 0x7fff = ...FFFE_FFFE. sar 16 = -2! Correct!
// Suppose p = -0x0001_7fff (-1.499985 * 2^16). Exact RNE = -1.
//   p + 0x7fff = ...FFFF_0000. sar 16 = -1! Correct!
// And max |p| = (2^31 - 1)^2 = 2^62 - 2^32 + 1, so p + 0x8000 never overflows signed 64-bit!
static inline int64_t fixed_mul_range64(int64_t a, int64_t b) {
    int64_t p = a * b;
    __asm__("btq $16, %0\n\t"
            "adcq $0x7fff, %0\n\t"
            "sarq $16, %0"
            : "+r"(p)
            :
            : "cc");
    return p;
}

static inline int64_t fixed_add_sat(int64_t a, int64_t b) {
    int64_t r = a;
    __asm__("addq %1, %0\n\t"
            "jo 1f\n\t"
            "cmpq $1, %0\n\t"
            "jo 3f\n\t"
            "jmp 2f\n\t"
            "1:\n\t"
            "sarq $63, %0\n\t"
            "notq %0\n\t"
            "movabsq $0x7fffffffffffffff, %1\n\t"
            "xorq %0, %1\n\t"
            "subq %0, %1\n\t"
            "movq %1, %0\n\t"
            "jmp 2f\n\t"
            "3:\n\t"
            "addq $1, %0\n\t"
            "2:"
            : "+r"(r), "+r"(b)
            :
            : "cc");
    return r;
}

static NOINLINE void bench_mul_128(const int64_t *a, const int64_t *b, int64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = fixed_mul_128(a[i], b[i]);
}

static NOINLINE void bench_mul_range64(const int64_t *a, const int64_t *b, int64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = fixed_mul_range64(a[i], b[i]);
}

// Range-proved AVX2 4-lane Q48.16 mul when |a|, |b| <= 2^31 - 1.
// vpmuldq multiplies the low 32 bits (signed) of each 64-bit lane -> 64-bit signed product.
// AVX2 has no vpsraq, so arithmetic right shift 16 is done via XOR-sign-bias:
//   (x ^ (1<<63)) >>u 16  -  (1<<47)
static NOINLINE void bench_mul_avx2(const int64_t *RESTRICT a, const int64_t *RESTRICT b, int64_t *RESTRICT out, int n) {
    const __m256i one = _mm256_set1_epi64x(1);
    const __m256i half_m1 = _mm256_set1_epi64x(0x7FFF);
    const __m256i sign63 = _mm256_set1_epi64x((int64_t)(1ULL << 63));
    const __m256i bias47 = _mm256_set1_epi64x((int64_t)(1ULL << 47));
    for (int i = 0; i < n; i += 4) {
        __m256i va = _mm256_load_si256((const __m256i *)(a + i));
        __m256i vb = _mm256_load_si256((const __m256i *)(b + i));
        __m256i p = _mm256_mul_epi32(va, vb);
        __m256i odd = _mm256_and_si256(_mm256_srli_epi64(p, 16), one);
        __m256i biased = _mm256_add_epi64(p, _mm256_add_epi64(odd, half_m1));
        __m256i r = _mm256_sub_epi64(_mm256_srli_epi64(_mm256_xor_si256(biased, sign63), 16), bias47);
        _mm256_store_si256((__m256i *)(out + i), r);
    }
}

static NOINLINE void bench_add_sat(const int64_t *a, const int64_t *b, int64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = fixed_add_sat(a[i], b[i]);
}

static NOINLINE void bench_add_range64(const int64_t *a, const int64_t *b, int64_t *out, int n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) out[i] = a[i] + b[i];
}

static NOINLINE void bench_add_avx2(const int64_t *RESTRICT a, const int64_t *RESTRICT b, int64_t *RESTRICT out, int n) {
    for (int i = 0; i < n; i += 4) {
        __m256i va = _mm256_load_si256((const __m256i *)(a + i));
        __m256i vb = _mm256_load_si256((const __m256i *)(b + i));
        _mm256_store_si256((__m256i *)(out + i), _mm256_add_epi64(va, vb));
    }
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    uint64_t rng = 0x2468ace13579bdf0ULL;
    const int64_t corners[] = {0, 1, -1, 0x7fff, -0x7fff, 0x8000, -0x8000,
                               0x10000, -0x10000, 0x18000, -0x18000, 0x28000, -0x28000,
                               INT32_MAX, -INT32_MAX, INT32_MIN, INT32_MIN + 1};
    int nc = (int)(sizeof(corners) / sizeof(corners[0]));
    int64_t ta[4], tb[4], to[4];
    for (int i = 0; i < nc; i++) {
        for (int j = 0; j < nc; j++) {
            int64_t a = corners[i], b = corners[j];
            int64_t rm = ref_fixed_mul(a, b);
            int64_t ra = ref_fixed_add(a, b);
            for (int k = 0; k < 4; k++) { ta[k] = a; tb[k] = b; }
            bench_mul_avx2(ta, tb, to, 4);
            if (fixed_mul_128(a, b) != rm || fixed_mul_range64(a, b) != rm || to[0] != rm) {
                printf("FAIL mul corner a=%lld b=%lld ref=%lld r64=%lld avx=%lld\n",
                       (long long)a, (long long)b, (long long)rm,
                       (long long)fixed_mul_range64(a, b), (long long)to[0]);
                return 1;
            }
            if (fixed_add_sat(a, b) != ra) {
                printf("FAIL add corner a=%lld b=%lld ref=%lld sat=%lld\n",
                       (long long)a, (long long)b, (long long)ra, (long long)fixed_add_sat(a, b));
                return 1;
            }
        }
    }

    int64_t *a = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *b = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *o1 = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *o2 = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *o3 = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));

    // Verify 2,000,000 random pairs in [-2^31+1, 2^31-1]
    for (int i = 0; i < VERIFY_N; i += 4) {
        for (int k = 0; k < 4; k++) {
            a[k] = (int64_t)(int32_t)splitmix64(&rng);
            b[k] = (int64_t)(int32_t)splitmix64(&rng);
            if (a[k] == INT32_MIN) a[k] = -INT32_MAX;
            if (b[k] == INT32_MIN) b[k] = -INT32_MAX;
        }
        bench_mul_avx2(a, b, o3, 4);
        for (int k = 0; k < 4; k++) {
            int64_t rm = ref_fixed_mul(a[k], b[k]);
            if (fixed_mul_128(a[k], b[k]) != rm || fixed_mul_range64(a[k], b[k]) != rm || o3[k] != rm) {
                printf("FAIL mul rand i=%d k=%d\n", i, k);
                return 1;
            }
        }
    }
    printf("Verified: %d random Q48.16 pairs in [-32768, 32768] + %dx%d corners, 0 mismatches\n",
           VERIFY_N, nc, nc);

    for (int i = 0; i < N_ELEM; i++) {
        a[i] = (int64_t)(int32_t)splitmix64(&rng);
        b[i] = (int64_t)(int32_t)splitmix64(&rng);
        if (a[i] == INT32_MIN) a[i] = -INT32_MAX;
        if (b[i] == INT32_MIN) b[i] = -INT32_MAX;
    }

    const int REPS = 512;
    double sm1[TRIALS], sm2[TRIALS], sm3[TRIALS];
    double sa1[TRIALS], sa2[TRIALS], sa3[TRIALS];
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0, t1;
        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_mul_128(a, b, o1, N_ELEM);
        t1 = now_ns();
        if (t >= 0) sm1[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_mul_range64(a, b, o2, N_ELEM);
        t1 = now_ns();
        if (t >= 0) sm2[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_mul_avx2(a, b, o3, N_ELEM);
        t1 = now_ns();
        if (t >= 0) sm3[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_add_sat(a, b, o1, N_ELEM);
        t1 = now_ns();
        if (t >= 0) sa1[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_add_range64(a, b, o2, N_ELEM);
        t1 = now_ns();
        if (t >= 0) sa2[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) bench_add_avx2(a, b, o3, N_ELEM);
        t1 = now_ns();
        if (t >= 0) sa3[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);
    }

    clobber_ptr(o1); clobber_ptr(o2); clobber_ptr(o3);
    double m1 = stats_report("Q48.16 mul (128-bit + sat check)", sm1, TRIALS, "ns/el");
    double m2 = stats_report("Q48.16 mul (range-proved 64-bit)", sm2, TRIALS, "ns/el");
    double m3 = stats_report("Q48.16 mul (range-proved AVX2 4-lane)", sm3, TRIALS, "ns/el");
    printf("  -> mul speedup: range64 %.2fx, AVX2 %.2fx\n", m1 / m2, m1 / m3);

    double a1 = stats_report("Q48.16 add (sat + MIN checks)", sa1, TRIALS, "ns/el");
    double a2 = stats_report("Q48.16 add (range-proved 64-bit)", sa2, TRIALS, "ns/el");
    double a3 = stats_report("Q48.16 add (range-proved AVX2 4-lane)", sa3, TRIALS, "ns/el");
    printf("  -> add speedup: range64 %.2fx, AVX2 %.2fx\n", a1 / a2, a1 / a3);

    aligned_free_bytes(a); aligned_free_bytes(b);
    aligned_free_bytes(o1); aligned_free_bytes(o2); aligned_free_bytes(o3);
    return 0;
}
