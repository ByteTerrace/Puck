#include "common.h"

#define WALK_N 1048576u
#define WARMUP 3
#define TRIALS 15

typedef struct {
    int64_t x, y, z, w;
    uint64_t flags, id, a, b;
} body_t; // 64 bytes

static NOINLINE int64_t walk_plain(const body_t *bodies, const uint32_t *handles, uint32_t n) {
    int64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < n; i++) {
        const body_t *b = &bodies[handles[i]];
        sum += b->x + (int64_t)b->flags;
    }
    return sum;
}

static NOINLINE int64_t walk_prefetch(const body_t *bodies, const uint32_t *handles, uint32_t n, uint32_t k) {
    int64_t sum = 0;
    uint32_t i = 0;
    uint32_t lim = (n > k) ? (n - k) : 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (; i < lim; i++) {
        _mm_prefetch((const char *)&bodies[handles[i + k]], _MM_HINT_T0);
        const body_t *b = &bodies[handles[i]];
        sum += b->x + (int64_t)b->flags;
    }
    for (; i < n; i++) {
        const body_t *b = &bodies[handles[i]];
        sum += b->x + (int64_t)b->flags;
    }
    return sum;
}

static NOINLINE int64_t seq_plain(const body_t *bodies, uint32_t n) {
    int64_t sum = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (uint32_t i = 0; i < n; i++) {
        sum += bodies[i].x + (int64_t)bodies[i].flags;
    }
    return sum;
}

static NOINLINE int64_t seq_pref_t0(const body_t *bodies, uint32_t n) {
    int64_t sum = 0;
    uint32_t lim = (n > 8) ? (n - 8) : 0;
    uint32_t i = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (; i < lim; i++) {
        _mm_prefetch((const char *)&bodies[i + 8], _MM_HINT_T0);
        sum += bodies[i].x + (int64_t)bodies[i].flags;
    }
    for (; i < n; i++) sum += bodies[i].x + (int64_t)bodies[i].flags;
    return sum;
}

static NOINLINE int64_t seq_pref_nta(const body_t *bodies, uint32_t n) {
    int64_t sum = 0;
    uint32_t lim = (n > 8) ? (n - 8) : 0;
    uint32_t i = 0;
#ifdef __clang__
#pragma clang loop vectorize(disable) interleave(disable)
#endif
    for (; i < lim; i++) {
        _mm_prefetch((const char *)&bodies[i + 8], _MM_HINT_NTA);
        sum += bodies[i].x + (int64_t)bodies[i].flags;
    }
    for (; i < n; i++) sum += bodies[i].x + (int64_t)bodies[i].flags;
    return sum;
}

static void run_random(const char *label, uint32_t count, uint64_t *rng) {
    printf("--- Part A: Random handle walk (%s, %u bodies x 64B) ---\n", label, count);
    body_t *bodies = aligned_alloc_bytes(64, (size_t)count * sizeof(body_t));
    uint32_t *handles = aligned_alloc_bytes(64, WALK_N * sizeof(uint32_t));
    for (uint32_t i = 0; i < count; i++) {
        bodies[i].x = (int64_t)(splitmix64(rng) & 0xFFFF);
        bodies[i].flags = splitmix64(rng) & 0xFF;
    }
    for (uint32_t i = 0; i < WALK_N; i++) {
        handles[i] = (uint32_t)(splitmix64(rng) % count);
    }
    int64_t ref = walk_plain(bodies, handles, WALK_N);
    if (walk_prefetch(bodies, handles, WALK_N, 8) != ref ||
        walk_prefetch(bodies, handles, WALK_N, 16) != ref ||
        walk_prefetch(bodies, handles, WALK_N, 32) != ref) {
        printf("FAIL random checksum\n");
        exit(1);
    }
    double sp[TRIALS], s8[TRIALS], s16[TRIALS], s32[TRIALS];
    int64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        sink ^= walk_plain(bodies, handles, WALK_N);
        uint64_t t1 = now_ns();
        if (t >= 0) sp[t] = (double)(t1 - t0) / (double)WALK_N;

        t0 = now_ns();
        sink ^= walk_prefetch(bodies, handles, WALK_N, 8);
        t1 = now_ns();
        if (t >= 0) s8[t] = (double)(t1 - t0) / (double)WALK_N;

        t0 = now_ns();
        sink ^= walk_prefetch(bodies, handles, WALK_N, 16);
        t1 = now_ns();
        if (t >= 0) s16[t] = (double)(t1 - t0) / (double)WALK_N;

        t0 = now_ns();
        sink ^= walk_prefetch(bodies, handles, WALK_N, 32);
        t1 = now_ns();
        if (t >= 0) s32[t] = (double)(t1 - t0) / (double)WALK_N;
    }
    uint64_t u = (uint64_t)sink;
    clobber_u64(&u);
    double mp = stats_report("random walk (plain)", sp, TRIALS, "ns/item");
    double m8 = stats_report("random walk (prefetcht0 K=8)", s8, TRIALS, "ns/item");
    double m16 = stats_report("random walk (prefetcht0 K=16)", s16, TRIALS, "ns/item");
    double m32 = stats_report("random walk (prefetcht0 K=32)", s32, TRIALS, "ns/item");
    printf("  -> speedup: K=8 %.2fx, K=16 %.2fx, K=32 %.2fx\n", mp / m8, mp / m16, mp / m32);
    aligned_free_bytes(bodies);
    aligned_free_bytes(handles);
}

static void run_seq(const char *label, uint32_t count, uint64_t *rng) {
    printf("--- Part B: Sequential scan (%s, %u bodies x 64B) ---\n", label, count);
    body_t *bodies = aligned_alloc_bytes(64, (size_t)count * sizeof(body_t));
    for (uint32_t i = 0; i < count; i++) {
        bodies[i].x = (int64_t)(splitmix64(rng) & 0xFFFF);
        bodies[i].flags = splitmix64(rng) & 0xFF;
    }
    int64_t ref = seq_plain(bodies, count);
    if (seq_pref_t0(bodies, count) != ref || seq_pref_nta(bodies, count) != ref) {
        printf("FAIL seq checksum\n");
        exit(1);
    }
    int reps = (count <= 65536) ? 16 : 1;
    double sp[TRIALS], st0[TRIALS], snta[TRIALS];
    int64_t sink = 0;
    for (int t = -WARMUP; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        for (int r = 0; r < reps; r++) { sink ^= seq_plain(bodies, count); clobber_mem(); }
        uint64_t t1 = now_ns();
        if (t >= 0) sp[t] = (double)(t1 - t0) / (double)(reps * (double)count);

        t0 = now_ns();
        for (int r = 0; r < reps; r++) { sink ^= seq_pref_t0(bodies, count); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) st0[t] = (double)(t1 - t0) / (double)(reps * (double)count);

        t0 = now_ns();
        for (int r = 0; r < reps; r++) { sink ^= seq_pref_nta(bodies, count); clobber_mem(); }
        t1 = now_ns();
        if (t >= 0) snta[t] = (double)(t1 - t0) / (double)(reps * (double)count);
    }
    uint64_t u = (uint64_t)sink;
    clobber_u64(&u);
    double mp = stats_report("sequential scan (plain)", sp, TRIALS, "ns/item");
    double mt0 = stats_report("sequential scan (prefetcht0 K=8)", st0, TRIALS, "ns/item");
    double mnta = stats_report("sequential scan (prefetchnta K=8)", snta, TRIALS, "ns/item");
    printf("  -> speedup: T0 %.2fx, NTA %.2fx\n", mp / mt0, mp / mnta);
    aligned_free_bytes(bodies);
}

int main(void) {
    pin_core(0);
    print_cpu_brand();
    uint64_t rng = 0xdeadbeefcafebabeULL;

    run_random("16 MiB", 262144u, &rng);
    run_random("128 MiB", 2097152u, &rng);
    run_seq("4 MiB", 65536u, &rng);
    run_seq("128 MiB", 2097152u, &rng);
    return 0;
}
