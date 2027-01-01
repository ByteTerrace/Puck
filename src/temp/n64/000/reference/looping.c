/* The game's own main loop, with stand-ins for the menus, the films and the flights that do something at random. Each of them writes what the
   loop knew when it called them, and what they made of it. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "sys/game_loop.c"
s32 g_display_cfg[16]; LevelEntry g_LevelParams[32]; GameState g_GameState; MissionState g_GameInfo; u16 g_PadStates[64]; u8 g_FirstAttempt;
s32 g_data_drive; u16 g_HudVariant; s16 g_OpkgType; s32 g_GameThreadId;
static u32 saved, seen26, tier; static FILE *out; static long left;
static u32 dice = 1;
static u32 rnd(u32 n) { dice ^= dice << 13; dice ^= dice >> 17; dice ^= dice << 5; return dice % n; }
static void put(u32 x) { fwrite(&x, 4, 1, out); }
static void state(void) {
    u32 m = 0; for (int i = 0; i < 16; i++) m |= (g_GameState.medals[i] & 3) << (2 * i);
    u32 v[] = { g_GameInfo.level, g_GameInfo.craft, g_GameInfo.cheatFlags, g_GameInfo.flags1, g_GameInfo.demoIndex, g_GameInfo.demoSet, g_GameInfo.flags2,
        g_GameState.lives, g_GameState.status, g_GameState.maxLevel, g_GameState.showIntro, g_GameState.inProgress, g_GameState.postRunMenu,
        g_GameState.forceEnding, saved, g_FirstAttempt == 0, seen26, m };
    for (int i = 0; i < 18; i++) put(v[i]);
}
static void begin(u32 kind, u32 a, u32 b) { if (left-- <= 0) { fclose(out); exit(0); } put(kind); put(a); put(b); state(); }
void Frontend_Run(void *v, s32 screen, s32 told) { MissionState *g = v;
    begin(1, screen, told);
    if (screen == 9) g_GameState.showIntro = 0;
    if (screen == 1 || screen == 2) {
        g_GameState.inProgress = 1; g->level = rnd(4) ? g_GameInfo.level % 16 : rnd(19); if (rnd(6) == 0) g->level = 15;
        g->craft = rnd(9); g_GameState.postRunMenu = rnd(2) ? 0 : g_GameState.postRunMenu;
        if (g_GameState.lives == 0 || g_GameState.lives > 3) g_GameState.lives = 3;
        u32 n = rnd(12);
        if (n == 0) g->flags1 |= 0x400;
        if (n == 1 || n == 2) { g->flags1 |= 0x20; static const u8 of[6] = {0, 5, 7, 10, 11, 17}; g->level = of[g->demoIndex]; }
        if (n == 3) g->flags2 |= 0x02000000;
        if (n == 4) g->flags2 |= 0x20;
        if (n == 5) g->flags1 |= 0x200;
        if (rnd(10) == 0) g_GameState.maxLevel = rnd(17);
    }
    if (screen == 3) { g_GameState.forceEnding = rnd(8) == 0; g_GameState.medals[rnd(19)] = rnd(4); if (rnd(20) == 0) for (int i = 0; i < 19; i++) g_GameState.medals[i] = 1 + rnd(3);
        g->cheatFlags |= 1u << (9 + rnd(14)); }
    state();
}
void FettMain_FruteLoop(s32 level, s32 type, s32 flag) {
    if (!(type < 2 ? level < 16 : level == 3 || level == 19)) return;
    begin(2, level, type | tier << 8); tier = 0;
    g_GameInfo.level = level;
    if ((g_GameInfo.flags1 & 0x420) && rnd(12) == 0) g_GameInfo.flags1 |= 0x800;
    state();
}
void level_run_main_loop(void) {
    saved = g_GameInfo.cheatFlags & 0x7FFE00;
    begin(3, g_GameInfo.level, 0);
    if (g_GameInfo.flags1 & 0x20) g_GameState.status = 4 + rnd(2);
    else { static const u8 of[8] = {0, 1, 1, 1, 1, 2, 2, 3}; g_GameState.status = of[rnd(8)]; g_GameInfo.cheatFlags |= rnd(2) << (9 + rnd(14)); }
    state();
}
void Cheat_StartMedalCutscene(void *mm, s32 flag) { u8 *m = mm;
    u8 b = 1, s = 1, g = 1; for (int i = 0; i < 16; i++) { if (m[i] < 3) g = 0; if (m[i] < 2) s = 0; if (!m[i]) b = 0; }
    tier = g ? 3 : s ? 2 : b ? 1 : 0; FettMain_FruteLoop(3, 2, 0);
}
void save_unlock_flag_set(s32 n) { if (n == 0x26) seen26 = 1; }
u8 save_unlock_flag_get(s32 n) { return 1; }
void Save_ResetLives(void) { g_GameState.lives = 3; }
void Cheat_RestoreSessionFlags(void) { u32 v = g_GameInfo.cheatFlags; g_GameInfo.cheatFlags = (v & 0x007FFE00 & saved) | (v & 0xFF8001FF); }
void Demo_NextIndex(void) {
    g_GameInfo.demoIndex = (g_GameInfo.demoIndex + 1) % 6;
    if (g_GameInfo.demoIndex == 5) { if (g_GameInfo.demoSet < 4) { g_GameInfo.demoSet++; g_GameInfo.demoIndex = 0; } else g_GameInfo.demoSet = 0; }
}
u8 Frontend_IsLowMemory(void) { return 0; }
void looping_none(void) {}
int main(int n, char **a) {
    static const u32 crafts[16];
    left = atol(a[1]); dice = atol(a[2]); out = fopen(a[3], "wb");
    FILE *t = fopen(a[4], "rb"); u8 b[128]; fread(b, 1, 128, t); for (int i = 0; i < 32; i++) g_LevelParams[i].craft = b[4 * i + 3];
    g_GameState.showIntro = 1; g_GameInfo.cheatFlags = 411; g_GameInfo.flags1 = 17;
    s32 id = 0; main_GameStateLoop(&id);
}
