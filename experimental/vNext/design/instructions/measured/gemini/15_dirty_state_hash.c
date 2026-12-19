#include "common.h"

#define PAGES 1024u
#define PAGE_BYTES 4096u
#define ARENA_BYTES (PAGES * PAGE_BYTES) // 4 MiB
#define DIRTY_WORDS (PAGES / 64u)        // 16 u64 = 128 bytes
#define HASH_BYTES (PAGES * 16u)         // 16 KiB
#define WARMUP 5
#define TRIALS 25

// Exact XXH3-128 constants from src/std/xxh3.puck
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

static void xxh3_scalar_n(const uint8_t *data, size_t nbytes, uint64_t out[2]) {
    uint64_t acc[8];
    memcpy(acc, XXH3_INIT, 64);
    size_t nblk = nbytes / 1024u;
    for (size_t blk = 0; blk < nblk; blk++) {
        const uint8_t *b = data + blk * 1024u;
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
        if (blk + 1 < nblk) {
            for (int i = 0; i < 8; i++) {
                uint64_t x = acc[i];
                acc[i] = (x ^ (x >> 47) ^ r64(XXH3_SECRET + 128 + i * 8)) * 0x9e3779b1ULL;
            }
        }
    }
    const uint8_t *d = data + nbytes - 64;
    const uint8_t *k = XXH3_SECRET + 121;
    for (int i = 0; i < 8; i++) {
        uint64_t x = r64(d + i * 8);
        uint64_t kv = x ^ r64(k + i * 8);
        acc[i ^ 1] += x;
        acc[i] += (uint64_t)(uint32_t)kv * (kv >> 32);
    }
    out[0] = xxh_merge(acc, nbytes * 0x9e3779b185ebca87ULL, XXH3_SECRET + 11);
    out[1] = xxh_merge(acc, ~(nbytes * 0xc2b2ae3d27d4eb4fULL), XXH3_SECRET + 117);
}

static inline void xxh3_stripe_avx2(__m256i *a0, __m256i *a1, const uint8_t *d, const uint8_t *k) {
    __m256i d0 = _mm256_loadu_si256((const __m256i *)d);
    __m256i k0 = _mm256_loadu_si256((const __m256i *)k);
    __m256i x0 = _mm256_xor_si256(d0, k0);
    *a0 = _mm256_add_epi64(*a0, _mm256_shuffle_epi32(d0, _MM_SHUFFLE(1, 0, 3, 2)));
    *a0 = _mm256_add_epi64(*a0, _mm256_mul_epu32(x0, _mm256_srli_epi64(x0, 32)));

    __m256i d1 = _mm256_loadu_si256((const __m256i *)(d + 32));
    __m256i k1 = _mm256_loadu_si256((const __m256i *)(k + 32));
    __m256i x1 = _mm256_xor_si256(d1, k1);
    *a1 = _mm256_add_epi64(*a1, _mm256_shuffle_epi32(d1, _MM_SHUFFLE(1, 0, 3, 2)));
    *a1 = _mm256_add_epi64(*a1, _mm256_mul_epu32(x1, _mm256_srli_epi64(x1, 32)));
}

static void xxh3_avx2_n(const uint8_t *data, size_t nbytes, uint64_t out[2]) {
    __m256i a0 = _mm256_loadu_si256((const __m256i *)XXH3_INIT);
    __m256i a1 = _mm256_loadu_si256((const __m256i *)(XXH3_INIT + 4));
    const __m256i prime = _mm256_set1_epi32((int32_t)0x9e3779b1u);
    size_t nblk = nbytes / 1024u;
    for (size_t blk = 0; blk < nblk; blk++) {
        const uint8_t *b = data + blk * 1024u;
        for (int s = 0; s < 16; s++) xxh3_stripe_avx2(&a0, &a1, b + s * 64, XXH3_SECRET + s * 8);
        if (blk + 1 < nblk) {
            __m256i sk0 = _mm256_loadu_si256((const __m256i *)(XXH3_SECRET + 128));
            __m256i sk1 = _mm256_loadu_si256((const __m256i *)(XXH3_SECRET + 160));
            a0 = _mm256_xor_si256(_mm256_xor_si256(a0, _mm256_srli_epi64(a0, 47)), sk0);
            a1 = _mm256_xor_si256(_mm256_xor_si256(a1, _mm256_srli_epi64(a1, 47)), sk1);
            a0 = _mm256_add_epi64(_mm256_mul_epu32(a0, prime),
                                  _mm256_slli_epi64(_mm256_mul_epu32(_mm256_srli_epi64(a0, 32), prime), 32));
            a1 = _mm256_add_epi64(_mm256_mul_epu32(a1, prime),
                                  _mm256_slli_epi64(_mm256_mul_epu32(_mm256_srli_epi64(a1, 32), prime), 32));
        }
    }
    xxh3_stripe_avx2(&a0, &a1, data + nbytes - 64, XXH3_SECRET + 121);
    uint64_t acc[8];
    _mm256_storeu_si256((__m256i *)acc, a0);
    _mm256_storeu_si256((__m256i *)(acc + 4), a1);
    out[0] = xxh_merge(acc, nbytes * 0x9e3779b185ebca87ULL, XXH3_SECRET + 11);
    out[1] = xxh_merge(acc, ~(nbytes * 0xc2b2ae3d27d4eb4fULL), XXH3_SECRET + 117);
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
    __m256i any = _mm256_or_si256(acc0, acc1);
    return !_mm256_testz_si256(any, any);
}

// 1. All-scalar XXH3-128 (today's States.hash shape)
static NOINLINE void state_hash_all_scalar(const uint8_t *arena, uint64_t (*hashes)[2], uint64_t out[2]) {
    for (uint32_t i = 0; i < PAGES; i++) xxh3_scalar_n(arena + i * PAGE_BYTES, PAGE_BYTES, hashes[i]);
    xxh3_scalar_n((const uint8_t *)hashes, HASH_BYTES, out);
}

// 2. All-AVX2 XXH3-128
static NOINLINE void state_hash_all_avx2(const uint8_t *arena, uint64_t (*hashes)[2], uint64_t out[2]) {
    for (uint32_t i = 0; i < PAGES; i++) xxh3_avx2_n(arena + i * PAGE_BYTES, PAGE_BYTES, hashes[i]);
    xxh3_avx2_n((const uint8_t *)hashes, HASH_BYTES, out);
}

// 3. AVX2 diff-scan (prev vs cur, 8 MiB traffic) + selective AVX2 XXH3-128
static NOINLINE void state_hash_diff_avx2(const uint8_t *prev, const uint8_t *cur, uint64_t (*hashes)[2], uint64_t out[2]) {
    for (uint32_t i = 0; i < PAGES; i++) {
        if (page_dirty_avx2(prev + i * PAGE_BYTES, cur + i * PAGE_BYTES)) {
            xxh3_avx2_n(cur + i * PAGE_BYTES, PAGE_BYTES, hashes[i]);
        }
    }
    xxh3_avx2_n((const uint8_t *)hashes, HASH_BYTES, out);
}

// 4. 16-word (128-byte) dirty-page bitmask (tzcnt+blsr) + cached 16 KiB block_hashes + AVX2 XXH3-128
static NOINLINE void state_hash_dirty_mask(const uint8_t *cur, uint64_t dirty_mask[DIRTY_WORDS],
                                           const uint32_t *written_pages, uint32_t n_written,
                                           uint64_t (*hashes)[2], uint64_t out[2]) {
    // Include realistic write-marking cost inside the timed tick
    for (uint32_t k = 0; k < n_written; k++) {
        uint32_t p = written_pages[k];
        dirty_mask[p >> 6] |= (1ULL << (p & 63u));
    }
    for (uint32_t w = 0; w < DIRTY_WORDS; w++) {
        uint64_t bits = dirty_mask[w];
        if (!bits) continue;
        dirty_mask[w] = 0;
        uint32_t base = w * 64u;
        while (bits) {
            uint32_t p = base + (uint32_t)__builtin_ctzll(bits);
            xxh3_avx2_n(cur + p * PAGE_BYTES, PAGE_BYTES, hashes[p]);
            bits &= bits - 1ULL;
        }
    }
    xxh3_avx2_n((const uint8_t *)hashes, HASH_BYTES, out);
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    uint64_t rng = 0x9e3779b97f4a7c15ULL;
    uint8_t *prev = aligned_alloc_bytes(64, ARENA_BYTES);
    uint8_t *cur = aligned_alloc_bytes(64, ARENA_BYTES);
    uint64_t (*h_ref)[2] = aligned_alloc_bytes(64, HASH_BYTES);
    uint64_t (*h_avx)[2] = aligned_alloc_bytes(64, HASH_BYTES);
    uint64_t (*h_dif)[2] = aligned_alloc_bytes(64, HASH_BYTES);
    uint64_t (*h_msk)[2] = aligned_alloc_bytes(64, HASH_BYTES);
    uint64_t dirty_mask[DIRTY_WORDS] = {0};
    uint32_t written[PAGES];

    for (size_t i = 0; i < ARENA_BYTES; i += 8) {
        uint64_t v = splitmix64(&rng);
        memcpy(prev + i, &v, 8);
    }
    memcpy(cur, prev, ARENA_BYTES);
    // Warm baseline cached hashes from prev
    uint64_t o_ref[2], o_avx[2], o_dif[2], o_msk[2];
    state_hash_all_scalar(prev, h_ref, o_ref);
    state_hash_all_avx2(prev, h_avx, o_avx);
    if (memcmp(o_ref, o_avx, 16) != 0) { printf("FAIL initial state_t mismatch\n"); return 1; }

    // Baseline all-scalar & all-AVX2 once
    double ts[TRIALS], ta[TRIALS];
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        state_hash_all_scalar(cur, h_ref, o_ref); clobber_mem();
        uint64_t t1 = now_ns();
        if (t >= 0) ts[t] = (double)(t1 - t0) / 1000.0;

        t0 = now_ns();
        for (int r = 0; r < 8; r++) { state_hash_all_avx2(cur, h_avx, o_avx); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) ta[t] = (double)(t1 - t0) / 8000.0;
    }
    double ms = stats_report("4 MiB all pages (scalar XXH3)", ts, TRIALS, "us/tick");
    double ma = stats_report("4 MiB all pages (AVX2 XXH3)", ta, TRIALS, "us/tick");
    printf("  -> all-AVX2 vs all-scalar: %.1fx\n", ms / ma);

    const uint32_t counts[] = {1, 5, 10, 51, 205, 512, 1024};
    for (int ci = 0; ci < 7; ci++) {
        uint32_t d = counts[ci];
        memcpy(cur, prev, ARENA_BYTES);
        // Pick d distinct dirty pages deterministically
        uint32_t perm[PAGES];
        for (uint32_t i = 0; i < PAGES; i++) perm[i] = i;
        for (uint32_t i = PAGES - 1; i > 0; i--) {
            uint32_t j = (uint32_t)(splitmix64(&rng) % (i + 1));
            uint32_t tmp = perm[i]; perm[i] = perm[j]; perm[j] = tmp;
        }
        for (uint32_t k = 0; k < d; k++) {
            written[k] = perm[k];
            cur[written[k] * PAGE_BYTES + 24] ^= 0xA5u;
        }
        state_hash_all_scalar(cur, h_ref, o_ref);
        memcpy(h_dif, h_avx, HASH_BYTES);
        memcpy(h_msk, h_avx, HASH_BYTES);
        state_hash_diff_avx2(prev, cur, h_dif, o_dif);
        state_hash_dirty_mask(cur, dirty_mask, written, d, h_msk, o_msk);
        if (memcmp(o_ref, o_dif, 16) != 0 || memcmp(o_ref, o_msk, 16) != 0) {
            printf("FAIL dirty=%u hash mismatch\n", d);
            return 1;
        }
        double td[TRIALS], tm[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < 8; r++) { state_hash_diff_avx2(prev, cur, h_dif, o_dif); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) td[t] = (double)(t1 - t0) / 8000.0;

            t0 = now_ns();
            for (int r = 0; r < 32; r++) { state_hash_dirty_mask(cur, dirty_mask, written, d, h_msk, o_msk); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) tm[t] = (double)(t1 - t0) / 32000.0;
        }
        char ld[48], lm[48];
        snprintf(ld, sizeof(ld), "diff-scan+AVX2 (%u/1024 dirty)", d);
        snprintf(lm, sizeof(lm), "dirty-mask+cache (%u/1024 dirty)", d);
        double md = stats_report(ld, td, TRIALS, "us/tick");
        double mm = stats_report(lm, tm, TRIALS, "us/tick");
        printf("  -> dirty-mask vs scalar %.1fx, vs all-AVX2 %.1fx, vs diff-scan %.1fx\n",
               ms / mm, ma / mm, md / mm);
    }

    aligned_free_bytes(prev); aligned_free_bytes(cur);
    aligned_free_bytes(h_ref); aligned_free_bytes(h_avx);
    aligned_free_bytes(h_dif); aligned_free_bytes(h_msk);
    return 0;
}
