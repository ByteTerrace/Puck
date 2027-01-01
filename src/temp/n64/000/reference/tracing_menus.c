/* Writes what the menus show, picture by picture: the player's keys, what comes from elsewhere, each sheet and each thing, and what is kept. */
#include "types.h"
#include "rs_types.h"
#include "rs_globals.h"
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
extern uint32_t s_rand_seed; extern u8 g_FrontendActive; extern char g_SettingsBlock[], g_GameState[];
extern void things_words(int, int, const uint32_t *);
typedef struct { F5_PTR_CELL(void) next; F5_PTR_CELL(void) prev; u32 nodeFlags; F5_PTR_CELL(void) parent; F5_PTR_CELL(void) child; } Dummy;
static uint32_t names[8192];
static int wanted(void) { static int read; if (!read) read = getenv("RS_MENU") != NULL ? 2 : 1; return read == 2 && g_FrontendActive; }
/* What a picture shows: P is one of a sheet, and the letters A to L are those of a font. */
void menus_made(unsigned id, const char *name) {
    uint32_t c0 = (u8)name[0], c1 = (u8)name[1], w; if (id >= 8192) return;
    if (c0 == 'P' && name[2]) w = 'P' << 24 | (c1 - 'A') << 16 | (u32)atoi(name + 2); else if (c0 == 'G' && name[3] && name[4]) w = c0 << 24 | c1 << 16 | (u8)name[4] << 8; else w = c0 << 24 | c1 << 16 | (c0 && c1 ? (u8)name[2] : 0) << 8;
    names[id] = w;
}
static uint32_t w[1 << 20]; static int n;
static void put(uint32_t x) { if (n < 1 << 20) w[n++] = x; }
static void putf(f32 x) { uint32_t v; memcpy(&v, &x, 4); put(v); }
static void done(int kind) { things_words(kind, n, w); n = 0; }
extern f32 menus_dt;
void menus_end(void);
extern int menus_count;
void menus_frame(f32 dt, uint32_t keys) { if (!wanted()) return; menus_count++; menus_end(); n = 0; putf(dt); put(keys); put(s_rand_seed); done(40); }
void menus_answer(int what, uint32_t value, uint32_t more) { if (!wanted()) return; n = 0; put(what); put(value); put(more); done(41); }
static void sheet(FontLayer *l, int list) {
    int i, all = l->cols * l->rows; u16 *t = F5_PTR_GET(l->tiles, u16); s16 *p = F5_PTR_GET(l->positions, s16);
    put(list); put(l->cols | l->rows << 16); put(l->flags); putf(l->x); putf(l->y); putf(l->scaleX); putf(l->scaleY); put(l->rgba[0] | l->rgba[1] << 8 | l->rgba[2] << 16 | (u32)l->rgba[3] << 24); put(p != NULL);
    for (i = 0; i < all; i++) { put(t[i] < 8192 ? names[t[i]] : t[i]); if (p != NULL) put((u16)p[i * 2] | (u32)(u16)p[i * 2 + 1] << 16); }
}
static uint32_t sum_of(const uint32_t *p, int count, int skip, int pairs) { uint32_t s = 0; int i; for (i = 0; i < count; i++) if (i != skip) s = s * 31 + (p[i] == 0x80000000u ? 0 : p[i]); return s; }
static void node(ModelNode *m, int depth) {
    HalObject *o; int i, at, k = 0; put(depth); for (i = 0; i < 12; i++) putf(m->local[i]);
    at = n; put(0);
    for (o = F5_PTR_GET(m->objects, HalObject); o != NULL; o = F5_PTR_GET(o->next, HalObject)) {
        uint32_t s = 0, q = 0, c = 0; HalMesh *h; HalObject *from = F5_PTR_GET(o->source, HalObject); k++;
        if (from == NULL && (o->flags & 1) && F5_PTR_GET(o->verts, void) != NULL) {
            s = sum_of(F5_PTR_GET(o->verts, uint32_t), o->numVerts * 3, -1, 0);
            for (h = F5_PTR_GET(o->prims, HalMesh); h != NULL; h = F5_PTR_GET(h->next, HalMesh)) { u8 *p = F5_PTR_GET(h->polys, u8); u32 j; for (j = 0; j < h->numPolys; j++) { u32 f = ((u32 *)p)[0], y = ((u32 *)p)[1], at4 = (y >> 12 & 63) * 4, each = f & 2 ? (f & 8 ? 4 : 3) : 1; (void)at4; c++; q = q * 31 + sum_of((u32 *)p, (y >> 24 & 63), 2, 0); (void)each; p += (y >> 22) & 0xFC; } }
        }
        put(from != NULL); put(o->flags); put(o->numVerts); put(s); put(c); put(q);
    }
    w[at] = k;
}
static void light(void *v) { uint32_t *p = v; int i, k; for (i = 0; p != NULL && i < 8; i++, p = F5_PTR(uint32_t, p[0])) { put(((u8 *)p)[8]); for (k = 3; k < 14; k++) put(p[k]); } }
void menus_segment(void *v) {
    HalView *view = v; FontLayer *l; ModelNode *m; int i; if (!wanted()) return;
    n = 0; put(view->width | view->height << 16); putf(view->fovDeg); for (i = 0; i < 12; i++) putf(view->matrix[i]);
    for (l = F5_PTR_GET(view->backBitmaps, FontLayer); l != NULL; l = F5_PTR_GET(l->next, FontLayer)) sheet(l, 1);
    for (l = F5_PTR_GET(view->bitmaps, FontLayer); l != NULL; l = F5_PTR_GET(l->next, FontLayer)) sheet(l, 2);
    put(3);
    for (m = F5_PTR_GET(view->root, ModelNode), i = 0; m != NULL && i < 200; m = F5_PTR_GET(m->next, ModelNode), i++) node(m, 1);
    put(4); light(F5_PTR_GET(view->lights, void)); put(5);
    done(42);
}
void menus_end(void) { int i; if (!wanted()) return; n = 0; put(s_rand_seed); for (i = 0; i < 0xB0; i += 4) put(*(u32 *)(g_SettingsBlock + i)); for (i = 0; i < 0x28; i += 4) put(*(u32 *)((char *)&g_GameInfo + i)); for (i = 0; i < 0x28; i += 4) put(*(u32 *)(g_GameState + i)); done(43); }
void menus_state(int state, int sub) { if (!wanted()) return; n = 0; put(state); put(sub); done(44); }

/* Somebody who presses keys at random. */
static uint32_t dice; static int toss(int of) { dice = dice * 1103515245u + 12345u; return (dice >> 16) % of; }
void menus_press(uint16_t *btn, int8_t *sx, int8_t *sy, unsigned vi) {
    static unsigned until; static uint16_t keys; static int8_t x, y; static int lazy; int k;
    if (!dice || !wanted()) return;
    { /* RS_KEYS holds keys to press first, one after the other: urdl for the stick, abs, and . to wait. */
        static const char *k2; static unsigned at; static char c;
        if (k2 == NULL) { k2 = getenv("RS_KEYS"); if (k2 == NULL) k2 = ""; at = vi + 260; }
        if (*k2 || c) {
            *btn = 0; *sx = *sy = 0;
            if (vi >= at && !c) { c = *k2++; at = vi + (c == '.' ? 120 : 6); }
            if (c && vi >= at) { c = 0; at = vi + 34; }
            if (c == 'u') *sy = 80; else if (c == 'd') *sy = -80; else if (c == 'l') *sx = -80; else if (c == 'r') *sx = 80; else if (c == 'a') *btn = 0x8000; else if (c == 'b') *btn = 0x4000; else if (c == 's') *btn = 0x1000;
            until = vi; return;
        }
    }
    if (vi >= until) {
        keys = 0; x = y = 0; if (toss(60) == 0) lazy = toss(4) == 0 ? toss(400) : 0;
        if (toss(3) != 0) { until = vi + 4 + toss(lazy ? lazy + 20 : 30); }
        else {
            until = vi + 2 + (toss(6) == 0 ? toss(120) : toss(12)); k = toss(40);
            if (k < 4) y = -80; else if (k < 8) y = 80; else if (k < 11) keys = 0x400; else if (k < 13) keys = 0x800; else if (k < 16) x = 80; else if (k < 18) x = -80; else if (k < 20) keys = 0x100; else if (k < 22) keys = 0x200;
            else if (k < 32) keys = 0x8000; else if (k < 34) keys = 0x1000; else if (k < 36) keys = 0x4000; else if (k < 38) keys = 1 << toss(4); else if (k < 39) keys = 0x2000; else { until = vi + 200 + toss(900); }
        }
    }
    *btn = keys; *sx = x; *sy = y;
}
/* RS_MENU holds: which screen, what it is told, the level, the craft, the highest level, the marks of the player, those of the codes, how the last level ended, the dice, and how many pictures. */
extern void save_slot_write(void *, u8); extern u8 g_ProfileOwnerId;
int menus_run(void (*run)(void *, int32_t, int32_t)) {
    const char *e = getenv("RS_MENU"); int v[9] = {0}, i, k; unsigned marks = 0, codes = 0; u8 *g = (u8 *)&g_GameInfo; u8 *s = (u8 *)g_SettingsBlock; u8 *q = (u8 *)g_GameState;
    if (e == NULL) return 0;
    k = sscanf(e, "%d,%d,%d,%d,%d,%x,%x,%d,%d", &v[0], &v[1], &v[2], &v[3], &v[4], &marks, &codes, &v[5], &v[6]); if (k < 9) return 0;
    dice = v[6] * 2654435761u | 1; s_rand_seed = dice ^ 0x5A5A;
    g[0] = v[2]; g[1] = v[3]; g_GameInfo.cheatFlags |= marks; g_GameInfo.progressFlags[0] |= codes; g_GameInfo.flags &= ~0x10; if (toss(3) == 0) g_GameInfo.flags |= 0x10;
    if (toss(4) == 0) g[6] = toss(3); if (toss(3) == 0) g[5] = toss(4); g[0x24] = toss(3) ? 0 : 1 + toss(10);
    for (i = 0; i < 3; i++) {
        u8 *t = s + 0x14 + i * 20; memset(t, 0, 20); if (toss(4) == 0) { s[0x50] &= ~(1 << i); continue; }
        for (k = 0; k < 3; k++) t[k] = 'A' + toss(26); t[4] = toss(16); t[5] = toss(18); for (k = 0; k < 5; k++) t[6 + k] = toss(256) & toss(256); *(u32 *)(t + 12) = toss(2) ? 0 : toss(0x4000) << 9 & 0x1FE00; t[16] = 20 + i; s[0x50] |= 1 << i;
    }
    s[0x51] = toss(3);
    for (i = 0; i < 10; i++) { u8 *t = s + 0x52 + i * 8; if (toss(2)) { for (k = 0; k < 3; k++) t[k] = 'A' + toss(26); t[3] = toss(19); *(u16 *)(t + 4) = toss(8) | toss(6) << 5 | (9 - i) / 2 << 10; t[6] = 40 + i; } }
    for (i = 0; i < 19; i++) q[12 + i] = i < v[4] ? toss(4) : 0; q[0] = toss(4); q[1] = toss(16); q[0x1F] = v[4]; q[0x24] = 20 + toss(3); g[4] = s[0x51]; for (k = 0; k < 3; k++) g[7 + k] = 'A' + toss(26);
    { u32 *m = (u32 *)&g_MissionStats; m[0] = toss(1200); m[1] = toss(3000); m[2] = m[1] ? toss(m[1]) : 0; *(u16 *)(m + 3) = toss(80); ((u8 *)m)[14] = toss(4); ((u8 *)m)[15] = toss(2); } q[4] = v[5];
    g_FrontendActive = 1; n = 0; for (i = 0; i < 7; i++) put(v[i]); put(s_rand_seed); for (i = 0; i < 4; i++) put(((u32 *)&g_MissionStats)[i]); { extern u8 g_MusicUnused; } done(45); menus_end();
    run(g, v[0], v[1]); fflush(NULL); return 1;
}
f32 menus_dt;

/* The pictures that are unpacked while the menus go on. Another thread does that, so these notes have their own room. */
void menus_opened(int id, const char *name, int tw, int th, int ox, int oy) { uint32_t v[12] = {0}; if (!wanted()) return; v[0] = id; v[1] = tw | th << 16; v[2] = ox | oy << 16; strncpy((char *)(v + 3), name, 31); things_words(47, 11, v); }
static uint32_t hash(const u8 *p, int count) { uint32_t h = 2166136261u; int i; for (i = 0; p != NULL && i < count; i++) h = (h ^ p[i]) * 16777619u; return h; }
void menus_tile(int id, int at, const u8 *p, int count, const u8 *q, int less) { uint32_t v[4]; if (!wanted()) return; v[0] = id; v[1] = at; v[2] = hash(p, count);
    { const char *e = getenv("RS_TILES"); if (e != NULL) { FILE *f = fopen(e, "ab"); fwrite(v, 4, 2, f); fwrite(p, 1, count, f); fclose(f); } } v[3] = hash(q, less); things_words(46, 4, v); }
