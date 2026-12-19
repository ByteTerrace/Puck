// Standalone x86-64-v3 experiments. See ../../codex.md for the workload and commands.
#pragma once
#include <immintrin.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

typedef uint64_t u64;
typedef uint32_t u32;
typedef __m256i V;
#define NOINLINE __attribute__((noinline))
#define CHECK(c) do { if (!(c)) { fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #c); exit(1); } } while (0)

static inline V load32(const void *p) { return _mm256_loadu_si256((const V *)p); }
static inline void store32(void *p, V v) { _mm256_storeu_si256((V *)p, v); }

// Fixed seed and order. This is test data only.
static inline u64 draw(void) {
    static u64 x = 0x3fd72e230945ac67ULL;
    x ^= x << 13;
    x ^= x >> 7;
    x ^= x << 17;
    return x;
}

typedef void (*kernel)(void);
void pair(const char *name, unsigned reps, unsigned units, kernel plain, kernel idea);
void pages(void);
void arithmetic(void);
void motion(void);
void frame(void);
void pool(void);
void delta(void);
void stream(void);
