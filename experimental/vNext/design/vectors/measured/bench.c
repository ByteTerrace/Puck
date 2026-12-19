// The six pieces: every form checked against the plain one, then timed in turns on one processor. build.sh builds it, for Windows and Linux.
#include "pieces.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <cpuid.h>
#include <immintrin.h>
#ifdef _WIN32
#include <windows.h>
static double now(void) { LARGE_INTEGER t, f; QueryPerformanceCounter(&t); QueryPerformanceFrequency(&f); return (double)t.QuadPart * 1e9 / (double)f.QuadPart; }
static int pin(void) {
    DWORD_PTR own, all;
    if (!GetProcessAffinityMask(GetCurrentProcess(), &own, &all) || !own) return -1;
    int c = 63;
    while (!(own >> c & 1)) c--;
    return SetThreadAffinityMask(GetCurrentThread(), (DWORD_PTR)1 << c) ? c : -1;
}
static uint8_t *walled(void) {
    SYSTEM_INFO s; DWORD was; GetSystemInfo(&s);
    uint8_t *p = VirtualAlloc(0, 2 * s.dwPageSize, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!p || !VirtualProtect(p + s.dwPageSize, s.dwPageSize, PAGE_NOACCESS, &was)) abort();
    return p + s.dwPageSize;
}
static uint64_t busy[2]; static void load_now(uint64_t v[2]) { FILETIME i, k, u; GetSystemTimes(&i, &k, &u); uint64_t a = (uint64_t)i.dwHighDateTime << 32 | i.dwLowDateTime, b = ((uint64_t)k.dwHighDateTime << 32 | k.dwLowDateTime) + ((uint64_t)u.dwHighDateTime << 32 | u.dwLowDateTime); v[0] = a; v[1] = b; }
#else
#include <sched.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>
static double now(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return (double)t.tv_sec * 1e9 + (double)t.tv_nsec; }
static int pin(void) {
    cpu_set_t s;
    if (sched_getaffinity(0, sizeof s, &s) || !CPU_COUNT(&s)) return -1;
    int c = CPU_SETSIZE - 1;
    while (!CPU_ISSET(c, &s)) c--;
    CPU_ZERO(&s); CPU_SET(c, &s);
    return sched_setaffinity(0, sizeof s, &s) ? -1 : c;
}
static uint8_t *walled(void) {
    long n = sysconf(_SC_PAGESIZE);
    uint8_t *p = mmap(0, (size_t)(2 * n), PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (p == MAP_FAILED || mprotect(p + n, (size_t)n, PROT_NONE)) abort();
    return p + n;
}
static uint64_t busy[2]; static void load_now(uint64_t v[2]) { FILE *f = fopen("/proc/stat", "r"); unsigned long long u, n, s, i, w; if (!f || fscanf(f, "cpu %llu %llu %llu %llu %llu", &u, &n, &s, &i, &w) != 5) { v[0] = v[1] = 0; return; } fclose(f); v[0] = i + w; v[1] = u + n + s + i + w; }
#endif
const uint8_t secret[192] = {
  0xb8, 0xfe, 0x6c, 0x39, 0x23, 0xa4, 0x4b, 0xbe, 0x7c, 0x01, 0x81, 0x2c, 0xf7, 0x21, 0xad, 0x1c, 0xde, 0xd4, 0x6d, 0xe9, 0x83, 0x90, 0x97, 0xdb, 0x72, 0x40, 0xa4, 0xa4, 0xb7, 0xb3, 0x67, 0x1f,
  0xcb, 0x79, 0xe6, 0x4e, 0xcc, 0xc0, 0xe5, 0x78, 0x82, 0x5a, 0xd0, 0x7d, 0xcc, 0xff, 0x72, 0x21, 0xb8, 0x08, 0x46, 0x74, 0xf7, 0x43, 0x24, 0x8e, 0xe0, 0x35, 0x90, 0xe6, 0x81, 0x3a, 0x26, 0x4c,
  0x3c, 0x28, 0x52, 0xbb, 0x91, 0xc3, 0x00, 0xcb, 0x88, 0xd0, 0x65, 0x8b, 0x1b, 0x53, 0x2e, 0xa3, 0x71, 0x64, 0x48, 0x97, 0xa2, 0x0d, 0xf9, 0x4e, 0x38, 0x19, 0xef, 0x46, 0xa9, 0xde, 0xac, 0xd8,
  0xa8, 0xfa, 0x76, 0x3f, 0xe3, 0x9c, 0x34, 0x3f, 0xf9, 0xdc, 0xbb, 0xc7, 0xc7, 0x0b, 0x4f, 0x1d, 0x8a, 0x51, 0xe0, 0x4b, 0xcd, 0xb4, 0x59, 0x31, 0xc8, 0x9f, 0x7e, 0xc9, 0xd9, 0x78, 0x73, 0x64,
  0xea, 0xc5, 0xac, 0x83, 0x34, 0xd3, 0xeb, 0xc3, 0xc5, 0x81, 0xa0, 0xff, 0xfa, 0x13, 0x63, 0xeb, 0x17, 0x0d, 0xdd, 0x51, 0xb7, 0xf0, 0xda, 0x49, 0xd3, 0x16, 0x55, 0x26, 0x29, 0xd4, 0x68, 0x9e,
  0x2b, 0x16, 0xbe, 0x58, 0x7d, 0x47, 0xa1, 0xfc, 0x8f, 0xf8, 0xb8, 0xd1, 0x7a, 0xd0, 0x31, 0xce, 0x45, 0xcb, 0x3a, 0x8f, 0x95, 0x16, 0x04, 0x28, 0xaf, 0xd7, 0xfb, 0xca, 0xbb, 0x4b, 0x40, 0x7e};
extern const Form form_plain, form_auto, form_by16, form_by32, form_v4;
static const Form *forms[5]; static int count;
static uint64_t seed = 88172645463325252ull;
static uint64_t rnd(void) { seed ^= seed << 13; seed ^= seed >> 7; seed ^= seed << 17; return seed; }
static _Noreturn void wrong(const char *what, const char *form) { printf("WRONG: %s by %s\n", what, form); exit(1); }

enum { LIST = 4096, TEXTS = 64, HASHES = 64 };
static uint8_t text[8192], hex[HASHES][64], was[WIDE * HIGH], page[4096 + 64], out8[WIDE * HIGH];
static size_t lengths[TEXTS];
static uint32_t list[LIST], kept[LIST + 8];
static _Alignas(64) int64_t body[4 * BODIES + 8], fresh[4 * BODIES];
static volatile uint64_t sink;
static int64_t extreme(void) { int64_t e[] = {INT64_MAX, -INT64_MAX, 0, 1, -1, 100ll << 16, -(100ll << 16), INT64_MAX - 655, 655 - INT64_MAX}; uint64_t r = rnd(); int64_t v = (int64_t)rnd() >> (rnd() % 60); return r % 3 ? (v == INT64_MIN ? 0 : v) : e[r / 3 % 9]; }

static void check(void) {
    uint8_t *end = walled();
    // A false return and a count of zero are observable through the destination too.
    uint8_t malformed[64], first[32], next[32];
    memset(malformed, '0', sizeof malformed);
    malformed[63] = 'G';
    uint32_t rejected[8] = {9,8,7,6,5,4,3,2};
    int errors = 0;
    for (int f = 0; f < count; f++) {
        size_t too_many = (size_t)UINT32_MAX + 1;
        if (forms[f]->line_end(end, too_many, 0) != SIZE_MAX ||
            forms[f]->below((uint32_t *)end, 0, (uint32_t *)end, too_many, 0) != SIZE_MAX)
            wrong("loop bound", forms[f]->name);
        uint8_t *result = f ? next : first;
        memset(result, 42, 32);
        if (forms[f]->unhex(result, malformed) || memcmp(result, first, 32)) {
            printf("invalid hex changed different bytes (%s)\n", forms[f]->name);
            errors++;
        }
        uint32_t tmp[8] = {0};
        if (forms[f]->below(tmp, 8, rejected, 8, 0) || tmp[0]) {
            printf("empty filter wrote %u (%s)\n", tmp[0], forms[f]->name);
            errors++;
        }
    }
    if (errors) exit(1);
    for (size_t n = 0; n <= 130; n++) for (size_t at = 0; at <= n; at++) {      // ends at a page nobody may read, so a byte past it stops the program
        memset(end - n, 'a', n); if (at < n) (end - n)[at] = 10;
        if (at + 3 < n) end[-1] = 10;
        for (int f = 0; f < count; f++) if (forms[f]->line_end(end - n, n, 10) != at || forms[f]->padded(end - n, n, 10) != at) wrong("line_end", forms[f]->name);
        memset(end - n, 'a', n);
        for (int f = 0; f < count; f++) if (forms[f]->line_end(end - n, n, 0) != n || forms[f]->padded(end - n, n, 0) != n) wrong("line_end of zeros", forms[f]->name);
    }
    for (int r = 0; r < 20000; r++) {
        uint8_t t[64], a[32], b[32]; for (int i = 0; i < 64; i++) t[i] = (uint8_t)"0123456789abcdef"[rnd() & 15];
        if (r & 1) { size_t at = rnd() % 64; t[at] = (uint8_t)rnd(); }
        int good = forms[0]->unhex(a, t);
        for (int f = 1; f < count; f++) if (forms[f]->unhex(b, t) != good || memcmp(a, b, 32)) wrong("unhex", forms[f]->name);
    }
    // Every mask and capacity, with the first forbidden store on a protected page.
    for (int mask = 0; mask < 256; mask++) for (size_t room = 0; room <= 8; room++) {
        uint32_t *to = (uint32_t *)end - room, expected[8];
        size_t k = 0;
        for (int i = 0; i < 8; i++) {
            list[i] = (uint32_t)i + (mask >> i & 1 ? 0 : 8);
            if (list[i] < 8) expected[k++] = list[i];
        }
        for (int f = 0; f < count; f++) {
            memset(to, 0xff, room * 4);
            if (forms[f]->below(to, room, list, 8, 8) != (k > room ? SIZE_MAX : k)) wrong("capacity", forms[f]->name);
            for (size_t i = 0; i < room; i++) if (to[i] != (i < k ? expected[i] : UINT32_MAX)) wrong("prefix", forms[f]->name);
        }
    }
    for (int r = 0; r < 4000; r++) {
        uint32_t limit = (uint32_t)(r % 5 ? rnd() : r % 2 ? 0 : UINT32_MAX); size_t n = rnd() % 300; static uint32_t a[400], b[400];
        for (size_t i = 0; i < n; i++) list[i] = (uint32_t)rnd();
        memset(a, 0xa5, sizeof a);
        size_t k = forms[0]->below(a, n, list, n, limit);
        for (int f = 0; f < count; f++) {
            memset(b, 0xa5, sizeof b);
            if (forms[f]->below(b, n, list, n, limit) != k || memcmp(a, b, sizeof a)) wrong("below", forms[f]->name);
            memset(b, 0, sizeof b);
            if (forms[f]->scratch(b, list, n, limit) != k || memcmp(a, b, 4 * k)) wrong("scratch", forms[f]->name);
        }
    }
    for (int r = 0; r < 100; r++) {
        static uint8_t a[WIDE * HIGH], b[WIDE * HIGH]; for (int i = 0; i < WIDE * HIGH; i++) was[i] = (rnd() >> 20 & 3) == 0;
        memset(a, 7, sizeof a); forms[0]->step(a, was);
        for (int f = 1; f < count; f++) { memset(b, 7, sizeof b); forms[f]->step(b, was); if (memcmp(a, b, sizeof a)) wrong("step", forms[f]->name); }
    }
    for (int r = 0; r < 4000; r++) for (int k = 0; k < 2; k++) {
        int64_t s[4 * BODIES], a[4 * BODIES], b[4 * BODIES]; for (int i = 0; i < 4 * BODIES; i++) s[i] = extreme();
        for (int f = 0; f < count; f++) {
            int64_t *d = f ? b : a; memcpy(d, s, sizeof s);
            for (int t = 0; t < 4; t++) (k ? forms[f]->drag : forms[f]->move)(d, d + BODIES, d + 2 * BODIES, d + 3 * BODIES);
            if (f && memcmp(a, b, sizeof a)) wrong(k ? "drag" : "move", forms[f]->name);
        }
    }
    uint64_t g = 2654435761u; for (int i = 0; i < 4096; i++) { page[i] = (uint8_t)(g >> 56); g *= 11400714785074694797ull; }
    for (int f = 0; f < count; f++) { uint64_t h[2]; forms[f]->page(page, h); if (h[1] != 0xb9cfaea2ca5626a4ull || h[0] != 0xe91206429d1f48f9ull) wrong("page, against spec/vectors/xxh3-128", forms[f]->name); }
}

static void move_fresh(const Form *f, int off, int drag) { int64_t *b = body + off; memcpy(b, fresh, sizeof fresh); for (int t = 0; t < 8; t++) (drag ? f->drag : f->move)(b, b + BODIES, b + 2 * BODIES, b + 3 * BODIES); sink = (uint64_t)b[5]; }
static void run(int piece, const Form *f) {
    uint64_t s = 0, h[2];
    switch (piece) {
        case 0: for (int i = 0; i < TEXTS; i++) s += f->line_end(text + 8 + i, 4096, 10); break;
        case 1: case 10: { size_t at = 0; for (int i = 0; i < TEXTS; i++) { s += (piece == 1 ? f->line_end : f->padded)(text + 4200 + at, lengths[i], 10); at += 17; } break; }
        case 2: for (int i = 0; i < HASHES; i++) s += (uint64_t)f->unhex(out8 + 32 * i, hex[i]); break;
        case 3: s = f->below(kept, LIST, list, LIST, 1u << 31); break;
        case 4: f->step(out8, was); s = out8[WIDE + 5]; break;
        case 5: move_fresh(f, 0, 0); break;
        case 6: move_fresh(f, 1, 0); break;
        case 7: move_fresh(f, 0, 1); break;
        case 9: s = f->scratch(kept, list, LIST, 1u << 31); break;
        case 8: for (int i = 0; i < 8; i++) { f->page(page, h); s += h[0]; } break;
    }
    sink = s;
}
// x86-64-v3 baseline. For v4 also require F, DQ, CD, BW, VL, VBMI and OS state.
__attribute__((target("xsave"))) static int has_v4(void) { unsigned a, b, c, d, want = 1u << 16 | 1u << 17 | 1u << 28 | 1u << 30 | 1u << 31; return __get_cpuid_count(7, 0, &a, &b, &c, &d) && (b & want) == want && (c >> 1 & 1) && (_xgetbv(0) & 0xe6) == 0xe6; }
static int by_value(const void *a, const void *b) { double x = *(const double *)a, y = *(const double *)b; return (x > y) - (x < y); }
int main(void) {
    int cpu = pin();
    if (cpu < 0) { puts("cannot pin thread"); return 1; }
    forms[count++] = &form_plain; forms[count++] = &form_auto; forms[count++] = &form_by16; forms[count++] = &form_by32;
    if (has_v4()) forms[count++] = &form_v4;
    check();
    for (int i = 0; i < 8192; i++) text[i] = (uint8_t)('a' + rnd() % 26);
    text[8 + 200 + 64] = 10;                                     // 201 to 264 bytes on
    for (int i = 0; i < TEXTS; i++) lengths[i] = 1 + rnd() % 60; // a whole text, with no line's end in it
    for (int i = 0; i < HASHES; i++) for (int k = 0; k < 64; k++) hex[i][k] = (uint8_t)"0123456789abcdef"[rnd() & 15];
    for (int i = 0; i < LIST; i++) list[i] = (uint32_t)rnd();
    for (int i = 0; i < WIDE * HIGH; i++) was[i] = (rnd() >> 20 & 3) == 0;
    for (int i = 0; i < 2 * BODIES; i++) { fresh[i] = (int64_t)(rnd() % (200 << 16)) - (100 << 16); fresh[i + 2 * BODIES] = (int64_t)(rnd() % (2 << 16)) - (1 << 16); }
    static const char *names[] = {"a line's end, 201-264 on", "a text of 1 to 60 bytes", "64 hex digits", "below a limit, a number", "cells, one of 32,768", "bodies, one of 256", "  the arrays 8 bytes off", "  and with drag", "XXH3 of a page", "(below, private scratch)", "(short text, padded tail)"};
    static const double units[] = {TEXTS, TEXTS, HASHES, LIST, 256 * 128, 8 * BODIES, 8 * BODIES, 8 * BODIES, 8, LIST, TEXTS};
    uint64_t after[2]; load_now(busy);
    printf("processor %d; nanoseconds, the median of 61 turns and its 10th to 90th percentile\n%-28s", cpu, "");
    for (int f = 0; f < count; f++) printf("%-26s", forms[f]->name);
    puts("");
    for (int p = 0; p < 11; p++) {
        static double t[5][61]; int rounds = 1;
        for (;; rounds *= 2) { double a = now(); for (int r = 0; r < rounds; r++) run(p, forms[count > 3 ? 3 : 0]); if (now() - a > 20000) break; }
        for (int n = -6; n < 61; n++) for (int k = 0; k < count; k++) {
            int f = (k + n + 6) % count; run(p, forms[f]);
            double a = now(); for (int r = 0; r < rounds; r++) run(p, forms[f]); double b = now();
            if (n >= 0) t[f][n] = (b - a) / rounds / units[p];
        }
        printf("%-28s", names[p]);
        for (int f = 0; f < count; f++) { char s[40]; qsort(t[f], 61, sizeof(double), by_value); snprintf(s, sizeof s, "%.3g (%.3g to %.3g)", t[f][30], t[f][6], t[f][54]); printf("%-26s", s); }
        puts("");
    }
    load_now(after);
    double idle = (double)(after[0] - busy[0]), all = (double)(after[1] - busy[1]);
    printf("every answer agreed; the machine was %.0f%% busy with this and all else\n", all > 0 ? 100 * (1 - idle / all) : 0);
    return 0;
}
