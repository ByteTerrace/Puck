#include "common.h"

#define RING_CAP 1024u
#define RING_MASK (RING_CAP - 1u)
#define N_EVENTS 10000000ULL
#define TRIALS 11

typedef struct {
    uint16_t kind;
    uint16_t code;
    uint32_t device;
    int32_t value;
    uint32_t time;
} event_t;

// Current Devices.Ring layout (src/node/devices.puck:19): written and read share cache line 0
typedef struct {
    alignas(64) uint32_t capacity;
    uint32_t zero;
    uint64_t written;
    uint64_t read;
    uint64_t rest[5];
    event_t events[RING_CAP];
} ring_shared_t;

// Cache-line separated + cached remote indices
typedef struct {
    alignas(64) uint64_t written;
    uint64_t cached_read;
    alignas(64) uint64_t read;
    uint64_t cached_written;
    alignas(64) event_t events[RING_CAP];
} ring_sep_t;

static inline uint64_t load_acq(const uint64_t *p) {
    uint64_t v = *(const volatile uint64_t *)p;
    __asm__ volatile("" ::: "memory");
    return v;
}
static inline void store_rel(uint64_t *p, uint64_t v) {
    __asm__ volatile("" ::: "memory");
    *(volatile uint64_t *)p = v;
}

typedef struct {
    ring_shared_t *rs;
    ring_sep_t *rp;
    uint64_t checksum;
    uint64_t elapsed_ns;
    volatile int start;
} spsc_arg_t;

static void *prod_shared(void *arg) {
    spsc_arg_t *a = (spsc_arg_t *)arg;
    ring_shared_t *r = a->rs;
    pin_core(0);
    while (!a->start) _mm_pause();
    uint64_t t0 = now_ns();
    for (uint64_t i = 0; i < N_EVENTS; i++) {
        uint64_t w = r->written;
        while (w - load_acq(&r->read) >= RING_CAP) _mm_pause();
        event_t *e = &r->events[w & RING_MASK];
        e->kind = 1;
        e->code = (uint16_t)(i & 1u);
        e->device = (uint32_t)i;
        e->value = (int32_t)(i ^ 0x5A5Au);
        e->time = (uint32_t)i;
        store_rel(&r->written, w + 1);
    }
    a->elapsed_ns = now_ns() - t0;
    return NULL;
}

static void *cons_shared(void *arg) {
    spsc_arg_t *a = (spsc_arg_t *)arg;
    ring_shared_t *r = a->rs;
    pin_core(2);
    a->start = 1;
    uint64_t sum = 0;
    uint64_t t0 = now_ns();
    for (uint64_t i = 0; i < N_EVENTS; i++) {
        uint64_t rd = r->read;
        while (rd == load_acq(&r->written)) _mm_pause();
        event_t *e = &r->events[rd & RING_MASK];
        sum += (uint64_t)e->device ^ (uint64_t)(uint32_t)e->value;
        store_rel(&r->read, rd + 1);
    }
    a->elapsed_ns = now_ns() - t0;
    a->checksum = sum;
    return NULL;
}

static void *prod_sep(void *arg) {
    spsc_arg_t *a = (spsc_arg_t *)arg;
    ring_sep_t *r = a->rp;
    pin_core(0);
    while (!a->start) _mm_pause();
    uint64_t w = r->written;
    uint64_t cached_r = r->cached_read;
    uint64_t t0 = now_ns();
    for (uint64_t i = 0; i < N_EVENTS; i++) {
        if (w - cached_r >= RING_CAP) {
            do {
                cached_r = load_acq(&r->read);
            } while (w - cached_r >= RING_CAP);
        }
        event_t *e = &r->events[w & RING_MASK];
        e->kind = 1;
        e->code = (uint16_t)(i & 1u);
        e->device = (uint32_t)i;
        e->value = (int32_t)(i ^ 0x5A5Au);
        e->time = (uint32_t)i;
        w++;
        store_rel(&r->written, w);
    }
    r->cached_read = cached_r;
    a->elapsed_ns = now_ns() - t0;
    return NULL;
}

static void *cons_sep(void *arg) {
    spsc_arg_t *a = (spsc_arg_t *)arg;
    ring_sep_t *r = a->rp;
    pin_core(2);
    a->start = 1;
    uint64_t rd = r->read;
    uint64_t cached_w = r->cached_written;
    uint64_t sum = 0;
    uint64_t batch = 0;
    uint64_t t0 = now_ns();
    for (uint64_t i = 0; i < N_EVENTS; i++) {
        if (rd == cached_w) {
            if (batch) { store_rel(&r->read, rd); batch = 0; }
            do {
                cached_w = load_acq(&r->written);
            } while (rd == cached_w);
        }
        event_t *e = &r->events[rd & RING_MASK];
        sum += (uint64_t)e->device ^ (uint64_t)(uint32_t)e->value;
        rd++;
        if (++batch == 32) {
            store_rel(&r->read, rd);
            batch = 0;
        }
    }
    store_rel(&r->read, rd);
    r->cached_written = cached_w;
    a->elapsed_ns = now_ns() - t0;
    a->checksum = sum;
    return NULL;
}

int main(void) {
    print_cpu_brand();
    ring_shared_t *rs = aligned_alloc_bytes(64, sizeof(ring_shared_t));
    ring_sep_t *rp = aligned_alloc_bytes(64, sizeof(ring_sep_t));

    uint64_t expected = 0;
    for (uint64_t i = 0; i < N_EVENTS; i++) {
        expected += (uint64_t)(uint32_t)i ^ (uint64_t)(uint32_t)(i ^ 0x5A5Au);
    }

    double ts[TRIALS], tc[TRIALS];
    for (int t = 0; t < TRIALS; t++) {
        memset(rs, 0, sizeof(*rs));
        rs->capacity = RING_CAP;
        spsc_arg_t pa = {rs, NULL, 0, 0, 0};
        spsc_arg_t ca = {rs, NULL, 0, 0, 0};
        bench_thread_t tp, tc_t;
        thread_start(&tp, prod_shared, &pa);
        thread_start(&tc_t, cons_shared, &ca);
        // Tie start signal properly
        pa.start = 1;
        thread_join(&tp);
        thread_join(&tc_t);
        if (ca.checksum != expected) { printf("FAIL shared checksum\n"); return 1; }
        ts[t] = (double)(pa.elapsed_ns > ca.elapsed_ns ? pa.elapsed_ns : ca.elapsed_ns) / (double)N_EVENTS;

        memset(rp, 0, sizeof(*rp));
        spsc_arg_t pa2 = {NULL, rp, 0, 0, 0};
        spsc_arg_t ca2 = {NULL, rp, 0, 0, 0};
        thread_start(&tp, prod_sep, &pa2);
        thread_start(&tc_t, cons_sep, &ca2);
        pa2.start = 1;
        thread_join(&tp);
        thread_join(&tc_t);
        if (ca2.checksum != expected) { printf("FAIL sep checksum\n"); return 1; }
        tc[t] = (double)(pa2.elapsed_ns > ca2.elapsed_ns ? pa2.elapsed_ns : ca2.elapsed_ns) / (double)N_EVENTS;
    }

    printf("Verified: %llu events checksum matched on both rings\n", (unsigned long long)N_EVENTS);
    double ms = stats_report("Devices.Ring (shared line, uncached)", ts, TRIALS, "ns/ev");
    double mc = stats_report("Separated lines + cached idx (batch 32)", tc, TRIALS, "ns/ev");
    printf("  -> speedup: %.2fx\n", ms / mc);

    aligned_free_bytes(rs);
    aligned_free_bytes(rp);
    return 0;
}
