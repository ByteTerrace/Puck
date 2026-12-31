#pragma once
/* A digest of what the original has in its memory. */
#include <stdint.h>
typedef void Out;
extern Out *fopen(const char *, const char *);
extern int fprintf(Out *, const char *, ...), fflush(Out *);
extern char *getenv(const char *);
extern void *memcpy(void *, const void *, __SIZE_TYPE__);
__attribute__((weak)) Out *stock_shared;
static uint32_t stock_digest;
static void stock_byte(u8 b) { stock_digest = (stock_digest ^ b) * 16777619u; }
static void stock_fold(uint32_t w) { int i; for (i = 0; i < 4; i++) stock_byte(w >> (i * 8)); }
static void stock_bytes(const void *p, int n) { const u8 *b = p; while (n-- > 0) stock_byte(*b++); }
static void stock_float(f32 x) { uint32_t w; memcpy(&w, &x, 4); stock_fold(x != x ? 0x7FC00000u : w); }
static void stock_floats(const f32 *v, int n) { while (n-- > 0) stock_float(*v++); }
static void stock_name(const u8 *s, int n) { int i, on = 1; for (i = 0; i < n; i++) { if (on && s[i] == 0) on = 0; stock_byte(on ? s[i] : 0); } }
static Out *stock_out(void) {
    extern Out *stock_shared;
    if (getenv("RS_STOCK") == NULL) return NULL;
    if (stock_shared == NULL) stock_shared = fopen(getenv("RS_STOCK"), "w");
    return stock_shared;
}
