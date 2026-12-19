#include "common.h"

#define N_Q 4096
#define WARMUP 5
#define TRIALS 25
#define VERIFY_N 2000000

// ---- Part A: Lower-bound search on sorted u32 arrays (N = 64, 512, 4096) ----

// 1. Standard branchy binary search
static NOINLINE uint32_t lb_branchy(const uint32_t *a, uint32_t n, uint32_t key) {
    uint32_t lo = 0, hi = n;
    while (lo < hi) {
        uint32_t mid = lo + ((hi - lo) >> 1);
        if (a[mid] < key) lo = mid + 1;
        else hi = mid;
    }
    return lo;
}

// 2. Branchless cmov binary search (Khuong & Morin 2017)
static NOINLINE uint32_t lb_cmov(const uint32_t *a, uint32_t n, uint32_t key) {
    const uint32_t *base = a;
    uint32_t len = n;
    while (len > 1) {
        uint32_t half = len >> 1;
        base = (base[half] < key) ? base + half : base;
        len -= half;
    }
    return (uint32_t)(base - a) + (base[0] < key);
}

// 3. Eytzinger (BFS heap) branchless layout returning value (or lower-bound index via mapping)
static void build_eytzinger(const uint32_t *sorted, uint32_t *eytz, uint32_t *orig_idx, uint32_t n, uint32_t k, uint32_t *pos) {
    if (k <= n) {
        build_eytzinger(sorted, eytz, orig_idx, n, 2 * k, pos);
        eytz[k] = sorted[*pos];
        orig_idx[k] = *pos;
        (*pos)++;
        build_eytzinger(sorted, eytz, orig_idx, n, 2 * k + 1, pos);
    }
}

static NOINLINE uint32_t lb_eytzinger(const uint32_t *eytz, const uint32_t *orig_idx, uint32_t n, uint32_t key) {
    uint32_t k = 1;
    while (k <= n) {
        k = 2 * k + (eytz[k] < key);
    }
    k >>= __builtin_ctz(~k) + 1;
    return (k == 0) ? n : orig_idx[k];
}

// 4. 8-wide AVX2 implicit B-tree (B=8 keys per node -> 9 children per node, zero branches!)
//    Layout: 1-based complete 9-ary tree of nodes? Simpler & exact for N=64, 512, 4096:
//    Build a flat B-tree (internal nodes hold 8 separator keys in ascending order; leaves hold 8 keys).
//    For N = 64: 1 root (8 separators) + 8 leaf blocks of 8 = 9 blocks (288 B)!
//    For N = 512: 1 root + 8 mid + 64 leaves = 73 blocks (2.3 KiB)!
//    For N = 4096: 1 root + 8 + 64 + 512 leaves = 585 blocks (18.7 KiB)!
//    Each step compares key > 8 keys simultaneously via vpcmpgt (unsigned via XOR 0x80000000!) + movemask + popcnt!
typedef struct {
    alignas(32) int32_t keys[8];
} bnode_t;

// Store N = 8^L sorted keys in a static B-tree with L levels (L=2 -> 64, L=3 -> 512, L=4 -> 4096).
// Level d has 8^d nodes? With branching factor 8:
// Node holds the 8 MINIMUM keys (or MAX keys) of its 8 children.
// Specifically: store keys[j] = sorted_max_of_child[j], and child = count of (key > node.keys[j]) clamped to 7!
// Wait: using node.keys[j] = max key in child j means:
//   child = count(key > max[j]) finds the FIRST child j whose max >= key!
//   If key > max[7] (all keys in subtree), child 7 still checks leaf, returning index n.
static void build_btree8(const uint32_t *sorted, bnode_t *nodes, int levels, uint32_t n) {
    // Offsets per level: level 0 = 0 (1 node), level 1 = 1 (8 nodes), level 2 = 9 (64 nodes)...
    uint32_t level_off = 0;
    uint32_t stride = n;
    for (int lv = 0; lv < levels; lv++) {
        uint32_t n_nodes = (uint32_t)1u << (3u * lv);
        uint32_t child_sz = stride >> 3;
        for (uint32_t u = 0; u < n_nodes; u++) {
            for (int j = 0; j < 8; j++) {
                uint32_t last_idx = u * stride + (uint32_t)(j + 1) * child_sz - 1u;
                nodes[level_off + u].keys[j] = (int32_t)(sorted[last_idx] ^ 0x80000000u);
            }
        }
        level_off += n_nodes;
        stride = child_sz;
    }
}

static NOINLINE uint32_t lb_btree8(const bnode_t *nodes, int levels, uint32_t n, uint32_t key) {
    __m256i vk = _mm256_set1_epi32((int32_t)(key ^ 0x80000000u));
    uint32_t level_off = 0;
    uint32_t u = 0;
    for (int lv = 0; lv < levels; lv++) {
        __m256i vn = _mm256_load_si256((const __m256i *)nodes[level_off + u].keys);
        // Unsigned key > vn  <=>  signed (key^0x80000000) > (vn^0x80000000)
        uint32_t m = (uint32_t)_mm256_movemask_ps(_mm256_castsi256_ps(_mm256_cmpgt_epi32(vk, vn)));
        uint32_t child = (uint32_t)__builtin_popcount(m);
        if (lv + 1 == levels) return u * 8u + child;
        u = u * 8u + child;
        if (child == 8u) return n; // past end of entire array
        level_off += 1u << (3u * lv);
    }
    return n;
}

// ---- Part B: select64(mask, k) — index of k-th set bit in u64 without pdep ----

static inline uint32_t select64_bitloop(uint64_t x, uint32_t k) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < 64; i++) {
        if ((x >> i) & 1ULL) {
            if (k == 0) return i;
            k--;
        }
    }
    return 64;
}

static inline uint32_t select64_blsr(uint64_t x, uint32_t k) {
    while (k--) x &= x - 1ULL;
    return (uint32_t)__builtin_ctzll(x);
}

static inline uint32_t select64_pdep(uint64_t x, uint32_t k) {
    return (uint32_t)__builtin_ctzll(_pdep_u64(1ULL << k, x));
}

// Vigna's broadword select64 (Sebastiano Vigna, WEA 2008): 0 branches, 0 pdep, runs identically on Zen 2!
static inline uint32_t select64_swar(uint64_t x, uint32_t k) {
    const uint64_t ones_step_4 = 0x1111111111111111ULL;
    const uint64_t ones_step_8 = 0x0101010101010101ULL;
    const uint64_t msbs_step_8 = 0x8080808080808080ULL;
    // Step 1: parallel popcount in bytes
    uint64_t a = x - ((x & 0xAAAAAAAAAAAAAAAAULL) >> 1);
    a = (a & 0x3333333333333333ULL) + ((a >> 2) & 0x3333333333333333ULL);
    a = ((a + (a >> 4)) & 0x0F0F0F0F0F0F0F0FULL) * ones_step_8; // byte prefix sums!
    // Step 2: find the byte containing the k-th bit
    uint64_t b = (a << 8);
    uint64_t k8 = (uint64_t)k * ones_step_8;
    // Compare each byte sum (with 0x80 offset) > k
    uint64_t lt = (((b | msbs_step_8) - k8) & msbs_step_8); // bit 7 set iff b_i >= k -> wait: use exact <= test!
    // Exact Vigna: msb set iff (byte_sum <= k)
    // Actually (((k8 | msbs_step_8) - a) & msbs_step_8):
    //   If a_i <= k (with a_i <= 64, k <= 63), (k + 128 - a_i) >= 128 -> bit 7 = 1!
    //   If a_i > k, (k + 128 - a_i) < 128 -> bit 7 = 0!
    // Count bytes where prefix_sum <= k -> index of target byte!
    (void)lt;
    uint64_t le_mask = ((k8 | msbs_step_8) - a) & msbs_step_8;
    uint32_t byte_pos = (uint32_t)(__builtin_popcountll(le_mask) * 8u);
    uint32_t prev_sum = (byte_pos == 0) ? 0u : (uint32_t)((a >> (byte_pos - 8u)) & 0xFFu);
    uint32_t rem = k - prev_sum;
    uint8_t byte_val = (uint8_t)(x >> byte_pos);
    // Find rem-th set bit in 8-bit byte_val using 4-bit nibble popcount or small branchless LUT?
    // Pure SWAR on 8 bits via ones_step_4:
    uint64_t b_spread = (uint64_t)byte_val * ones_step_8;
    uint64_t bit_mask = 0x8040201008040201ULL;
    // Each byte j has 0xFF if bit j of byte_val is 1, else 0x00 (using (b_spread & bit_mask) != 0)
    // Simply use pure arithmetic prefix: 8 bytes -> fast and branch-free!
    uint64_t spread = ((b_spread & bit_mask) + (msbs_step_8 - bit_mask)) & msbs_step_8;
    // bit 7 of byte j is 1 iff bit j of byte_val was 1!
    uint64_t sums = (spread >> 7) * ones_step_8; // prefix sum across the 8 bits!
    uint64_t r8 = (uint64_t)rem * ones_step_8;
    uint32_t bit_pos = (uint32_t)__builtin_popcountll(((r8 | msbs_step_8) - sums) & msbs_step_8);
    (void)ones_step_4;
    return byte_pos + bit_pos;
}

static NOINLINE uint64_t bench_sel_bit(const uint64_t *m, const uint8_t *k, int n) {
    uint64_t s = 0;
    for (int i = 0; i < n; i++) s += select64_bitloop(m[i], k[i]);
    return s;
}
static NOINLINE uint64_t bench_sel_blsr(const uint64_t *m, const uint8_t *k, int n) {
    uint64_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += select64_blsr(m[i], k[i]);
    return s;
}
static NOINLINE uint64_t bench_sel_pdep(const uint64_t *m, const uint8_t *k, int n) {
    uint64_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += select64_pdep(m[i], k[i]);
    return s;
}
static NOINLINE uint64_t bench_sel_swar(const uint64_t *m, const uint8_t *k, int n) {
    uint64_t s = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (int i = 0; i < n; i++) s += select64_swar(m[i], k[i]);
    return s;
}

static void run_search(uint32_t n, int levels, uint64_t *rng) {
    uint32_t *sorted = aligned_alloc_bytes(64, n * sizeof(uint32_t));
    uint32_t *eytz = aligned_alloc_bytes(64, (n + 1) * sizeof(uint32_t));
    uint32_t *oidx = aligned_alloc_bytes(64, (n + 1) * sizeof(uint32_t));
    uint32_t total_nodes = 0;
    for (int lv = 0; lv < levels; lv++) total_nodes += 1u << (3u * lv);
    bnode_t *bt = aligned_alloc_bytes(64, total_nodes * sizeof(bnode_t));
    uint32_t *qs = aligned_alloc_bytes(64, N_Q * sizeof(uint32_t));

    // Strictly increasing sorted keys
    uint32_t v = 5;
    for (uint32_t i = 0; i < n; i++) {
        v += (uint32_t)((splitmix64(rng) % 10u) + 1u);
        sorted[i] = v;
    }
    uint32_t pos = 0;
    build_eytzinger(sorted, eytz, oidx, n, 1, &pos);
    build_btree8(sorted, bt, levels, n);

    // Verify 100,000 random queries (including < sorted[0], exact hits, misses, > sorted[n-1])
    for (int i = 0; i < 100000; i++) {
        uint32_t key;
        if (i == 0) key = 0;
        else if (i == 1) key = sorted[n - 1] + 100;
        else if (i & 1) key = sorted[splitmix64(rng) % n];
        else key = (uint32_t)(splitmix64(rng) % (sorted[n - 1] + 20u));
        uint32_t r0 = lb_branchy(sorted, n, key);
        uint32_t r1 = lb_cmov(sorted, n, key);
        uint32_t r2 = lb_eytzinger(eytz, oidx, n, key);
        uint32_t r3 = lb_btree8(bt, levels, n, key);
        if (r0 != r1 || r0 != r2 || r0 != r3) {
            printf("FAIL search N=%u key=%u b=%u cmov=%u eytz=%u bt8=%u\n", n, key, r0, r1, r2, r3);
            exit(1);
        }
    }
    for (int i = 0; i < N_Q; i++) {
        qs[i] = (i & 1) ? sorted[splitmix64(rng) % n] : (uint32_t)(splitmix64(rng) % (sorted[n - 1] + 20u));
    }
    printf("--- Part A: Sorted search N=%u (%d levels, 0 mismatches on 100K) ---\n", n, levels);
    double t1[TRIALS], t2[TRIALS], t3[TRIALS], t4[TRIALS];
    uint64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t a = now_ns();
        for (int r = 0; r < 16; r++) { for (int i = 0; i < N_Q; i++) sink += lb_branchy(sorted, n, qs[i]); clobber_mem(); }
        uint64_t b = now_ns();
        if (t >= 0) t1[t] = (double)(b - a) / (double)(16 * N_Q);

        a = now_ns();
        for (int r = 0; r < 16; r++) { for (int i = 0; i < N_Q; i++) sink += lb_cmov(sorted, n, qs[i]); clobber_mem(); }
        b = now_ns();
        if (t >= 0) t2[t] = (double)(b - a) / (double)(16 * N_Q);

        a = now_ns();
        for (int r = 0; r < 16; r++) { for (int i = 0; i < N_Q; i++) sink += lb_eytzinger(eytz, oidx, n, qs[i]); clobber_mem(); }
        b = now_ns();
        if (t >= 0) t3[t] = (double)(b - a) / (double)(16 * N_Q);

        a = now_ns();
        for (int r = 0; r < 32; r++) { for (int i = 0; i < N_Q; i++) sink += lb_btree8(bt, levels, n, qs[i]); clobber_mem(); }
        b = now_ns();
        if (t >= 0) t4[t] = (double)(b - a) / (double)(32 * N_Q);
    }
    clobber_u64(&sink);
    double m1 = stats_report("binary search (branchy)", t1, TRIALS, "ns/q");
    double m2 = stats_report("binary search (cmov)", t2, TRIALS, "ns/q");
    double m3 = stats_report("Eytzinger layout (branchless)", t3, TRIALS, "ns/q");
    double m4 = stats_report("AVX2 8-wide B-tree (branchless)", t4, TRIALS, "ns/q");
    printf("  -> AVX2 B-tree vs branchy %.2fx, vs cmov %.2fx, vs Eytzinger %.2fx\n",
           m1 / m4, m2 / m4, m3 / m4);

    aligned_free_bytes(sorted); aligned_free_bytes(eytz);
    aligned_free_bytes(oidx); aligned_free_bytes(bt); aligned_free_bytes(qs);
}

int main(void) {
    pin_core(0);
    print_cpu_brand();
    uint64_t rng = 0xabcdef1234567890ULL;

    run_search(64, 2, &rng);
    run_search(512, 3, &rng);
    run_search(4096, 4, &rng);

    // Part B: select64 verification & benchmark
    for (int i = 0; i < 64; i++) {
        uint64_t m = 1ULL << i;
        if (select64_swar(m, 0) != (uint32_t)i || select64_pdep(m, 0) != (uint32_t)i ||
            select64_blsr(m, 0) != (uint32_t)i || select64_bitloop(m, 0) != (uint32_t)i) {
            printf("FAIL select64 single bit %d\n", i);
            return 1;
        }
        if (select64_swar(~0ULL, (uint32_t)i) != (uint32_t)i) {
            printf("FAIL select64 full mask %d\n", i);
            return 1;
        }
    }
    for (int i = 0; i < VERIFY_N; i++) {
        uint64_t m = splitmix64(&rng);
        if (m == 0) m = 1;
        uint32_t pc = (uint32_t)__builtin_popcountll(m);
        uint32_t k = (uint32_t)(splitmix64(&rng) % pc);
        uint32_t ref = select64_blsr(m, k);
        if (select64_swar(m, k) != ref || select64_pdep(m, k) != ref) {
            printf("FAIL select64 i=%d m=%llx k=%u ref=%u swar=%u\n",
                   i, (unsigned long long)m, k, ref, select64_swar(m, k));
            return 1;
        }
    }
    printf("--- Part B: select64(mask, k) (2M random + edges, 0 mismatches) ---\n");
    uint64_t *masks = aligned_alloc_bytes(64, N_Q * sizeof(uint64_t));
    uint8_t *ks = aligned_alloc_bytes(64, N_Q * sizeof(uint8_t));
    for (int i = 0; i < N_Q; i++) {
        uint64_t m = splitmix64(&rng);
        if (m == 0) m = 1;
        masks[i] = m;
        ks[i] = (uint8_t)(splitmix64(&rng) % (uint32_t)__builtin_popcountll(m));
    }
    double s1[TRIALS], s2[TRIALS], s3[TRIALS], s4[TRIALS];
    uint64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t a = now_ns();
        for (int r = 0; r < 16; r++) { sink += bench_sel_bit(masks, ks, N_Q); clobber_mem(); }
        uint64_t b = now_ns();
        if (t >= 0) s1[t] = (double)(b - a) / (double)(16 * N_Q);

        a = now_ns();
        for (int r = 0; r < 16; r++) { sink += bench_sel_blsr(masks, ks, N_Q); clobber_mem(); }
        b = now_ns();
        if (t >= 0) s2[t] = (double)(b - a) / (double)(16 * N_Q);

        a = now_ns();
        for (int r = 0; r < 64; r++) { sink += bench_sel_pdep(masks, ks, N_Q); clobber_mem(); }
        b = now_ns();
        if (t >= 0) s3[t] = (double)(b - a) / (double)(64 * N_Q);

        a = now_ns();
        for (int r = 0; r < 64; r++) { sink += bench_sel_swar(masks, ks, N_Q); clobber_mem(); }
        b = now_ns();
        if (t >= 0) s4[t] = (double)(b - a) / (double)(64 * N_Q);
    }
    clobber_u64(&sink);
    double r1 = stats_report("select64 (bit loop)", s1, TRIALS, "ns/op");
    double r2 = stats_report("select64 (tzcnt+blsr loop)", s2, TRIALS, "ns/op");
    double r3 = stats_report("select64 (pdep, microcode on Zen2)", s3, TRIALS, "ns/op");
    double r4 = stats_report("select64 (Vigna broadword SWAR)", s4, TRIALS, "ns/op");
    printf("  -> SWAR vs bitloop %.1fx, vs blsr %.1fx | pdep vs SWAR %.2fx (Zen 4 only)\n",
           r1 / r4, r2 / r4, r4 / r3);

    aligned_free_bytes(masks); aligned_free_bytes(ks);
    return 0;
}
