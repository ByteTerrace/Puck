#ifndef GEMINI_COMMON_H
#define GEMINI_COMMON_H

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#define _GNU_SOURCE
#include <pthread.h>
#include <sched.h>
#include <time.h>
#include <x86intrin.h>
#include <unistd.h>
#endif

#include <immintrin.h>
#include <stdalign.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(__GNUC__) || defined(__clang__)
#define NOINLINE __attribute__((noinline))
#define RESTRICT __restrict__
#else
#define NOINLINE __declspec(noinline)
#define RESTRICT __restrict
#endif

static inline void clobber_mem(void) {
    __asm__ volatile("" ::: "memory");
}

static inline void clobber_u64(uint64_t *x) {
    __asm__ volatile("" : "+r"(*x));
}

static inline void clobber_ptr(void *p) {
    __asm__ volatile("" : : "r"(p) : "memory");
}

static inline void *aligned_alloc_bytes(size_t align, size_t size) {
    if (align < sizeof(void *)) align = sizeof(void *);
    size_t padded = (size + align - 1) & ~(align - 1);
#if defined(_WIN32)
    return _aligned_malloc(padded, align);
#else
    void *ptr = NULL;
    if (posix_memalign(&ptr, align, padded) != 0) return NULL;
    return ptr;
#endif
}

static inline void aligned_free_bytes(void *ptr) {
#if defined(_WIN32)
    _aligned_free(ptr);
#else
    free(ptr);
#endif
}

static inline int pin_core(int core) {
#if defined(_WIN32)
    DWORD_PTR mask = (DWORD_PTR)1u << core;
    return SetThreadAffinityMask(GetCurrentThread(), mask) != 0 ? 0 : -1;
#else
    cpu_set_t set;
    CPU_ZERO(&set);
    CPU_SET(core, &set);
    return sched_setaffinity(0, sizeof(set), &set);
#endif
}

static inline uint64_t udiv128_by_u64(uint64_t hi, uint64_t lo, uint64_t d, uint64_t *rem) {
    uint64_t q, r;
    __asm__("divq %4"
            : "=a"(q), "=d"(r)
            : "a"(lo), "d"(hi), "r"(d)
            : "cc");
    if (rem) *rem = r;
    return q;
}

static inline uint64_t now_ns(void) {
#if defined(_WIN32)
    static LARGE_INTEGER freq = {0};
    LARGE_INTEGER ctr;
    if (freq.QuadPart == 0) QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&ctr);
    uint64_t c = (uint64_t)ctr.QuadPart;
    uint64_t f = (uint64_t)freq.QuadPart;
    uint64_t sec = c / f;
    uint64_t rem = c % f;
    return sec * 1000000000ULL + (rem * 1000000000ULL) / f;
#else
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000000000ULL + (uint64_t)ts.tv_nsec;
#endif
}

static inline uint64_t rdtsc_u64(void) {
    unsigned int lo, hi;
    __asm__ volatile("rdtsc" : "=a"(lo), "=d"(hi));
    return ((uint64_t)hi << 32) | lo;
}

static inline void cpuid_ex(uint32_t leaf, uint32_t subleaf, uint32_t out[4]) {
    __asm__ volatile("cpuid"
                     : "=a"(out[0]), "=b"(out[1]), "=c"(out[2]), "=d"(out[3])
                     : "a"(leaf), "c"(subleaf));
}

static inline uint64_t xgetbv0(void) {
    uint32_t lo, hi;
    __asm__ volatile("xgetbv" : "=a"(lo), "=d"(hi) : "c"(0));
    return ((uint64_t)hi << 32) | lo;
}

static inline bool has_avx512f_vl(void) {
    uint32_t r[4];
    cpuid_ex(0, 0, r);
    if (r[0] < 7) return false;
    cpuid_ex(1, 0, r);
    bool osxsave = (r[2] & (1u << 27)) != 0;
    bool avx = (r[2] & (1u << 28)) != 0;
    if (!osxsave || !avx) return false;
    uint64_t xcr0 = xgetbv0();
    // XMM(1), YMM(2), opmask(5), ZMM_hi256(6), Hi16_ZMM(7)
    if ((xcr0 & 0xE6u) != 0xE6u) return false;
    cpuid_ex(7, 0, r);
    return ((r[1] & (1u << 16)) != 0) && ((r[1] & (1u << 31)) != 0);
}

static inline bool has_mwaitx(void) {
    uint32_t r[4];
    cpuid_ex(0x80000000u, 0, r);
    if (r[0] < 0x80000001u) return false;
    cpuid_ex(0x80000001u, 0, r);
    return (r[2] & (1u << 29)) != 0;
}

static inline bool has_waitpkg(void) {
    uint32_t r[4];
    cpuid_ex(0, 0, r);
    if (r[0] < 7) return false;
    cpuid_ex(7, 0, r);
    return (r[2] & (1u << 5)) != 0;
}

static inline bool has_cx16(void) {
    uint32_t r[4];
    cpuid_ex(1, 0, r);
    return (r[2] & (1u << 13)) != 0;
}

static inline bool has_bmi2(void) {
    uint32_t r[4];
    cpuid_ex(0, 0, r);
    if (r[0] < 7) return false;
    cpuid_ex(7, 0, r);
    return (r[1] & (1u << 8)) != 0;
}

static inline void print_cpu_brand(void) {
    uint32_t r[4];
    cpuid_ex(0x80000000u, 0, r);
    if (r[0] < 0x80000004u) {
        printf("CPU: unknown\n");
        return;
    }
    char brand[49];
    for (uint32_t i = 0; i < 3; i++) {
        cpuid_ex(0x80000002u + i, 0, r);
        memcpy(brand + i * 16, r, 16);
    }
    brand[48] = '\0';
    const char *p = brand;
    while (*p == ' ') p++;
    printf("CPU: %s | AVX-512F+VL=%d MWAITX=%d WAITPKG=%d CX16=%d BMI2=%d\n",
           p, has_avx512f_vl(), has_mwaitx(), has_waitpkg(), has_cx16(), has_bmi2());
}

static inline uint64_t splitmix64(uint64_t *state) {
    uint64_t z = (*state += 0x9e3779b97f4a7c15ULL);
    z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9ULL;
    z = (z ^ (z >> 27)) * 0x94d049bb133111ebULL;
    return z ^ (z >> 31);
}

static inline int cmp_double(const void *a, const void *b) {
    double da = *(const double *)a;
    double db = *(const double *)b;
    return (da > db) - (da < db);
}

static inline double stats_report(const char *label, double *samples, int n, const char *unit) {
    qsort(samples, (size_t)n, sizeof(double), cmp_double);
    double med = (n & 1) ? samples[n / 2] : 0.5 * (samples[n / 2 - 1] + samples[n / 2]);
    int i10 = (int)((n - 1) * 0.10);
    int i90 = (int)((n - 1) * 0.90);
    int i99 = (int)((n - 1) * 0.99);
    printf("  %-40s %10.4f %s  [p10=%.4f p90=%.4f p99=%.4f max=%.4f]\n",
           label, med, unit, samples[i10], samples[i90], samples[i99], samples[n - 1]);
    return med;
}

typedef void *(*bench_thread_fn)(void *);

#if defined(_WIN32)
typedef struct {
    HANDLE handle;
    bench_thread_fn fn;
    void *arg;
} bench_thread_t;

static DWORD WINAPI bench_win_entry(LPVOID param) {
    bench_thread_t *t = (bench_thread_t *)param;
    t->fn(t->arg);
    return 0;
}

static inline int thread_start(bench_thread_t *t, bench_thread_fn fn, void *arg) {
    t->fn = fn;
    t->arg = arg;
    t->handle = CreateThread(NULL, 0, bench_win_entry, t, 0, NULL);
    return t->handle != NULL ? 0 : -1;
}

static inline void thread_join(bench_thread_t *t) {
    WaitForSingleObject(t->handle, INFINITE);
    CloseHandle(t->handle);
}
#else
typedef struct {
    pthread_t handle;
} bench_thread_t;

static inline int thread_start(bench_thread_t *t, bench_thread_fn fn, void *arg) {
    return pthread_create(&t->handle, NULL, fn, arg);
}

static inline void thread_join(bench_thread_t *t) {
    pthread_join(t->handle, NULL);
}
#endif

static inline double calibrate_tsc_ghz(void) {
    uint64_t t0 = now_ns();
    uint64_t c0 = rdtsc_u64();
    uint64_t target = t0 + 25000000ULL; // 25 ms
    while (now_ns() < target) {
        _mm_pause();
    }
    uint64_t c1 = rdtsc_u64();
    uint64_t t1 = now_ns();
    return (double)(c1 - c0) / (double)(t1 - t0);
}

#endif
