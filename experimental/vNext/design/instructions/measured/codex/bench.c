#define _GNU_SOURCE
#include "bench.h"
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
static double tick_ns;
static int pin(void) {
    DWORD_PTR allowed, system;
    CHECK(GetProcessAffinityMask(GetCurrentProcess(), &allowed, &system) && allowed);
    int cpu = 63 - __builtin_clzll(allowed);
    CHECK(SetThreadAffinityMask(GetCurrentThread(), (DWORD_PTR)1 << cpu));
    LARGE_INTEGER f;
    CHECK(QueryPerformanceFrequency(&f));
    tick_ns = 1e9 / f.QuadPart;
    return cpu;
}
static u64 now(void) {
    LARGE_INTEGER t;
    CHECK(QueryPerformanceCounter(&t));
    return t.QuadPart;
}
static u64 stamp(FILETIME t) { return (u64)t.dwHighDateTime << 32 | t.dwLowDateTime; }
static void load(u64 *idle, u64 *all) {
    FILETIME i,k,u;
    CHECK(GetSystemTimes(&i,&k,&u));
    *idle = stamp(i);
    *all = stamp(k) + stamp(u);
}
#else
#include <sched.h>
#include <time.h>
static const double tick_ns = 1;
static int pin(void) {
    cpu_set_t allowed;
    CHECK(!sched_getaffinity(0, sizeof allowed, &allowed));
    int cpu = CPU_SETSIZE - 1;
    while (cpu >= 0 && !CPU_ISSET(cpu, &allowed)) --cpu;
    CHECK(cpu >= 0);
    CPU_ZERO(&allowed);
    CPU_SET(cpu, &allowed);
    CHECK(!sched_setaffinity(0, sizeof allowed, &allowed));
    return cpu;
}
static u64 now(void) {
    struct timespec t;
    CHECK(!clock_gettime(CLOCK_MONOTONIC, &t));
    return (u64)t.tv_sec * 1000000000 + t.tv_nsec;
}
static void load(u64 *idle, u64 *all) {
    unsigned long long u,n,s,i,w,h,q,t;
    FILE *f = fopen("/proc/stat","r");
    CHECK(f && fscanf(f, "cpu %llu %llu %llu %llu %llu %llu %llu %llu", &u,&n,&s,&i,&w,&h,&q,&t)==8);
    fclose(f);
    *idle = i+w;
    *all = u+n+s+i+w+h+q+t;
}
#endif

static int cmp(const void *a, const void *b) {
    double x = *(const double *)a, y = *(const double *)b;
    return (x>y) - (x<y);
}

static double sample(unsigned reps, unsigned units, kernel run) {
    u64 start = now();
    for (unsigned i = 0; i < reps; i++) {
        run();
        __asm__ volatile("" ::: "memory"); // every output escapes, even for repeated inputs
    }
    return (now() - start) * tick_ns / reps / units;
}

void pair(const char *name, unsigned reps, unsigned units, kernel plain, kernel idea) {
    double a[31], b[31], r[31];
    for (int i = -4; i < 31; ++i) {
        double x = sample(reps, units, (i&1) ? idea : plain);
        double y = sample(reps, units, (i&1) ? plain : idea);
        if (i < 0) continue;
        a[i] = (i&1) ? y : x;
        b[i] = (i&1) ? x : y;
        r[i] = a[i] / b[i];
    }
    qsort(a,31,sizeof *a,cmp);
    qsort(b,31,sizeof *b,cmp);
    qsort(r,31,sizeof *r,cmp);
    printf("%-24s %8.3f [%7.3f,%7.3f] %8.3f [%7.3f,%7.3f] %6.2fx [%5.2f,%5.2f]\n",
           name,a[15],a[3],a[27],b[15],b[3],b[27],r[15],r[3],r[27]);
}

int main(void) {
    int cpu = pin();
    u64 i,a,j,b;
    load(&i,&a);
    u64 start = now();
    printf("CPU %d, %s, ns/unit: plain, candidate, paired speedup (median [p10,p90])\n", cpu, __VERSION__);
    pages();
    arithmetic();
    motion();
    frame();
    pool();
    delta();
    stream();
    load(&j,&b);
    printf("checks passed; %.3f s; system busy %.1f%%\n", (now()-start)*tick_ns/1e9,
           b == a ? 0.0 : 100.0 * (1.0 - (double)(j-i)/(b-a)));
    return 0;
}
