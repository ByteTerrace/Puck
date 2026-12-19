#include "common.h"

#define TEAR_ITERS 5000000ULL
#define BENCH_ITERS 5000000ULL
#define TRIALS 15

typedef struct {
    alignas(64) uint64_t lo;
    uint64_t hi;
    alignas(64) volatile int start;
    alignas(64) volatile int done;
    int mode;
    uint64_t tears;
    uint64_t reads;
} shared16_t;

static inline void store_split(shared16_t *s, uint64_t lo, uint64_t hi) {
    *(volatile uint64_t *)&s->lo = lo;
    *(volatile uint64_t *)&s->hi = hi;
}
static inline void load_split(const shared16_t *s, uint64_t *lo, uint64_t *hi) {
    *lo = *(const volatile uint64_t *)&s->lo;
    *hi = *(const volatile uint64_t *)&s->hi;
}

static inline void store_vmovdqa(shared16_t *s, uint64_t lo, uint64_t hi) {
    __m128i v = _mm_set_epi64x((long long)hi, (long long)lo);
    __asm__ volatile("vmovdqa %1, (%0)" : : "r"(&s->lo), "x"(v) : "memory");
}
static inline void load_vmovdqa(const shared16_t *s, uint64_t *lo, uint64_t *hi) {
    __m128i v;
    __asm__ volatile("vmovdqa (%1), %0" : "=x"(v) : "r"(&s->lo) : "memory");
    *lo = (uint64_t)_mm_cvtsi128_si64(v);
    *hi = (uint64_t)_mm_extract_epi64(v, 1);
}

// Portable inline asm wrapper: load via lock cmpxchg16b comparing against 0:0 -> leaves current value in rdx:rax!
static inline void store_cx16_safe(shared16_t *s, uint64_t lo, uint64_t hi) {
    uint64_t old_lo = s->lo, old_hi = s->hi;
    uint8_t ok = 0;
    uint64_t *ptr = &s->lo;
    do {
        __asm__ volatile("lock cmpxchg16b %3\n\t"
                         "sete %2"
                         : "+a"(old_lo), "+d"(old_hi), "=q"(ok), "+m"(*(uint64_t (*)[2])ptr)
                         : "b"(lo), "c"(hi)
                         : "cc", "memory");
    } while (!ok);
}

static inline void load_cx16_safe(const shared16_t *s, uint64_t *lo, uint64_t *hi) {
    uint64_t rax = 0, rdx = 0;
    const uint64_t *ptr = &s->lo;
    __asm__ volatile("lock cmpxchg16b %2"
                     : "+a"(rax), "+d"(rdx)
                     : "m"(*(const uint64_t (*)[2])ptr), "b"(0ULL), "c"(0ULL)
                     : "cc", "memory");
    *lo = rax;
    *hi = rdx;
}

static void *tear_writer(void *arg) {
    shared16_t *s = (shared16_t *)arg;
    pin_core(0);
    while (!s->start) _mm_pause();
    for (uint64_t v = 1; v <= TEAR_ITERS; v++) {
        if (s->mode == 0) store_split(s, v, ~v);
        else if (s->mode == 1) store_vmovdqa(s, v, ~v);
        else store_cx16_safe(s, v, ~v);
    }
    s->done = 1;
    return NULL;
}

static void *tear_reader(void *arg) {
    shared16_t *s = (shared16_t *)arg;
    pin_core(2);
    s->start = 1;
    uint64_t tears = 0, reads = 0;
    while (!s->done) {
        uint64_t lo, hi;
        if (s->mode == 0) load_split(s, &lo, &hi);
        else if (s->mode == 1) load_vmovdqa(s, &lo, &hi);
        else load_cx16_safe(s, &lo, &hi);
        if (lo != ~hi) tears++;
        reads++;
    }
    s->tears = tears;
    s->reads = reads;
    return NULL;
}

typedef struct {
    shared16_t *s;
    volatile int go;
    volatile int stop;
    int core;
    int mode; // 1=vmovdqa, 2=cx16
    uint64_t sink;
    uint64_t elapsed_ns;
} contend_arg_t;

static void *contend_reader(void *arg) {
    contend_arg_t *a = (contend_arg_t *)arg;
    pin_core(a->core);
    while (!a->go) _mm_pause();
    uint64_t sink = 0;
    uint64_t t0 = now_ns();
    for (uint64_t i = 0; i < BENCH_ITERS; i++) {
        uint64_t lo, hi;
        if (a->mode == 1) load_vmovdqa(a->s, &lo, &hi);
        else load_cx16_safe(a->s, &lo, &hi);
        sink ^= lo ^ hi;
    }
    uint64_t t1 = now_ns();
    a->sink = sink;
    a->elapsed_ns = t1 - t0;
    return NULL;
}

static void *contend_writer(void *arg) {
    contend_arg_t *a = (contend_arg_t *)arg;
    pin_core(a->core);
    uint64_t v = 1;
    while (!a->stop) {
        store_vmovdqa(a->s, v, ~v);
        v++;
    }
    return NULL;
}

int main(void) {
    pin_core(0);
    print_cpu_brand();

    shared16_t s;
    const char *names[3] = {"plain two 64-bit stores/loads", "aligned vmovdqa (16B)", "lock cmpxchg16b (16B)"};

    printf("--- Part A: Tearing test (core 0 writer, core 2 reader, %llu writes) ---\n",
           (unsigned long long)TEAR_ITERS);
    for (int mode = 0; mode < 3; mode++) {
        if (mode == 2 && !has_cx16()) continue;
        memset(&s, 0, sizeof(s));
        s.lo = 1; s.hi = ~1ULL;
        s.mode = mode;
        bench_thread_t tw, tr;
        thread_start(&tw, tear_writer, &s);
        thread_start(&tr, tear_reader, &s);
        thread_join(&tr);
        thread_join(&tw);
        printf("  %-32s tears=%llu / %llu reads (%.4f%%)\n",
               names[mode], (unsigned long long)s.tears, (unsigned long long)s.reads,
               s.reads ? 100.0 * (double)s.tears / (double)s.reads : 0.0);
    }

    printf("--- Part B: 16B load latency/throughput (%llu ops/trial) ---\n",
           (unsigned long long)BENCH_ITERS);
    double su_v[TRIALS], su_c[TRIALS], s2r_v[TRIALS], s2r_c[TRIALS], srw_v[TRIALS], srw_c[TRIALS];
    uint64_t sink = 0;
    s.lo = 42; s.hi = ~42ULL;

    // Uncontended single thread
    for (int t = 0; t < TRIALS; t++) {
        uint64_t t0 = now_ns();
        for (uint64_t i = 0; i < BENCH_ITERS; i++) {
            uint64_t lo, hi; load_vmovdqa(&s, &lo, &hi); sink ^= lo ^ hi;
        }
        su_v[t] = (double)(now_ns() - t0) / (double)BENCH_ITERS;

        t0 = now_ns();
        for (uint64_t i = 0; i < BENCH_ITERS; i++) {
            uint64_t lo, hi; load_cx16_safe(&s, &lo, &hi); sink ^= lo ^ hi;
        }
        su_c[t] = (double)(now_ns() - t0) / (double)BENCH_ITERS;
    }
    double mu_v = stats_report("uncontended vmovdqa load", su_v, TRIALS, "ns/op");
    double mu_c = stats_report("uncontended lock cmpxchg16b load", su_c, TRIALS, "ns/op");
    printf("  -> speedup: %.1fx\n", mu_c / mu_v);

    // 2 concurrent readers (core 0 & core 2): MESI Shared vs Exclusive bounce!
    for (int t = 0; t < TRIALS; t++) {
        for (int mode = 1; mode <= 2; mode++) {
            contend_arg_t r1 = {&s, 0, 0, 0, mode, 0, 0};
            contend_arg_t r2 = {&s, 0, 0, 2, mode, 0, 0};
            bench_thread_t t1, t2;
            thread_start(&t1, contend_reader, &r1);
            thread_start(&t2, contend_reader, &r2);
            r1.go = 1; r2.go = 1;
            thread_join(&t1); thread_join(&t2);
            double avg = 0.5 * ((double)r1.elapsed_ns + (double)r2.elapsed_ns) / (double)BENCH_ITERS;
            if (mode == 1) s2r_v[t] = avg; else s2r_c[t] = avg;
            sink ^= r1.sink ^ r2.sink;
        }
    }
    double m2r_v = stats_report("2 readers vmovdqa (Shared)", s2r_v, TRIALS, "ns/op");
    double m2r_c = stats_report("2 readers lock cmpxchg16b (bounce)", s2r_c, TRIALS, "ns/op");
    printf("  -> speedup: %.1fx\n", m2r_c / m2r_v);

    // 1 writer + 1 reader (core 0 writer, core 2 reader)
    for (int t = 0; t < TRIALS; t++) {
        for (int mode = 1; mode <= 2; mode++) {
            contend_arg_t w = {&s, 1, 0, 0, 1, 0, 0};
            contend_arg_t r = {&s, 1, 0, 2, mode, 0, 0};
            bench_thread_t tw, tr;
            thread_start(&tw, contend_writer, &w);
            thread_start(&tr, contend_reader, &r);
            thread_join(&tr);
            w.stop = 1;
            thread_join(&tw);
            double v = (double)r.elapsed_ns / (double)BENCH_ITERS;
            if (mode == 1) srw_v[t] = v; else srw_c[t] = v;
            sink ^= r.sink;
        }
    }
    double mrw_v = stats_report("1W+1R reader vmovdqa", srw_v, TRIALS, "ns/op");
    double mrw_c = stats_report("1W+1R reader lock cmpxchg16b", srw_c, TRIALS, "ns/op");
    printf("  -> speedup: %.1fx\n", mrw_c / mrw_v);

    clobber_u64(&sink);
    return 0;
}
