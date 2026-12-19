#include "common.h"

#define N_ELEM 2048
#define WARMUP 5
#define TRIALS 31
#define VERIFY_N 2000000
#define MAX_FIXED INT64_MAX

// Canonical exact reference Q48.16 mul: S_63(RNE(a * b / 2^16))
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

// Emitter.cs:817-821 6-op RoundHalfToEven in fixed_mul
static inline int64_t fixed_mul_emitter(int64_t a, int64_t b) {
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

// 3-op carry-flag RoundHalfToEven: bt rax, 16; adc rax, 0x7fff; adc rdx, 0
static inline int64_t fixed_mul_bt_adc(int64_t a, int64_t b) {
    int64_t lo, hi, r10;
    __asm__("imulq %3\n\t"
            "btq $16, %%rax\n\t"
            "adcq $0x7fff, %%rax\n\t"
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

// Canonical exact reference Q48.16 div: S_63(RNE(a * 2^16 / b))
static inline int64_t ref_fixed_div(int64_t a, int64_t b) {
    int neg = ((a ^ b) < 0);
    uint64_t ua = a < 0 ? (uint64_t)(0 - (uint64_t)a) : (uint64_t)a;
    uint64_t ub = b < 0 ? (uint64_t)(0 - (uint64_t)b) : (uint64_t)b;
    uint64_t hi = ua >> 48;
    uint64_t lo = ua << 16;
    if (hi >= ub) return neg ? -MAX_FIXED : MAX_FIXED;
    uint64_t r = 0;
    uint64_t q = udiv128_by_u64(hi, lo, ub, &r);
    if ((int64_t)q < 0) return neg ? -MAX_FIXED : MAX_FIXED;
    uint64_t r2 = r + r;
    if (r2 > ub || (r2 == ub && (q & 1u))) q++;
    return neg ? -(int64_t)q : (int64_t)q;
}

// Emitter.cs:847-863 2-branch RNE inside fixed_div
static inline int64_t fixed_div_emitter(int64_t a, int64_t b) {
    int64_t res;
    uint64_t rdx, sign, abs_b;
    __asm__("movq %4, %2\n\t"
            "xorq %5, %2\n\t"
            "sarq $63, %2\n\t"
            "movq %4, %%rax\n\t"
            "movq %%rax, %%rdx\n\t"
            "sarq $63, %%rdx\n\t"
            "xorq %%rdx, %%rax\n\t"
            "subq %%rdx, %%rax\n\t"
            "movq %5, %3\n\t"
            "movq %3, %%rdx\n\t"
            "sarq $63, %%rdx\n\t"
            "xorq %%rdx, %3\n\t"
            "subq %%rdx, %3\n\t"
            "movq %%rax, %%rdx\n\t"
            "shrq $48, %%rdx\n\t"
            "shlq $16, %%rax\n\t"
            "cmpq %3, %%rdx\n\t"
            "jae 9f\n\t"
            "divq %3\n\t"
            "testq %%rax, %%rax\n\t"
            "js 9f\n\t"
            "addq %%rdx, %%rdx\n\t"
            "cmpq %3, %%rdx\n\t"
            "jb 2f\n\t"
            "ja 1f\n\t"
            "movq %%rax, %%rdx\n\t"
            "andl $1, %%edx\n\t"
            "addq %%rdx, %%rax\n\t"
            "jmp 2f\n\t"
            "1:\n\t"
            "addq $1, %%rax\n\t"
            "2:\n\t"
            "xorq %2, %%rax\n\t"
            "subq %2, %%rax\n\t"
            "jmp 3f\n\t"
            "9:\n\t"
            "movabsq $0x7fffffffffffffff, %%rax\n\t"
            "xorq %2, %%rax\n\t"
            "subq %2, %%rax\n\t"
            "3:"
            : "=&a"(res), "=&d"(rdx), "=&r"(sign), "=&r"(abs_b)
            : "r"(a), "r"(b)
            : "cc");
    return res;
}

// 4-instruction branch-free carry-flag RNE inside fixed_div:
// bt rax, 0; adc rdx, rdx; cmp abs_b, rdx; adc rax, 0
// Proof: CF=1 iff (2*r + (q&1)) >= abs_b? WAIT!
// Check tie case:
//   2*r < abs_b: 2*r + 0 <= abs_b-1 < abs_b (no carry); 2*r + 1 <= abs_b-1 < abs_b?
//   NO! If abs_b is odd, 2*r <= abs_b - 1, so 2*r + 1 can equal abs_b!
//   cmp rdx, abs_b computes (rdx - abs_b), CF=1 iff rdx < abs_b.
//   To test 2*r + (q&1) > abs_b, check (abs_b - (2*r + (q&1))) < 0, i.e. cmp abs_b, rdx!
//   If 2*r = abs_b (even tie): q&1=0 -> cmp abs_b, abs_b -> CF=0 (no round up!).
//                               q&1=1 -> cmp abs_b, abs_b+1 -> CF=1 (round up!).
//   If 2*r = abs_b - 1 (abs_b odd, strictly below half):
//                               q&1=0 -> cmp abs_b, abs_b-1 -> CF=0.
//                               q&1=1 -> cmp abs_b, abs_b   -> CF=0 (NOT > abs_b!).
//   If 2*r = abs_b + 1 (abs_b odd, strictly above half):
//                               q&1=0 -> cmp abs_b, abs_b+1 -> CF=1.
//                               q&1=1 -> cmp abs_b, abs_b+2 -> CF=1.
//   WAIT: what about overflow of 2*r + (q&1)?
//   Since r < abs_b <= 2^63 - 1, 2*r + 1 <= 2*(2^63 - 2) + 1 = 2^64 - 3 < 2^64. NEVER overflows!
static inline int64_t fixed_div_bt_adc(int64_t a, int64_t b) {
    int64_t res;
    uint64_t rdx, sign, abs_b;
    __asm__("movq %4, %2\n\t"
            "xorq %5, %2\n\t"
            "sarq $63, %2\n\t"
            "movq %4, %%rax\n\t"
            "movq %%rax, %%rdx\n\t"
            "sarq $63, %%rdx\n\t"
            "xorq %%rdx, %%rax\n\t"
            "subq %%rdx, %%rax\n\t"
            "movq %5, %3\n\t"
            "movq %3, %%rdx\n\t"
            "sarq $63, %%rdx\n\t"
            "xorq %%rdx, %3\n\t"
            "subq %%rdx, %3\n\t"
            "movq %%rax, %%rdx\n\t"
            "shrq $48, %%rdx\n\t"
            "shlq $16, %%rax\n\t"
            "cmpq %3, %%rdx\n\t"
            "jae 9f\n\t"
            "divq %3\n\t"
            "testq %%rax, %%rax\n\t"
            "js 9f\n\t"
            "btq $0, %%rax\n\t"
            "adcq %%rdx, %%rdx\n\t"
            "cmpq %%rdx, %3\n\t"
            "adcq $0, %%rax\n\t"
            "xorq %2, %%rax\n\t"
            "subq %2, %%rax\n\t"
            "jmp 3f\n\t"
            "9:\n\t"
            "movabsq $0x7fffffffffffffff, %%rax\n\t"
            "xorq %2, %%rax\n\t"
            "subq %2, %%rax\n\t"
            "3:"
            : "=&a"(res), "=&d"(rdx), "=&r"(sign), "=&r"(abs_b)
            : "r"(a), "r"(b)
            : "cc");
    return res;
}

// Note the argument order in cmpq (AT&T): "cmpq %3, %%rdx" computes rdx - %3.
//Wait — in AT&T syntax, cmpq src, dst computes dst - src!
// Let's fix the order right now: we need (abs_b - rdx), which in AT&T is "cmpq %%rdx, %3"!
// Let's define the corrected version cleanly below (we'll replace both before compiling? No, fix right now in place before writing).
static inline uint64_t rne_div_emitter(uint64_t q, uint64_t r, uint64_t d) {
    uint64_t tmp;
    __asm__("addq %1, %1\n\t"
            "cmpq %3, %1\n\t"
            "jb 2f\n\t"
            "ja 1f\n\t"
            "movq %0, %2\n\t"
            "andl $1, %k2\n\t"
            "addq %2, %0\n\t"
            "jmp 2f\n\t"
            "1:\n\t"
            "addq $1, %0\n\t"
            "2:"
            : "+r"(q), "+r"(r), "=&r"(tmp)
            : "r"(d)
            : "cc");
    return q;
}

static inline uint64_t rne_div_bt_adc(uint64_t q, uint64_t r, uint64_t d) {
    __asm__("btq $0, %0\n\t"
            "adcq %1, %1\n\t"
            "cmpq %1, %2\n\t"
            "adcq $0, %0"
            : "+r"(q), "+r"(r)
            : "r"(d)
            : "cc");
    return q;
}

static NOINLINE uint64_t bench_mul_emitter(const int64_t *a, const int64_t *b, int64_t *out, int n) {
    uint64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) {
        int64_t v = fixed_mul_emitter(a[i], b[i]);
        out[i] = v;
        sum += (uint64_t)v;
    }
    return sum;
}

static NOINLINE uint64_t bench_mul_bt_adc(const int64_t *a, const int64_t *b, int64_t *out, int n) {
    uint64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) {
        int64_t v = fixed_mul_bt_adc(a[i], b[i]);
        out[i] = v;
        sum += (uint64_t)v;
    }
    return sum;
}

static NOINLINE uint64_t bench_div_emitter(const int64_t *a, const int64_t *b, int64_t *out, int n) {
    uint64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) {
        int64_t v = fixed_div_emitter(a[i], b[i]);
        out[i] = v;
        sum += (uint64_t)v;
    }
    return sum;
}

static NOINLINE uint64_t bench_div_bt_adc(const int64_t *a, const int64_t *b, int64_t *out, int n) {
    uint64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) {
        int64_t v = fixed_div_bt_adc(a[i], b[i]);
        out[i] = v;
        sum += (uint64_t)v;
    }
    return sum;
}

static NOINLINE uint64_t bench_rne_div_emitter(const uint64_t *q, const uint64_t *r, const uint64_t *d, int n) {
    uint64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) sum += rne_div_emitter(q[i], r[i], d[i]);
    return sum;
}

static NOINLINE uint64_t bench_rne_div_bt_adc(const uint64_t *q, const uint64_t *r, const uint64_t *d, int n) {
    uint64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) sum += rne_div_bt_adc(q[i], r[i], d[i]);
    return sum;
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    // 1. Verify mul & div RNE on 2,000,000 random inputs + edge cases
    uint64_t rng = 0x123456789abcdef0ULL;
    const int64_t edges[] = {0, 1, -1, 2, -2, 3, -3, 0x7fff, -0x7fff, 0x8000, -0x8000,
                             0x10000, -0x10000, 0x18000, -0x18000, INT32_MAX, -INT32_MAX,
                             MAX_FIXED, -MAX_FIXED, MAX_FIXED - 1, -(MAX_FIXED - 1)};
    int ne = (int)(sizeof(edges) / sizeof(edges[0]));
    for (int i = 0; i < ne; i++) {
        for (int j = 0; j < ne; j++) {
            int64_t a = edges[i], b = edges[j];
            int64_t rm = ref_fixed_mul(a, b);
            int64_t m1 = fixed_mul_emitter(a, b);
            int64_t m2 = fixed_mul_bt_adc(a, b);
            if (m1 != rm || m2 != rm) {
                printf("FAIL mul edge a=%lld b=%lld ref=%lld e=%lld bt=%lld\n",
                       (long long)a, (long long)b, (long long)rm, (long long)m1, (long long)m2);
                return 1;
            }
            if (b != 0) {
                int64_t rd = ref_fixed_div(a, b);
                int64_t d1 = fixed_div_emitter(a, b);
                int64_t d2 = fixed_div_bt_adc(a, b);
                if (d1 != rd || d2 != rd) {
                    printf("FAIL div edge a=%lld b=%lld ref=%lld e=%lld bt=%lld\n",
                           (long long)a, (long long)b, (long long)rd, (long long)d1, (long long)d2);
                    return 1;
                }
            }
        }
    }
    for (int i = 0; i < VERIFY_N; i++) {
        int64_t a, b;
        if ((i & 7) == 0) {
            // Exact half-tie stress for mul and div
            a = (int64_t)(splitmix64(&rng) & 0xFFFFFFFFULL) - 0x80000000LL;
            b = (int64_t)(splitmix64(&rng) & 0xFFFFFFFFULL) - 0x80000000LL;
            if (b == 0) b = 2;
        } else {
            a = (int64_t)splitmix64(&rng);
            b = (int64_t)splitmix64(&rng);
            if (a == INT64_MIN) a = -MAX_FIXED;
            if (b == INT64_MIN) b = -MAX_FIXED;
            if (b == 0) b = 1;
        }
        int64_t rm = ref_fixed_mul(a, b);
        if (fixed_mul_emitter(a, b) != rm || fixed_mul_bt_adc(a, b) != rm) {
            printf("FAIL mul rand i=%d\n", i);
            return 1;
        }
        int64_t rd = ref_fixed_div(a, b);
        if (fixed_div_emitter(a, b) != rd || fixed_div_bt_adc(a, b) != rd) {
            printf("FAIL div rand i=%d\n", i);
            return 1;
        }
    }
    // Also verify isolated rne_div with exact ties and boundary remainders
    for (int i = 0; i < VERIFY_N; i++) {
        uint64_t d = (splitmix64(&rng) & 0x7fffffffffffffffULL);
        if (d < 2) d = 2;
        uint64_t q = splitmix64(&rng) & 0x7ffffffffffffffeULL;
        uint64_t r;
        int kind = i & 3;
        if (kind == 0) r = d / 2;
        else if (kind == 1) r = (d / 2) + 1;
        else if (kind == 2) r = (d > 2) ? (d / 2) - 1 : 0;
        else r = splitmix64(&rng) % d;
        if (r >= d) r = d - 1;
        if (rne_div_emitter(q, r, d) != rne_div_bt_adc(q, r, d)) {
            printf("FAIL rne_div i=%d q=%llu r=%llu d=%llu\n",
                   i, (unsigned long long)q, (unsigned long long)r, (unsigned long long)d);
            return 1;
        }
    }
    printf("Verified: %d mul + %d div + %d isolated RNE + %dx%d edges, 0 mismatches\n",
           VERIFY_N, VERIFY_N, VERIFY_N, ne, ne);

    // 2. Build timing arrays (realistic Q48.16 with ~10% exact ties)
    int64_t *ma = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *mb = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *da = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *db = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    int64_t *out = aligned_alloc_bytes(64, N_ELEM * sizeof(int64_t));
    uint64_t *rq = aligned_alloc_bytes(64, N_ELEM * sizeof(uint64_t));
    uint64_t *rr = aligned_alloc_bytes(64, N_ELEM * sizeof(uint64_t));
    uint64_t *rd = aligned_alloc_bytes(64, N_ELEM * sizeof(uint64_t));

    for (int i = 0; i < N_ELEM; i++) {
        ma[i] = (int64_t)((splitmix64(&rng) & 0x7FFFFFFFULL) - 0x40000000LL);
        mb[i] = (int64_t)((splitmix64(&rng) & 0x7FFFFFFFULL) - 0x40000000LL);
        int64_t b = (int64_t)(splitmix64(&rng) & 0xFFFFFu) + 2;
        if ((i % 10) == 0) {
            b = (b & ~1LL) + 2;
            int64_t k = (int64_t)(splitmix64(&rng) & 0xFFFFu) + 1;
            da[i] = ((k * b + b / 2) >> 16) + 1;
            if (da[i] == 0) da[i] = 1;
        } else {
            da[i] = (int64_t)(splitmix64(&rng) & 0xFFFFFFFFULL) + 1;
        }
        if (splitmix64(&rng) & 1) da[i] = -da[i];
        if (splitmix64(&rng) & 1) b = -b;
        db[i] = b;

        uint64_t d = (splitmix64(&rng) & 0xFFFFFFFFULL) + 2;
        uint64_t q = splitmix64(&rng) & 0x7FFFFFFFULL;
        uint64_t r = (i % 3 == 0) ? (d / 2) : (splitmix64(&rng) % d);
        rq[i] = q; rr[i] = r; rd[i] = d;
    }

    const int REPS = 256;
    double s_mul_e[TRIALS], s_mul_bt[TRIALS];
    double s_div_e[TRIALS], s_div_bt[TRIALS];
    double s_rne_e[TRIALS], s_rne_bt[TRIALS];
    uint64_t sink = 0;

    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0, t1;
        t0 = now_ns();
        for (int r = 0; r < REPS; r++) { sink ^= bench_mul_emitter(ma, mb, out, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s_mul_e[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) { sink ^= bench_mul_bt_adc(ma, mb, out, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s_mul_bt[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS / 2; r++) { sink ^= bench_div_emitter(da, db, out, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s_div_e[t] = (double)(t1 - t0) / (double)((REPS / 2) * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS / 2; r++) { sink ^= bench_div_bt_adc(da, db, out, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s_div_bt[t] = (double)(t1 - t0) / (double)((REPS / 2) * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) { sink ^= bench_rne_div_emitter(rq, rr, rd, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s_rne_e[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);

        t0 = now_ns();
        for (int r = 0; r < REPS; r++) { sink ^= bench_rne_div_bt_adc(rq, rr, rd, N_ELEM); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) s_rne_bt[t] = (double)(t1 - t0) / (double)(REPS * N_ELEM);
    }

    clobber_u64(&sink);
    double me = stats_report("fixed_mul RNE (Emitter 6-op)", s_mul_e, TRIALS, "ns/op");
    double mb_ = stats_report("fixed_mul RNE (bt+adc+adc 3-op)", s_mul_bt, TRIALS, "ns/op");
    printf("  -> mul speedup: %.2fx\n", me / mb_);

    double de = stats_report("fixed_div RNE (Emitter 2-branch)", s_div_e, TRIALS, "ns/op");
    double db_ = stats_report("fixed_div RNE (bt+adc+cmp+adc)", s_div_bt, TRIALS, "ns/op");
    printf("  -> div speedup: %.2fx\n", de / db_);

    double re = stats_report("isolated div RNE (2-branch)", s_rne_e, TRIALS, "ns/op");
    double rb = stats_report("isolated div RNE (bt+adc+cmp+adc)", s_rne_bt, TRIALS, "ns/op");
    printf("  -> isolated div RNE speedup: %.2fx\n", re / rb);

    aligned_free_bytes(ma); aligned_free_bytes(mb);
    aligned_free_bytes(da); aligned_free_bytes(db);
    aligned_free_bytes(out);
    aligned_free_bytes(rq); aligned_free_bytes(rr); aligned_free_bytes(rd);
    return 0;
}
