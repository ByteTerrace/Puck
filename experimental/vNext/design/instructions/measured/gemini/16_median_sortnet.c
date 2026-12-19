#include "common.h"

#define N 64
#define WARMUP 5
#define TRIALS 31

// 1. Exact O(N^2) median_cost algorithm from src/gpu/gpu.puck:1286-1311
static NOINLINE uint32_t median_gpu_puck_n2(const uint32_t *a) {
    uint32_t best = 0;
    uint32_t least = 0xFFFFFFFFu;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < N; i++) {
        uint32_t mine = a[i];
        uint32_t below = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
        for (uint32_t j = 0; j < N; j++) {
            if (a[j] < mine) below++;
        }
        uint32_t off = (below > N / 2) ? (below - N / 2) : (N / 2 - below);
        if (off < least) {
            least = off;
            best = mine;
        }
    }
    return best;
}

// 2. Scalar insertion sort (baseline for full sort of 64 u32)
static NOINLINE uint32_t median_insertion(const uint32_t *in, uint32_t out[N]) {
    memcpy(out, in, N * sizeof(uint32_t));
    for (int i = 1; i < N; i++) {
        uint32_t key = out[i];
        int j = i - 1;
        while (j >= 0 && out[j] > key) {
            out[j + 1] = out[j];
            j--;
        }
        out[j + 1] = key;
    }
    return out[N / 2];
}

// 3. Branchless AVX2 8x8 transpose + in-register bitonic sorting network for 64 u32 (8 ymm registers)
static inline void minmax_vec(__m256i *a, __m256i *b) {
    __m256i lo = _mm256_min_epu32(*a, *b);
    __m256i hi = _mm256_max_epu32(*a, *b);
    *a = lo;
    *b = hi;
}

// Bitonic sort of 8 vectors across registers (each lane column of length 8 becomes sorted ascending)
static inline void bitonic_sort_8_regs(__m256i *r0, __m256i *r1, __m256i *r2, __m256i *r3,
                                       __m256i *r4, __m256i *r5, __m256i *r6, __m256i *r7) {
    // Stage 1: pairs
    minmax_vec(r0, r1); minmax_vec(r3, r2); minmax_vec(r4, r5); minmax_vec(r7, r6);
    // Stage 2: quads
    minmax_vec(r0, r2); minmax_vec(r1, r3); minmax_vec(r0, r1); minmax_vec(r2, r3);
    minmax_vec(r6, r4); minmax_vec(r7, r5); minmax_vec(r5, r4); minmax_vec(r7, r6);
    // Stage 3: octet
    minmax_vec(r0, r4); minmax_vec(r1, r5); minmax_vec(r2, r6); minmax_vec(r3, r7);
    minmax_vec(r0, r2); minmax_vec(r1, r3); minmax_vec(r4, r6); minmax_vec(r5, r7);
    minmax_vec(r0, r1); minmax_vec(r2, r3); minmax_vec(r4, r5); minmax_vec(r6, r7);
}

// 8x8 u32 matrix transpose in AVX2
static inline void transpose_8x8_u32(__m256i *r0, __m256i *r1, __m256i *r2, __m256i *r3,
                                     __m256i *r4, __m256i *r5, __m256i *r6, __m256i *r7) {
    __m256i t0 = _mm256_unpacklo_epi32(*r0, *r1);
    __m256i t1 = _mm256_unpackhi_epi32(*r0, *r1);
    __m256i t2 = _mm256_unpacklo_epi32(*r2, *r3);
    __m256i t3 = _mm256_unpackhi_epi32(*r2, *r3);
    __m256i t4 = _mm256_unpacklo_epi32(*r4, *r5);
    __m256i t5 = _mm256_unpackhi_epi32(*r4, *r5);
    __m256i t6 = _mm256_unpacklo_epi32(*r6, *r7);
    __m256i t7 = _mm256_unpackhi_epi32(*r6, *r7);

    __m256i s0 = _mm256_unpacklo_epi64(t0, t2);
    __m256i s1 = _mm256_unpackhi_epi64(t0, t2);
    __m256i s2 = _mm256_unpacklo_epi64(t1, t3);
    __m256i s3 = _mm256_unpackhi_epi64(t1, t3);
    __m256i s4 = _mm256_unpacklo_epi64(t4, t6);
    __m256i s5 = _mm256_unpackhi_epi64(t4, t6);
    __m256i s6 = _mm256_unpacklo_epi64(t5, t7);
    __m256i s7 = _mm256_unpackhi_epi64(t5, t7);

    *r0 = _mm256_permute2x128_si256(s0, s4, 0x20);
    *r1 = _mm256_permute2x128_si256(s1, s5, 0x20);
    *r2 = _mm256_permute2x128_si256(s2, s6, 0x20);
    *r3 = _mm256_permute2x128_si256(s3, s7, 0x20);
    *r4 = _mm256_permute2x128_si256(s0, s4, 0x31);
    *r5 = _mm256_permute2x128_si256(s1, s5, 0x31);
    *r6 = _mm256_permute2x128_si256(s2, s6, 0x31);
    *r7 = _mm256_permute2x128_si256(s3, s7, 0x31);
}

// Classic Batcher bitonic merge of two already-sorted 8-element ymm vectors (a ascending, b descending -> 16 ascending)
static inline void merge_8x8_u32(__m256i *a, __m256i *b) {
    const __m256i rev8 = _mm256_setr_epi32(7, 6, 5, 4, 3, 2, 1, 0);
    *b = _mm256_permutevar8x32_epi32(*b, rev8);
    minmax_vec(a, b);
    // Distance 4: swap high 128-bit lane
    __m256i a_lo4 = _mm256_permute2x128_si256(*a, *a, 0x00);
    __m256i a_hi4 = _mm256_permute2x128_si256(*a, *a, 0x11);
    __m256i mn4 = _mm256_min_epu32(a_lo4, a_hi4);
    __m256i mx4 = _mm256_max_epu32(a_lo4, a_hi4);
    *a = _mm256_blend_epi32(mn4, mx4, 0xF0);
    __m256i b_lo4 = _mm256_permute2x128_si256(*b, *b, 0x00);
    __m256i b_hi4 = _mm256_permute2x128_si256(*b, *b, 0x11);
    mn4 = _mm256_min_epu32(b_lo4, b_hi4);
    mx4 = _mm256_max_epu32(b_lo4, b_hi4);
    *b = _mm256_blend_epi32(mn4, mx4, 0xF0);
    // Distance 2
    __m256i ap2 = _mm256_shuffle_epi32(*a, _MM_SHUFFLE(1, 0, 3, 2));
    *a = _mm256_blend_epi32(_mm256_min_epu32(*a, ap2), _mm256_max_epu32(*a, ap2), 0xCC);
    __m256i bp2 = _mm256_shuffle_epi32(*b, _MM_SHUFFLE(1, 0, 3, 2));
    *b = _mm256_blend_epi32(_mm256_min_epu32(*b, bp2), _mm256_max_epu32(*b, bp2), 0xCC);
    // Distance 1
    __m256i ap1 = _mm256_shuffle_epi32(*a, _MM_SHUFFLE(2, 3, 0, 1));
    *a = _mm256_blend_epi32(_mm256_min_epu32(*a, ap1), _mm256_max_epu32(*a, ap1), 0xAA);
    __m256i bp1 = _mm256_shuffle_epi32(*b, _MM_SHUFFLE(2, 3, 0, 1));
    *b = _mm256_blend_epi32(_mm256_min_epu32(*b, bp1), _mm256_max_epu32(*b, bp1), 0xAA);
}

// Even cleaner: merge two sorted 8-element arrays with scalar/AVX2? Wait — full 64-element bitonic merge network in registers!
// Merge sorted vectors using Batcher odd-even/bitonic across 8 rows:
// After sorting columns (8 regs of 8 sorted lanes) and transposing, each register r0..r7 holds 8 sorted u32s!
// We can then merge pairs (r0,r1), (r2,r3), (r4,r5), (r6,r7) with merge_8x8_u32!
// And finish with 2-way merges of lengths 16->32->64 using bitonic register compare-exchange (zero branches!).
static inline void merge_16x16_bitonic(__m256i v[4]) {
    const __m256i rev8 = _mm256_setr_epi32(7, 6, 5, 4, 3, 2, 1, 0);
    // Reverse v[2], v[3] so v[0..3] is bitonic
    __m256i t2 = _mm256_permutevar8x32_epi32(v[3], rev8);
    __m256i t3 = _mm256_permutevar8x32_epi32(v[2], rev8);
    v[2] = t2; v[3] = t3;
    minmax_vec(&v[0], &v[2]); minmax_vec(&v[1], &v[3]);
    minmax_vec(&v[0], &v[1]); minmax_vec(&v[2], &v[3]);
    for (int i = 0; i < 4; i++) {
        __m256i x = v[i];
        __m256i lo4 = _mm256_permute2x128_si256(x, x, 0x00), hi4 = _mm256_permute2x128_si256(x, x, 0x11);
        x = _mm256_blend_epi32(_mm256_min_epu32(lo4, hi4), _mm256_max_epu32(lo4, hi4), 0xF0);
        __m256i p2 = _mm256_shuffle_epi32(x, _MM_SHUFFLE(1, 0, 3, 2));
        x = _mm256_blend_epi32(_mm256_min_epu32(x, p2), _mm256_max_epu32(x, p2), 0xCC);
        __m256i p1 = _mm256_shuffle_epi32(x, _MM_SHUFFLE(2, 3, 0, 1));
        v[i] = _mm256_blend_epi32(_mm256_min_epu32(x, p1), _mm256_max_epu32(x, p1), 0xAA);
    }
}

static inline void merge_32x32_bitonic(__m256i v[8]) {
    const __m256i rev8 = _mm256_setr_epi32(7, 6, 5, 4, 3, 2, 1, 0);
    // Reverse v[4..7]
    __m256i a = v[4], b = v[5], c = v[6], d = v[7];
    v[4] = _mm256_permutevar8x32_epi32(d, rev8);
    v[5] = _mm256_permutevar8x32_epi32(c, rev8);
    v[6] = _mm256_permutevar8x32_epi32(b, rev8);
    v[7] = _mm256_permutevar8x32_epi32(a, rev8);
    for (int i = 0; i < 4; i++) minmax_vec(&v[i], &v[i + 4]);
    for (int i = 0; i < 2; i++) { minmax_vec(&v[i], &v[i + 2]); minmax_vec(&v[i + 4], &v[i + 6]); }
    for (int i = 0; i < 8; i += 2) minmax_vec(&v[i], &v[i + 1]);
    for (int i = 0; i < 8; i++) {
        __m256i x = v[i];
        __m256i lo4 = _mm256_permute2x128_si256(x, x, 0x00), hi4 = _mm256_permute2x128_si256(x, x, 0x11);
        x = _mm256_blend_epi32(_mm256_min_epu32(lo4, hi4), _mm256_max_epu32(lo4, hi4), 0xF0);
        __m256i p2 = _mm256_shuffle_epi32(x, _MM_SHUFFLE(1, 0, 3, 2));
        x = _mm256_blend_epi32(_mm256_min_epu32(x, p2), _mm256_max_epu32(x, p2), 0xCC);
        __m256i p1 = _mm256_shuffle_epi32(x, _MM_SHUFFLE(2, 3, 0, 1));
        v[i] = _mm256_blend_epi32(_mm256_min_epu32(x, p1), _mm256_max_epu32(x, p1), 0xAA);
    }
}

static NOINLINE uint32_t sort64_avx2(const uint32_t *in, uint32_t out[N]) {
    __m256i v[8];
    for (int i = 0; i < 8; i++) v[i] = _mm256_loadu_si256((const __m256i *)(in + i * 8));
    // 1. Sort each column of 8 elements vertically
    bitonic_sort_8_regs(&v[0], &v[1], &v[2], &v[3], &v[4], &v[5], &v[6], &v[7]);
    // 2. Transpose 8x8 -> each v[i] is now sorted ascending horizontally!
    transpose_8x8_u32(&v[0], &v[1], &v[2], &v[3], &v[4], &v[5], &v[6], &v[7]);
    // 3. Bitonic merge tree: 8+8 -> 16, 16+16 -> 32, 32+32 -> 64
    for (int i = 0; i < 8; i += 2) merge_8x8_u32(&v[i], &v[i + 1]);
    merge_16x16_bitonic(&v[0]);
    merge_16x16_bitonic(&v[4]);
    merge_32x32_bitonic(v);
    for (int i = 0; i < 8; i++) _mm256_storeu_si256((__m256i *)(out + i * 8), v[i]);
    return out[N / 2];
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    uint64_t rng = 0x13579bdf2468ace0ULL;
    uint32_t in[N], s_ins[N], s_avx[N];
    for (int t = 0; t < 10000; t++) {
        for (int i = 0; i < N; i++) {
            if (t == 0) in[i] = (uint32_t)i;
            else if (t == 1) in[i] = (uint32_t)(N - 1 - i);
            else if (t == 2) in[i] = 42;
            else if (t == 3) in[i] = (uint32_t)(splitmix64(&rng) % 7u); // heavy ties
            else in[i] = (uint32_t)splitmix64(&rng);
        }
        uint32_t m_ins = median_insertion(in, s_ins);
        uint32_t m_avx = sort64_avx2(in, s_avx);
        if (m_ins != m_avx || memcmp(s_ins, s_avx, sizeof(s_ins)) != 0) {
            printf("FAIL sort64 mismatch t=%d\n", t);
            return 1;
        }
        // Note: gpu.puck's O(N^2) picks any element with smallest |below - 32|; verify it matches when values are distinct
        if (t == 0 || t == 1) {
            uint32_t m_n2 = median_gpu_puck_n2(in);
            if (m_n2 != m_ins) {
                printf("FAIL n2 mismatch t=%d n2=%u ins=%u\n", t, m_n2, m_ins);
                return 1;
            }
        }
    }
    printf("Verified: AVX2 64-element bitonic network matches insertion sort on 10,000 windows (0 mismatches)\n");

    for (int i = 0; i < N; i++) in[i] = (uint32_t)(splitmix64(&rng) % 20000000u);
    double t1[TRIALS], t2[TRIALS], t3[TRIALS];
    uint64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t a = now_ns();
        for (int r = 0; r < 256; r++) { sink += median_gpu_puck_n2(in); clobber_mem(); }
        uint64_t b = now_ns();
        if (t >= 0) t1[t] = (double)(b - a) / 256.0;

        a = now_ns();
        for (int r = 0; r < 256; r++) { sink += median_insertion(in, s_ins); clobber_mem(); }
        b = now_ns();
        if (t >= 0) t2[t] = (double)(b - a) / 256.0;

        a = now_ns();
        for (int r = 0; r < 1024; r++) { sink += sort64_avx2(in, s_avx); clobber_mem(); }
        b = now_ns();
        if (t >= 0) t3[t] = (double)(b - a) / 1024.0;
    }
    clobber_u64(&sink);
    double m1 = stats_report("Gpu.median_cost 64x u32 (O(N^2))", t1, TRIALS, "ns/win");
    double m2 = stats_report("64x u32 insertion sort (scalar)", t2, TRIALS, "ns/win");
    double m3 = stats_report("64x u32 AVX2 bitonic network", t3, TRIALS, "ns/win");
    printf("  -> AVX2 vs O(N^2): %.1fx | vs insertion sort: %.1fx\n", m1 / m3, m2 / m3);
    return 0;
}
