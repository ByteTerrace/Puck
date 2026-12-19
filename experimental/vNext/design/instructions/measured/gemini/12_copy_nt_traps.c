#include "common.h"

#define WARMUP 5
#define TRIALS 25

// Plain 1-byte copy (src/std/bytes.puck:6-10)
static NOINLINE void copy_plain(uint8_t *dst, const uint8_t *src, size_t n) {
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (size_t i = 0; i < n; i++) dst[i] = src[i];
}

// Overlapped head+tail + AVX2 unrolled 4x32B copy
static NOINLINE void copy_avx2(uint8_t *RESTRICT dst, const uint8_t *RESTRICT src, size_t n) {
    if (n <= 32) {
        if (n >= 16) {
            __m128i a = _mm_loadu_si128((const __m128i *)src);
            __m128i b = _mm_loadu_si128((const __m128i *)(src + n - 16));
            _mm_storeu_si128((__m128i *)dst, a);
            _mm_storeu_si128((__m128i *)(dst + n - 16), b);
        } else if (n >= 8) {
            uint64_t a, b;
            memcpy(&a, src, 8); memcpy(&b, src + n - 8, 8);
            memcpy(dst, &a, 8); memcpy(dst + n - 8, &b, 8);
        } else {
            for (size_t i = 0; i < n; i++) dst[i] = src[i];
        }
        return;
    }
    if (n < 128) {
        size_t i = 0;
        for (; i + 32 <= n; i += 32) {
            _mm256_storeu_si256((__m256i *)(dst + i), _mm256_loadu_si256((const __m256i *)(src + i)));
        }
        if (i < n) {
            _mm256_storeu_si256((__m256i *)(dst + n - 32), _mm256_loadu_si256((const __m256i *)(src + n - 32)));
        }
        return;
    }
    size_t i = 0;
    for (; i + 128 <= n; i += 128) {
        __m256i a = _mm256_loadu_si256((const __m256i *)(src + i));
        __m256i b = _mm256_loadu_si256((const __m256i *)(src + i + 32));
        __m256i c = _mm256_loadu_si256((const __m256i *)(src + i + 64));
        __m256i d = _mm256_loadu_si256((const __m256i *)(src + i + 96));
        _mm256_storeu_si256((__m256i *)(dst + i), a);
        _mm256_storeu_si256((__m256i *)(dst + i + 32), b);
        _mm256_storeu_si256((__m256i *)(dst + i + 64), c);
        _mm256_storeu_si256((__m256i *)(dst + i + 96), d);
    }
    for (; i + 32 <= n; i += 32) {
        _mm256_storeu_si256((__m256i *)(dst + i), _mm256_loadu_si256((const __m256i *)(src + i)));
    }
    if (i < n) {
        _mm256_storeu_si256((__m256i *)(dst + n - 32), _mm256_loadu_si256((const __m256i *)(src + n - 32)));
    }
}

static NOINLINE void copy_repmovsb(uint8_t *dst, const uint8_t *src, size_t n) {
    __asm__ volatile("rep movsb"
                     : "+D"(dst), "+S"(src), "+c"(n)
                     :
                     : "memory");
}

static NOINLINE uint64_t readback_sum(const uint8_t *p, size_t n) {
    uint64_t sum = 0;
    for (size_t i = 0; i < n; i += 64) {
        uint64_t v;
        memcpy(&v, p + i, 8);
        sum += v;
    }
    return sum;
}

static NOINLINE void copy_nt(uint8_t *RESTRICT dst, const uint8_t *RESTRICT src, size_t n) {
    for (size_t i = 0; i + 64 <= n; i += 64) {
        __m256i a = _mm256_loadu_si256((const __m256i *)(src + i));
        __m256i b = _mm256_loadu_si256((const __m256i *)(src + i + 32));
        _mm256_stream_si256((__m256i *)(dst + i), a);
        _mm256_stream_si256((__m256i *)(dst + i + 32), b);
    }
    _mm_sfence();
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    uint64_t rng = 0x777788889999aaaaULL;
    const size_t max_sz = 4u * 1024u * 1024u;
    uint8_t *src = aligned_alloc_bytes(64, max_sz);
    uint8_t *dst = aligned_alloc_bytes(64, max_sz);
    for (size_t i = 0; i < max_sz; i += 8) {
        uint64_t v = splitmix64(&rng);
        memcpy(src + i, &v, 8);
    }

    printf("--- Part A: Bytes.copy (plain vs AVX2 vs rep movsb) ---\n");
    const size_t sizes[] = {16, 48, 256, 4096, 65536, 1048576};
    for (int si = 0; si < 6; si++) {
        size_t sz = sizes[si];
        int reps = (sz <= 256) ? 16384 : (sz <= 4096) ? 4096 : (sz <= 65536) ? 512 : 32;
        copy_plain(dst, src, sz);
        if (memcmp(dst, src, sz) != 0) return 1;
        memset(dst, 0, sz); copy_avx2(dst, src, sz);
        if (memcmp(dst, src, sz) != 0) return 1;
        memset(dst, 0, sz); copy_repmovsb(dst, src, sz);
        if (memcmp(dst, src, sz) != 0) return 1;

        double sp[TRIALS], sa[TRIALS], sr[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < reps; r++) { copy_plain(dst, src, sz); clobber_mem(); }
            uint64_t t1 = now_ns();
            if (t >= 0) sp[t] = (double)(t1 - t0) / (double)reps;

            t0 = now_ns();
            for (int r = 0; r < reps; r++) { copy_avx2(dst, src, sz); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) sa[t] = (double)(t1 - t0) / (double)reps;

            t0 = now_ns();
            for (int r = 0; r < reps; r++) { copy_repmovsb(dst, src, sz); clobber_mem(); }
            t1 = now_ns();
            if (t >= 0) sr[t] = (double)(t1 - t0) / (double)reps;
        }
        char l1[48], l2[48], l3[48];
        snprintf(l1, sizeof(l1), "copy %zuB (plain byte loop)", sz);
        snprintf(l2, sizeof(l2), "copy %zuB (AVX2 unrolled)", sz);
        snprintf(l3, sizeof(l3), "copy %zuB (rep movsb)", sz);
        double mp = stats_report(l1, sp, TRIALS, "ns");
        double ma = stats_report(l2, sa, TRIALS, "ns");
        double mr = stats_report(l3, sr, TRIALS, "ns");
        printf("  -> vs plain: AVX2 %.1fx, rep movsb %.1fx (rep/AVX2=%.2fx)\n", mp / ma, mp / mr, mr / ma);
    }

    printf("--- Part B: Write-then-readback trap (vmovdqu vs vmovntdq+sfence) ---\n");
    const size_t ntsizes[] = {4096, 65536, 4194304};
    uint64_t sink = 0;
    for (int si = 0; si < 3; si++) {
        size_t sz = ntsizes[si];
        int reps = (sz <= 4096) ? 2048 : (sz <= 65536) ? 256 : 8;
        double sc[TRIALS], sn[TRIALS];
        for (int t = -WARMUP; t < TRIALS; t++) {
            uint64_t t0 = now_ns();
            for (int r = 0; r < reps; r++) { copy_avx2(dst, src, sz); sink += readback_sum(dst, sz); }
            uint64_t t1 = now_ns();
            if (t >= 0) sc[t] = (double)(t1 - t0) / (double)reps;

            t0 = now_ns();
            for (int r = 0; r < reps; r++) { copy_nt(dst, src, sz); sink += readback_sum(dst, sz); }
            t1 = now_ns();
            if (t >= 0) sn[t] = (double)(t1 - t0) / (double)reps;
        }
        char l1[48], l2[48];
        snprintf(l1, sizeof(l1), "copy+read %zuB (cached vmovdqu)", sz);
        snprintf(l2, sizeof(l2), "copy+read %zuB (NT vmovntdq+sfence)", sz);
        double mc = stats_report(l1, sc, TRIALS, "ns");
        double mn = stats_report(l2, sn, TRIALS, "ns");
        printf("  -> NT/cached ratio: %.2fx (>1.0 = NT SLOWER)\n", mn / mc);
    }
    clobber_u64(&sink);

    aligned_free_bytes(src);
    aligned_free_bytes(dst);
    return 0;
}
