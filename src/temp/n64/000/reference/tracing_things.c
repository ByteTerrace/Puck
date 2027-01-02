/* Writes what stands and moves in a level, tick by tick: who is there after each part of a tick, and where. */
#include "types.h"
#include "rs_types.h"
#include "rs_globals.h"
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
extern uint32_t s_rand_seed;
extern F5_PTR_CELL(Camera) g_ViewCamera;
extern f32 g_MissionTime;
extern u16 g_LoopFlags; extern s32 g_LoopEvents; extern u8 g_GameState[], g_SecondaryAmmo; extern s32 g_GameProgressFlags; extern s32 ai_get_hp(void *);
typedef struct { F5_PTR_CELL(GameObj) obj; u16 next, prev; } Node;
extern F5_PTR_CELL(Node) nodes_pool;
extern char World_Handler[];
extern char sky_weather_actor_handler[];
extern char Xwing_Handler[];
extern char Ywing_Handler[];
extern char Awing_Handler[];
extern char Vwing_Handler[];
extern char Speeder_Handler[];
extern char Falcon_Handler[];
extern char Interceptor_Handler[];
extern char T16_Handler[];
extern char Naboo_Handler[];
extern char PlayerAtst_Handler[];
extern char EngineSound_Handler[];
extern char Glow_Handler[];
extern char Cockpit_Handler[];
extern char hud_craft_actor_handler[];
extern char ovl0_SoundBox_Handler_ref[];
extern char DLight_Handler[];
extern char actor_particle_emitter_handler[];
extern char actor_ribbon_trail_handler[];
extern char Laser_Create[];
extern char missile_actor_handler[];
extern char bomb_actor_handler[];
extern char explosion_sprite_actor_handler[];
extern char ion_spark_actor_handler[];
extern char smoke_puff_actor_handler[];
extern char actor_debris_chunk_handler[];
extern char SfxObj_DetachHandler[];
extern char actor_shockwave_handler[];
extern char actor_water_spray_handler[];
extern char Sfx_EmberHandler[];
extern char actor_spark_arc_handler[];
extern char actor_glow_pulse_handler[];
extern char actor_craft_wake_handler[];
extern char actor_static_decal_handler[];
extern char actor_scorch_decal_handler[];
extern char Attach_Handler[];
extern char Destroyable_Handler[];
extern char ovl0_NonDestructible_Handler_ref[];
extern char NonDestructible_Handler[];
extern char ovl0_Turret_Handler_ref[];
extern char ovl0_TieFighter_Handler_ref[];
extern char ovl0_AttackCraft_Handler_ref[];
extern char ovl0_Atat_Handler_ref[];
extern char ovl0_Atst_Handler_ref[];
extern char ovl0_Atpt_Handler_ref[];
extern char ovl0_ProbeDroid_Handler_ref[];
extern char ovl0_Trooper_Handler_ref[];
extern char ovl0_Wingman_Handler_ref[];
extern char ovl0_TankDroid_Handler_ref[];
extern char ovl0_Vehicle_Handler_ref[];
extern char ovl0_ObjGen_Handler_ref[];
extern char Shield_Handler[];
extern char Shield_FxHandler[];
extern char Devastator_DebrisHandler[];
extern char Devastator_TurretHandler[];
extern char Devastator_ShieldGenActorHandler[];
extern char Devastator_VortexHandler[];
extern char ovl0_Powerup_Handler_ref[];
extern char ovl0_Train_Handler_ref[];
extern char ovl0_Shuttle_Handler_ref[];
extern char ovl0_Convoy_Handler_ref[];
extern char ovl0_RadarDish_Handler_ref[];
extern char PowerGen_Handler[];
extern char ovl0_Yacht_Handler_ref[];
extern char actor_comm_tower_handler[];
static const struct { char *who; int kind; } kinds[] = {
    { World_Handler, 1 },
    { sky_weather_actor_handler, 2 },
    { Xwing_Handler, 3 },
    { Ywing_Handler, 3 },
    { Awing_Handler, 3 },
    { Vwing_Handler, 3 },
    { Speeder_Handler, 3 },
    { Falcon_Handler, 3 },
    { Interceptor_Handler, 3 },
    { T16_Handler, 3 },
    { Naboo_Handler, 3 },
    { PlayerAtst_Handler, 3 },
    { EngineSound_Handler, 4 },
    { Glow_Handler, 5 },
    { Cockpit_Handler, 6 },
    { hud_craft_actor_handler, 7 },
    { ovl0_SoundBox_Handler_ref, 8 },
    { DLight_Handler, 9 },
    { actor_particle_emitter_handler, 10 },
    { actor_ribbon_trail_handler, 11 },
    { Laser_Create, 12 },
    { missile_actor_handler, 13 },
    { bomb_actor_handler, 14 },
    { explosion_sprite_actor_handler, 15 },
    { ion_spark_actor_handler, 16 },
    { smoke_puff_actor_handler, 17 },
    { actor_debris_chunk_handler, 18 },
    { SfxObj_DetachHandler, 19 },
    { actor_shockwave_handler, 20 },
    { actor_water_spray_handler, 21 },
    { Sfx_EmberHandler, 22 },
    { actor_spark_arc_handler, 23 },
    { actor_glow_pulse_handler, 24 },
    { actor_craft_wake_handler, 25 },
    { actor_static_decal_handler, 26 },
    { actor_scorch_decal_handler, 27 },
    { Attach_Handler, 28 },
    { Destroyable_Handler, 29 },
    { ovl0_NonDestructible_Handler_ref, 30 },
    { NonDestructible_Handler, 30 },
    { ovl0_Turret_Handler_ref, 31 },
    { ovl0_TieFighter_Handler_ref, 32 },
    { ovl0_AttackCraft_Handler_ref, 33 },
    { ovl0_Atat_Handler_ref, 50 },
    { ovl0_Atst_Handler_ref, 34 },
    { ovl0_Atpt_Handler_ref, 34 },
    { ovl0_ProbeDroid_Handler_ref, 35 },
    { ovl0_Trooper_Handler_ref, 36 },
    { ovl0_Wingman_Handler_ref, 37 },
    { ovl0_TankDroid_Handler_ref, 38 },
    { ovl0_Vehicle_Handler_ref, 39 },
    { ovl0_ObjGen_Handler_ref, 40 },
    { Shield_Handler, 41 },
    { Shield_FxHandler, 55 },
    { Devastator_DebrisHandler, 51 },
    { Devastator_TurretHandler, 52 },
    { Devastator_ShieldGenActorHandler, 53 },
    { Devastator_VortexHandler, 54 },
    { ovl0_Powerup_Handler_ref, 42 },
    { ovl0_Train_Handler_ref, 43 },
    { ovl0_Shuttle_Handler_ref, 44 },
    { ovl0_Convoy_Handler_ref, 45 },
    { ovl0_RadarDish_Handler_ref, 46 },
    { PowerGen_Handler, 47 },
    { ovl0_Yacht_Handler_ref, 48 },
    { actor_comm_tower_handler, 49 },
};
static uint32_t kind_of(uint32_t h) { unsigned i; for (i = 0; i < sizeof kinds / sizeof *kinds; i++) if ((uint32_t)(uintptr_t)kinds[i].who == h) return kinds[i].kind; return h; }
static uint32_t words[1 << 18]; static int used; static FILE *out; static int state, more, count;
static int on(void) {
    if (state == 0) {
        const char *p = getenv("RS_THINGS");
        state = p == NULL ? 2 : 1; more = getenv("RS_THINGS_MORE") != NULL;
        if (state == 1) out = fopen(p, "wb");
    }
    return state == 1;
}
static void put(uint32_t w) { if (used < (1 << 18)) words[used++] = w; }
static void putf(f32 x) { uint32_t w; memcpy(&w, &x, 4); put(w); }
/* With RS_FRAIL everybody breaks at the first hit, so that much is shot down. */
int things_frail(void) { static int read; if (!read) read = getenv("RS_FRAIL") != NULL ? 2 : 1; return read == 2; }
/* With RS_ALL everybody begins, whatever the mission says. */
int things_all(void) { static int read; if (!read) read = getenv("RS_ALL") != NULL ? 2 : 1; return read == 2; }
static void begin(int kind) { used = 1; put(kind); }
void things_sound(int kind, int n, const uint32_t *w);
static void end(void) { words[0] = used; fwrite(words, 4, used, out); }
static int asks;
static void things(void) {
    Node *n = F5_PTR_GET(nodes_pool, Node); int at = used++, all = 0, k; u16 i;
    for (i = n[0].next; i != 0xFFFF; i = n[i].next) {
        GameObj *o = F5_PTR_GET(n[i].obj, GameObj); f32 *f;
        if (o == NULL) continue;
        f = F5_PTR_GET(o->frame, f32);
        put(o->id | ((u8)o->priority << 16)); put(kind_of(o->handler)); put(o->flags | (f != NULL ? 0x10000 : 0) | (F5_PTR_GET(o->ai, AiRec) != NULL ? 0x20000 : 0));
        if (F5_PTR_GET(o->ai, AiRec) != NULL) put(ai_get_hp(F5_PTR_GET(o->ai, AiRec)));
        else if (kind_of(o->handler) == 29) { struct { u16 a; s16 type; s32 health; } h = { 0xFFFF, -1, 0 }; extern void actor_send_msg(u16, u32, void *); asks = 1; actor_send_msg(o->id, 0xB, &h); asks = 0; put(h.type != -1 ? h.health : 0); }
        else put(0);
        for (k = 0; k < 12; k++) putf(f != NULL ? f[k] : 0);
        all++;
    }
    words[at] = all;
}
/* With RS_STRIKE one of those of the kinds in RS_PREFER is hit every so many ticks, from nowhere and by all kinds of shots. The recording says whom and how, so that the port can do the same. */
extern u16 g_ObjListIds[]; void actor_send_msg(u16, u32, void *);
static int is_liked(int kind) { const char *e = getenv("RS_PREFER"); while (e != NULL && *e) { char *n; if (strtol(e, &n, 10) == kind) return 1; e = n; while (*e == ',') e++; } return 0; }
static void things_strike(void) {
    static int read, every, n; static uint32_t dice = 77; u16 ids[256], i; int count = 0, k, part; Node *p; GameObj *o; f32 *f; HitMsg h; WorldHit w;
    static const u8 types[8] = { 0, 0, 0, 0, 0xC, 0xA, 5, 7 };
    if (!read) { const char *e = getenv("RS_STRIKE"); read = 1; every = e != NULL ? atoi(e) : 0; e = getenv("RS_AIM"); if (e != NULL) dice = atoi(e) * 2654435761u | 1; }
    if (every == 0 || ++n < 60 || n % every || g_LoopMode != 0) return;
    p = F5_PTR_GET(nodes_pool, Node); if (p == NULL) return;
    for (i = p[g_ObjListIds[14]].next, k = 0; i != 0xFFFF && k < 300 && count < 256; i = p[i].next, k++) {
        o = F5_PTR_GET(p[i].obj, GameObj); if (o == NULL || ((o->flags & 0x10) && kind_of(o->handler) != 50) || F5_PTR_GET(o->frame, f32) == NULL || !is_liked(kind_of(o->handler))) continue;
        ids[count++] = o->id;
    }
    if (count == 0) return;
    dice = dice * 1103515245u + 12345u;
    if (getenv("RS_WAITS") != NULL && dice >> 30 == 0) {
        static uint32_t note[8]; f32 half = 0.4f; memset(note, 0, sizeof note); memcpy(note, &half, 4); ((u8 *)note)[0x18] = 1; i = ids[(dice >> 16) % count];
        begin(19); put(i); putf(half); end(); actor_send_msg(i, 9, note); return;
    }
    static int nth; nth++;
    if (getenv("RS_TRIP") != NULL && nth % 8 == 4 && nth < 30) {
        static uint32_t note[8]; i = ids[(dice >> 16) % count]; o = F5_PTR_GET(p[i].obj, GameObj);
        if (kind_of(o->handler) == 50) { memset(note, 0, sizeof note); *(u16 *)note = 0xFFFF; ((u8 *)note)[0x18] = 0xE; begin(21); put(i); end(); actor_send_msg(i, 9, note); return; }
    }
    if (getenv("RS_FAILS") != NULL && nth == 12) { extern void things_fail_shield(void *); for (k = 0; k < count; k++) { o = F5_PTR_GET(p[ids[k]].obj, GameObj); if (kind_of(o->handler) == 41 && F5_FPTR_GET(o->handler, char *) != (char *)Shield_FxHandler) { begin(22); put(ids[k]); end(); things_fail_shield(o); return; } } }
    dice = dice * 1103515245u + 12345u; i = ids[(dice >> 16) % count]; o = F5_PTR_GET(p[i].obj, GameObj); f = F5_PTR_GET(o->frame, f32);
    memset(&h, 0, sizeof h); memset(&w, 0, sizeof w);
    dice = dice * 1103515245u + 12345u; h.sourceId = h.shooterId = 0xFFFF; h.type = types[(dice >> 16) & 7]; h.damage = (dice >> 27 & 7) == 0 && (getenv("RS_TRIP") == NULL || nth > 30) ? (getenv("RS_DEADLY") ? 20000 : 4000) : 5 + ((dice >> 20) & 63);
    dice = dice * 1103515245u + 12345u; w.pos.x = f[0] + ((dice >> 16) & 15) / 64.0f; w.pos.y = f[1] - ((dice >> 20) & 15) / 64.0f; w.pos.z = f[2] + ((dice >> 24) & 15) / 64.0f;
    w.normal.x = dice >> 28 & 1 ? 0.6f : -0.6f; w.normal.y = -0.8f; w.normal.z = 0; w.impact = 0.25f;
    { static const char names[16][12] = { "", "body", "head", "neck", "cb_trns1", "cb_trns2", "cb_trns3", "cb_trns4", "cb_trns5", "cb_trns6", "cb_trns7", "cb_trns8", "f_01", "f_02", "f_03", "f_04" }; dice = dice * 1103515245u + 12345u; part = kind_of(o->handler) == 47 && dice >> 29 ? 4 + ((dice >> 16) & 7) : kind_of(o->handler) == 49 && dice >> 30 ? 12 + ((dice >> 16) & 3) : (dice >> 16) & 3; if (part) F5_PTR_SET(w.partName, const char, names[part]); }
    F5_PTR_SET(h.pos, void, &w);
    begin(17); put(i); put(h.type); put(h.damage); putf(w.pos.x); putf(w.pos.y); putf(w.pos.z); putf(w.normal.x); putf(w.normal.y); putf(w.normal.z); putf(w.impact); put(part); end();
    actor_send_msg(i, 5, &h);
}
/* RS_PLACE=<kind of a record>,<which> has the player begin beside one. */
extern int things_place_of(int, int, f32 *);
static void things_begin_near(void) {
    const char *e = getenv("RS_PLACE"); f32 at[3], *p = (f32 *)&g_Players[0].craft.pos; int kind, nth = 0;
    if (e == NULL || sscanf(e, "%d,%d", &kind, &nth) < 1 || !things_place_of(kind, nth, at)) return;
    p[0] = at[0] + 1; p[1] = at[1] - 3; p[2] = at[2] - 5;
    begin(18); putf(p[0]); putf(p[1]); putf(p[2]); end();
}
/* What the mission knows: its marks, counters and timers, what it waits for, and how the level goes on. */
typedef struct { uint32_t cb; union { f32 timer; u8 c[4]; } u; s32 least; u8 mode, off, active, pad; } Call;
extern Call g_DeferredCalls[48]; extern u8 g_ScriptFlags[128], g_ScriptBytes[6], g_LoopSubState, g_ScriptMissionByte; extern s32 g_GameCounters[128]; extern f32 g_LevelTimers[8], g_LoopTimer, g_ScriptValue;
int things_no_mission(void); extern s32 speech_is_idle(void);
static void things_mission(void) {
    int i; begin(23);
    for (i = 0; i < 128; i++) put(g_ScriptFlags[i]); for (i = 0; i < 128; i++) put(g_GameCounters[i]); for (i = 0; i < 8; i++) putf(g_LevelTimers[i]); putf(g_MissionTime);
    for (i = 0; i < 48; i++) { Call *c = &g_DeferredCalls[i]; if (c->active != 1) { put(0); put(0); put(0); } else if (c->mode == 1) { put(2); putf(c->u.timer); put(0); } else { put(1); put(c->u.c[0] | c->u.c[1] << 8 | c->u.c[2] << 16); put(c->least); } }
    put(g_LoopMode); put(g_LoopSubState); putf(g_LoopTimer); putf(g_ScriptValue); for (i = 0; i < 6; i++) put(g_ScriptBytes[i]);
    put(g_GameState[5]); put(g_GameState[6]); put(g_ScriptMissionByte); put(g_LoopEvents);
    { extern u8 stats_bytes[16] __asm__("g_MissionStats"); uint32_t w[4]; memcpy(w, stats_bytes, 16); put(w[1]); put(w[2]); put(w[3] & 0xFFFF); put(w[3] >> 24); put(g_PlayerCtrlFlags & 0x7FFE00); } end();
}
static int hushed;
/* RS_STORY="<seed> f 3 4 c 1 2": changes marks and counters of the mission at random, out of those that are named, and lets no film begin and the level not end, so that much of the mission comes about. */
static void things_story(void) {
    static int read, flags[256], counters[256], nf, nc; static uint32_t dice; const char *e; char *q; int what = 0, n, v;
    if (!read) { read = 1; e = getenv("RS_STORY"); if (e != NULL) { dice = strtoul(e, &q, 10) * 2654435761u | 1; for (e = q; *e; ) { if (*e == 'f' || *e == 'c') { what = *e++; continue; } if (*e == ' ') { e++; continue; } n = strtol(e, &q, 10); if (q == e) break; e = q; if (n < 1 || n > 128) continue; if (what == 'f') flags[nf++ & 255] = n; else counters[nc++ & 255] = n; } } }
    if (nf + nc == 0) return;
    { int off = getenv("RS_ENDS") != NULL ? 0 : getenv("RS_FILMS") != NULL ? 0xC : 0x4C; if (g_LoopEvents & off) { begin(24); put(0); put(g_LoopEvents & off); put(0); end(); g_LoopEvents &= ~off; } }
    if (g_LoopMode != 0 || count < 40) return;
    dice = dice * 1103515245u + 12345u; if ((dice >> 16) % 5) return;
    dice = dice * 1103515245u + 12345u; n = (dice >> 16) % (nf + nc); dice = dice * 1103515245u + 12345u; v = (dice >> 16) & 0x7FFF;
    if (n < nf) { v = v % 5 != 0; g_ScriptFlags[flags[n] - 1] = v; begin(24); put(1); put(flags[n]); put(v); end(); }
    else { n = counters[n - nf]; v = v % 3 ? g_GameCounters[n - 1] + 1 : v / 3 % 45; g_GameCounters[n - 1] = v; begin(24); put(2); put(n); put(v); end(); }
}
void things_begin(f32 dt) {
    int i;
    if (!on()) return;
    if (count == 0 && getenv("RS_UNHARMED") != NULL && g_GameState[0] >= 0) g_PlayerCtrlFlags |= 0x800000;
    if (count == 0 && getenv("RS_CAPTIONS") != NULL) { extern u32 g_GameInfoFlags; g_GameInfoFlags &= ~0x10u; }
    if (count++ == 0) { begin(10); put(g_CurrentLevelId); put(((u8 *)&g_GameInfo)[1]); put(g_Difficulty | things_frail() << 8 | things_all() << 9 | !things_no_mission() << 10 | 1 << 11 | !*((u8 *)&g_GameInfo + 0x23) << 12 | !(*(uint32_t *)((u8 *)&g_GameInfo + 0x10) & 1) << 13); things(); end();
        begin(15); for (i = 0; i < 18; i++) put(g_CtrlBindings[0][i]);
        put(*(uint32_t *)((u8 *)&g_GameInfo + 0xC)); put(g_PlayerCtrlFlags); put(g_SavedCheatFlags); put(g_GameProgressFlags); put(g_LoopFlags);
        for (i = 0; i < 8; i++) put(g_GameState[i]); end(); things_begin_near(); }
    things_story();
    begin(11); putf(dt); put(s_rand_seed); put(g_LoopMode); put(g_LoopFlags); put(g_PadStates[0].buttons);
    putf(g_CtrlAxes[0][0]); putf(g_CtrlAxes[0][1]); for (i = 0; i < 16; i++) putf(g_CtrlHeldTime[0][i]); putf(g_MissionTime); put(g_LoopEvents); put(speech_is_idle()); end();
    things_strike();
}
/* What blasts, smoke, rings, splashes, lights and the like keep for themselves: as many words as their structs have. */
static void things_effects(void) {
    static const uint8_t longs[28] = { [9] = 45, [15] = 21, [16] = 21, [17] = 21, [18] = 24, [20] = 21, [21] = 27, [22] = 27, [23] = 68, [24] = 26, [25] = 42 };
    Node *n = F5_PTR_GET(nodes_pool, Node); int k, at, all = 0; uint32_t kind; u16 i;
    begin(35); at = used++;
    for (i = n[0].next; i != 0xFFFF; i = n[i].next) {
        GameObj *o = F5_PTR_GET(n[i].obj, GameObj); uint32_t *v;
        if (o != NULL && (kind = kind_of(o->handler)) >= 26 && kind <= 27 && (v = F5_PTR_GET(o->data, uint32_t)) != NULL) {
            uint32_t *m = (uint32_t *)F5_PTR_LOAD(&v[3], void);
            if (m == NULL) continue;
            put(o->id | kind << 16); put(29); put(m[2]); put(m[3]); for (k = 0; k < 27; k++) put(m[94 + k]); all++; continue;
        }
        if (o == NULL || (kind = kind_of(o->handler)) >= 28 || longs[kind] == 0 || (v = F5_PTR_GET(o->data, uint32_t)) == NULL) continue;
        put(o->id | kind << 16); put(longs[kind]); for (k = 0; k < longs[kind]; k++) put(v[k]); all++;
    }
    words[at] = all; end();
}
/* How the parts of every model stand, as one number for each part. */
static void things_parts(void) {
    Node *n = F5_PTR_GET(nodes_pool, Node); int at, all = 0, j, k, count; uint32_t kind; u16 i;
    begin(36); at = used++;
    for (i = n[0].next; i != 0xFFFF; i = n[i].next) {
        GameObj *o = F5_PTR_GET(n[i].obj, GameObj); ModelInst *m; ModelDef *d; u16 *tree;
        if (o == NULL || ((kind = kind_of(o->handler)) != 3 && kind < 29) || kind > 55 || kind == 51 || (m = F5_PTR_GET(o->inst, ModelInst)) == NULL || (d = F5_PTR_GET(m->def, ModelDef)) == NULL) continue;
        if ((tree = F5_PTR_GET(d->skeleton, u16)) == NULL) continue;
        count = tree[0]; if (count > 64) continue;
        put(o->id | kind << 16); put(count); all++;
        for (j = 0; j < count; j++) {
            uint32_t w[12], h = 2166136261u; memcpy(w, (u8 *)m + 12 + 0x4C * j + 0x1C, 48);
            for (k = 0; k < 12; k++) h = (h ^ (w[k] == 0x80000000u ? 0 : w[k])) * 16777619u;
            put(h);
        }
    }
    words[at] = all; end();
}
/* On which ticks the camera looks for every model, whether it sees it, and how coarse it is drawn: the numbers of those that are looked for in either kind of tick come first. */
static void things_seen(void) {
    extern u16 g_hob_tagged_inst_count, g_hob_extra_inst_count;
    Node *n = F5_PTR_GET(nodes_pool, Node); int at, all = 0; uint32_t kind; u16 i;
    begin(49); put(g_hob_tagged_inst_count); put(g_hob_extra_inst_count); at = used++;
    for (i = n[0].next; i != 0xFFFF; i = n[i].next) {
        GameObj *o = F5_PTR_GET(n[i].obj, GameObj); ModelInst *m; ModelDef *d;
        if (o == NULL || ((kind = kind_of(o->handler)) != 3 && kind != 12 && kind != 13 && kind < 29) || kind > 55 || kind == 51) continue;
        m = kind == 12 ? F5_PTR_GET(o->data, ModelInst) : F5_PTR_GET(o->inst, ModelInst);
        if (m == NULL || (d = F5_PTR_GET(m->def, ModelDef)) == NULL) continue;
        put(o->id | kind << 16); put((((u16 *)m)[4] & 0x380) | ((u8 *)m)[10]); all++;
    }
    words[at] = all; end();
}
/* The light that goes over the domes of shields. */
static void things_domes(void) {
    extern int things_shine_of(void *, uint32_t *);
    Node *n = F5_PTR_GET(nodes_pool, Node); u16 i;
    begin(50);
    for (i = n[0].next; i != 0xFFFF; i = n[i].next) {
        GameObj *o = F5_PTR_GET(n[i].obj, GameObj); uint32_t kind; int c;
        if (o == NULL || ((kind = kind_of(o->handler)) != 41 && kind != 55)) continue;
        put(o->id | kind << 16); c = things_shine_of(F5_PTR_GET(o->data, void), words + used + 1); words[used] = c; used += 1 + c;
    }
    end();
}
/* Every grain of smoke, fire and water that flies, as its place in the pool and one number for where it is, where it goes and how long it lasts. */
static void things_grains(void) {
    extern int particles_told(uint32_t *); int n; begin(37); n = particles_told(words + used + 1); words[used] = n; used += 1 + n * 2; end();
}
/* Whether the motor of the pad runs, and for how long it goes on with that. */
int things_wanted(void) { return on(); }
static void things_shakes(void) {
    extern void things_motor(uint32_t *); uint32_t w[3]; things_motor(w); begin(48); put(w[0]); put(w[1]); put(w[2]); put(g_Players[0].craft.ffPrio); end();
}
/* Who has thrown the dice since the last part of a tick, and how they lay afterwards. */
static uint32_t throws[2048]; static int threw; static uint32_t lay;
void things_phase(int n) {
    int i;
    if (!on()) return;
    if (getenv("RS_TOW") != NULL && getenv("RS_FILMS") == NULL) { extern u8 g_CameraTracking; hushed = g_LoopEvents & 0xC0; g_LoopEvents &= ~0xC0; g_CameraTracking = 0; }
    if (getenv("RS_TRIP") != NULL) { hushed |= g_LoopEvents & 0x80; g_LoopEvents &= ~0x80; } /* nobody looks at the fall through the cable's camera */
    begin(16); for (i = 0; i < threw; i++) put(throws[i]); end(); threw = 0; lay = s_rand_seed;
    begin(12); put(n); put(s_rand_seed);
    for (i = 0; i < 12; i++) putf(F5_PTR_GET(g_ViewCamera, Camera) != NULL ? F5_PTR_GET(g_ViewCamera, Camera)->view.m[i] : 0);
    if (n == 1 || n == 3) things(); else put(0);
    { CraftVars *c = &g_Players[0].craft; putf(c->health); putf(c->speed); put(c->statusFlags); put(c->fireMode); put(c->gunIndex); put(g_SecondaryAmmo); putf(c->rollImpulseDecay); }
    { extern int particles_free(void); put(particles_free()); }
    end(); if (n == 1) { if (hushed) { begin(24); put(0); put(hushed); put(0); end(); hushed = 0; } things_mission(); things_effects(); things_parts(); things_seen(); things_domes(); things_grains(); things_shakes(); } fflush(out);
}
void things_message(void *obj, u32 msg, void *data, int is_over) {
    GameObj *o = obj; f32 *f = F5_PTR_GET(o->frame, f32); int i;
    if (!on() || asks) return;
    if (is_over && s_rand_seed != lay && threw < 2046) { throws[threw++] = o->id | msg << 16; throws[threw++] = s_rand_seed; lay = s_rand_seed; }
    if (!is_over && (msg == 1 || msg == 5 || msg == 6)) { begin(20); put(msg); put(o->id); put(kind_of(o->handler)); put(s_rand_seed); end(); }
    if (!more) return;
    begin(13); put(o->id); put(kind_of(o->handler)); put(msg | is_over << 16); put(s_rand_seed); put(o->flags);
    for (i = 0; i < 12; i++) putf(f != NULL ? f[i] : 0);
    for (i = 0; i < 4; i++) put(data != NULL ? ((uint32_t *)data)[i] : 0);
    end();
}
void things_gone(void *obj) { GameObj *o = obj; if (getenv("RS_LOG")) fprintf(stderr, "LOG %d gone %d kind %d\n", count, o->id, kind_of(o->handler)); if (!on()) return; begin(20); put(2); put(o->id); put(kind_of(o->handler)); put(s_rand_seed); end(); }
int things_keeps(int kind) {
    static int read, all; static unsigned char keeps[65536];
    if (!read) {
        const char *p = getenv("RS_KEEP"); read = 1; all = p == NULL;
        while (p != NULL && *p) { char *q; long k = strtol(p, &q, 0); if (q == p) break; keeps[k & 0xFFFF] = 1; p = *q ? q + 1 : q; }
    }
    return all || keeps[kind & 0xFFFF];
}
/* Who is there after a part of a tick of a film. */
void things_film_phase(int n) { if (!on()) return; begin(33); put(n); put(s_rand_seed); things(); { extern int particles_free(void); put(particles_free()); } end(); if (n == 1) { things_effects(); things_parts(); things_seen(); things_grains(); things_shakes(); } if (n == 3) fflush(out); }
/* Each sound that begins somewhere: what [sound_note] was told. */
void things_sound(int kind, int n, const uint32_t *w) {
    int i;
    if (!on()) return;
    begin(14); put(kind); for (i = 0; i < n; i++) put(w[i]); end();
}

/* A pilot that goes after whatever can be shot, so that much gets hit. RS_AIM holds a number: its low bits say which way the stick turns, the rest is where its own dice begin. */
f32 World_GetHeight(f32, f32, void *, void *);
/* A pilot of a snow speeder that ties the legs of AT-ATs together: it flies around the nearest one, and presses the key for the cable. how & 1: the other way around; how & 2: it lets go after a while; how & 4: it flies too wide. */
static int things_tow(Node *n, int how, unsigned vi, uint16_t *btn, int8_t *sx, int8_t *sy) {
    extern int things_tows(void); static unsigned since; static struct { char room[256]; } cache;
    f32 *p = (f32 *)&g_Players[0].craft.pos, *q = NULL, best = 1e9f, d[3], side[3], r[2], far, wide, a, b, f, len, low = 99; int i, k; GameObj *o;
    for (i = n[g_ObjListIds[14]].next, k = 0; i != 0xFFFF && k < 300; i = n[i].next, k++) {
        f32 *w; o = F5_PTR_GET(n[i].obj, GameObj); if (o == NULL || (o->flags & 0x10) || kind_of(o->handler) != 50 || (w = F5_PTR_GET(o->frame, f32)) == NULL) continue;
        far = (w[0] - p[0]) * (w[0] - p[0]) + (w[2] - p[2]) * (w[2] - p[2]); if (far < best) { best = far; q = w; }
    }
    if (q == NULL) return 0;
    r[0] = p[0] - q[0]; r[1] = p[2] - q[2]; far = __builtin_sqrtf(r[0] * r[0] + r[1] * r[1]) + 1e-4f; r[0] /= far; r[1] /= far;
    wide = (how & 4) && things_tows() && vi - since > 300 ? 6.0f : 1.7f; a = (wide - far) * 1.3f; a = a > 1.2f ? 1.2f : a < -4 ? -4 : a;
    d[0] = r[0] * a + (how & 1 ? r[1] : -r[1]); d[2] = r[1] * a + (how & 1 ? -r[0] : r[0]); d[1] = (q[1] - 0.7f - p[1]) * 0.9f;
    for (k = 0; k < 4; k++) { f32 h = World_GetHeight(p[0] + p[3] * k * 0.5f, p[2] + p[5] * k * 0.5f, &cache, NULL) - (p[1] + p[4] * k * 0.5f); if (h < low) low = h; }
    if (low < 0.35f) d[1] -= (0.35f - low) * 4;
    len = 1 / __builtin_sqrtf(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]); for (k = 0; k < 3; k++) d[k] *= len;
    side[0] = p[7] * p[5] - p[8] * p[4]; side[1] = p[8] * p[3] - p[6] * p[5]; side[2] = p[6] * p[4] - p[7] * p[3];
    a = d[0] * side[0] + d[1] * side[1] + d[2] * side[2]; b = d[0] * p[6] + d[1] * p[7] + d[2] * p[8]; f = d[0] * p[3] + d[1] * p[4] + d[2] * p[5];
    if (f < 0) a = a < 0 ? -1 : 1;
    { int sign = getenv("RS_AIM") != NULL ? atoi(getenv("RS_AIM")) : 0; a *= 220; b *= 220; if (sign & 1) a = -a; if (sign & 2) b = -b; }
    a = a > 80 ? 80 : a < -80 ? -80 : a; b = b > 80 ? 80 : b < -80 ? -80 : b;
    *sx = (int8_t)a; *sy = (int8_t)b; *btn = 0;
    if (!things_tows()) { since = vi; if (far < 2.4f && (vi / 12) % 2) *btn |= g_CtrlBindings[0][14]; if (far > 6) *btn |= g_CtrlBindings[0][12]; }
    else if ((how & 2) && vi - since > 700 && (vi / 12) % 2) *btn |= g_CtrlBindings[0][14];
    if (vi % 60 == 0) fprintf(stderr, "[tow] %d far %.2f high %.2f f %.2f a %.0f b %.0f tows %d\n", vi, far, q[1] - p[1], f, a, b, things_tows());
    return 1;
}
/* A player who stops the game now and then and goes through its menu. RS_PAUSE holds where its dice begin; with a 1 in front of five figures it also leaves the level. */
extern int things_menu_quits(void);
static int things_stop(uint16_t *btn, int8_t *sx, int8_t *sy, unsigned vi) {
    static int read, quits; static uint32_t dice; static unsigned until, next; static uint16_t keys; static int8_t x, y; int k;
    if (!read) { const char *e = getenv("RS_PAUSE"); read = e != NULL && *e ? 1 : 2; if (read == 1) { k = atoi(e); quits = k >= 100000; dice = k * 2654435761u | 1; next = 400 + (dice >> 20) % 300; } }
    if (read == 2 || vi < 330 || !g_MissionTime) return 0;
    if (g_LoopMode != 5) {
        if (vi >= next) { *btn |= 0x1000; if (vi > next + 6) { dice = dice * 1103515245u + 12345u; next = vi + 250 + (dice >> 16) % 500; } }
        until = 0; return 0;
    }
    if (vi >= until) {
        dice = dice * 1103515245u + 12345u; k = (dice >> 16) % 32; keys = 0; x = y = 0; until = vi + 3 + (dice >> 24) % 30;
        if (k < 5) y = -80; else if (k < 8) y = 80; else if (k < 11) keys = 0x400; else if (k < 13) keys = 0x800; else if (k < 15) x = 80; else if (k < 17) x = -80; else if (k < 19) keys = 0x100; else if (k < 21) keys = 0x200;
        else if (k < 27) keys = 0x8000; else if (k < 28) keys = 0x4000; else if (k < 29) keys = 0x1000; else until = vi + 20 + (dice >> 20) % (k == 31 ? 900 : 200);
    }
    *btn = keys; *sx = x; *sy = y; if (!quits && things_menu_quits()) { *btn &= ~0x9000; }
    return 1;
}
void things_aim(uint16_t *btn, int8_t *sx, int8_t *sy, unsigned vi) {
    static int read, sign; static uint32_t dice; static unsigned until; static u16 at = 0xFFFF; static int rests, second; static double sum; static int n_sum, climbs; static u16 kept = 0xFFFF; static int passes; static int liked = -1;
    CraftVars *c = &g_Players[0].craft; f32 *p = (f32 *)&c->pos, d[3], side[3], len, a, b, f; Node *n; f32 *q = NULL; u16 i; int k;
    if (things_stop(btn, sx, sy, vi)) return;
    if (!read) { const char *e = getenv("RS_AIM"); read = e != NULL && *e ? 1 : 2; if (read == 1) { sign = atoi(e); dice = sign * 2654435761u | 1; } e = getenv("RS_PREFER"); if (e != NULL && *e) liked = atoi(e); }
    if (read == 2 || vi < 330 || !g_MissionTime) return;
    n = F5_PTR_GET(nodes_pool, Node); if (n == NULL) return;
    { static int tows; extern int things_tows(void); if (!tows) tows = getenv("RS_TOW") != NULL ? atoi(getenv("RS_TOW")) + 1 : -1;
      if (tows > 0 && things_tow(n, tows - 1, vi, btn, sx, sy)) return; }
    if (vi >= until) {
        f32 best = 1e9f; dice = dice * 1103515245u + 12345u; until = vi + 200 + (dice >> 16) % 500; rests = (dice >> 8) % 6 == 0; second = (dice >> 12) % 3 == 0; at = 0xFFFF;
        if (kept != 0xFFFF && ++passes < 5) { GameObj *o = F5_PTR_GET(n[kept].obj, GameObj); if (o != NULL && o->id == kept && !(o->flags & 0x10)) { at = kept; until = vi + 900; } } else passes = 0;
        kept = 0xFFFF; if (at == 0xFFFF)
        for (i = n[g_ObjListIds[14]].next, k = 0; i != 0xFFFF && k < 300; i = n[i].next, k++) {
            GameObj *o = F5_PTR_GET(n[i].obj, GameObj); f32 *w, far; if (o == NULL || (o->flags & 0x10)) continue;
            w = F5_PTR_GET(o->frame, f32); if (w == NULL || w == p) continue;
            far = (w[0] - p[0]) * (w[0] - p[0]) + (w[2] - p[2]) * (w[2] - p[2]); dice = dice * 1103515245u + 12345u;
            far *= 1 + ((dice >> 16) & 255) / 64.0f; if (((o->flags & 0xFF) >> 6) != 2) far *= 4; if (liked >= 0 && kind_of(o->handler) == (uint32_t)liked) far *= 0.002f; if (far < 30 && liked < 0) far += 400;
            if (far < best) { best = far; at = o->id; }
        }
    }
    if (climbs && at == 0xFFFF) { *sx = 0; *sy = p[4] > -0.3f ? -50 : 0; *btn &= ~0xA000; return; }
    climbs = 0; if (rests || at == 0xFFFF) return;
    { GameObj *o = F5_PTR_GET(n[at].obj, GameObj); if (o == NULL || o->id != at || (q = F5_PTR_GET(o->frame, f32)) == NULL) { until = 0; return; } }
    for (k = 0; k < 3; k++) d[k] = q[k] - p[k]; d[1] -= 0.25f;
    len = d[0] * d[0] + d[1] * d[1] + d[2] * d[2]; if (len < 5.0f) { kept = at; until = vi + 70; at = 0xFFFF; climbs = 1; return; }
    len = 1 / __builtin_sqrtf(len); for (k = 0; k < 3; k++) d[k] *= len;
    { static struct { char room[256]; } cache; f32 low = 99; for (k = 0; k < 4; k++) { f32 h = World_GetHeight(p[0] + p[3] * k * 1.5f, p[2] + p[5] * k * 1.5f, &cache, NULL) - (p[1] + p[4] * k * 1.5f); if (h < low) low = h; }
      if (low < 0.6f) { d[1] -= (0.6f - low) * 2; if (low < 0.2f) d[1] -= 1; f = d[0] * d[0] + d[1] * d[1] + d[2] * d[2]; f = 1 / __builtin_sqrtf(f); for (k = 0; k < 3; k++) d[k] *= f; } }
    side[0] = p[7] * p[5] - p[8] * p[4]; side[1] = p[8] * p[3] - p[6] * p[5]; side[2] = p[6] * p[4] - p[7] * p[3];
    a = d[0] * side[0] + d[1] * side[1] + d[2] * side[2]; b = d[0] * p[6] + d[1] * p[7] + d[2] * p[8]; f = d[0] * p[3] + d[1] * p[4] + d[2] * p[5];
    if (f < 0) a = a < 0 ? -1 : 1;
    a *= 180; b *= 180; if (sign & 1) a = -a; if (sign & 2) b = -b;
    a = a > 80 ? 80 : a < -80 ? -80 : a; b = b > 80 ? 80 : b < -80 ? -80 : b;
    *sx = (int8_t)a; *sy = (int8_t)b; *btn &= ~0xA000; 
    if (f > 0.96f) { if ((vi / 7) % 3) *btn |= 0x8000; if (second && (vi / 40) % 2) *btn |= 0x4000; }
    sum += f; if (++n_sum % 20 == 0) fprintf(stderr, "[aim] %.3f at %d f %.2f a %.0f b %.0f far %.1f\n", sum / n_sum, at, f, a, b, 1 / len);
}

/* With RS_PLAIN the missions of the levels stay silent, so that only what stands in a level counts. */
int things_no_mission(void) { static int read; if (!read) read = getenv("RS_PLAIN") != NULL ? 2 : 1; return read == 2; }
int things_tick(void) { return count; }
int things_dials_wanted(void) { static int read; if (!read) read = getenv("RS_DIALS") != NULL ? 2 : 1; return read == 2 && on(); }
void things_words(int kind, int n, const uint32_t *w) { int i; if (!on()) return; begin(kind); for (i = 0; i < n; i++) put(w[i]); end(); }
/* With RS_LOG the file says who is made and who goes. */
void things_made(void *obj) { static int read; if (!read) read = getenv("RS_LOG") != NULL ? 2 : 1; if (read == 2) { GameObj *o = obj; fprintf(stderr, "LOG %d made %d kind %d\n", count, o->id, kind_of(o->handler)); } }

/* With RS_PICTURES="/some/folder/name:20,40" the program with the picture (PC_PORT_RT64_OFFLINE) keeps what the screen shows of these ticks. */
extern void _exit(int); extern int pc_gfx_capture_png(const char *, unsigned); extern void present_barrier_and_frame_record_drain(void); extern void dc0_lock_round(void);
static void things_picture_of(int count) {
    static const char *wanted; static int read; const char *p; char name[512]; int i;
    if (!read) { read = 1; wanted = getenv("RS_PICTURES"); } if (wanted == NULL || (p = strrchr(wanted, ':')) == NULL) return;
    snprintf(name, sizeof name, "%.*s", (int)(p - wanted), wanted);
    while (p != NULL && *p) { if (atoi(p + 1) == count) break; p = strchr(p + 1, ','); }
    if (p == NULL || !*p) return;
    for (i = 0; i < 3; i++) { present_barrier_and_frame_record_drain(); dc0_lock_round(); }
    { extern int things_vi(char *, int); char w[300]; things_vi(w, sizeof w); fprintf(stderr, "[picture] VI %s\n", w); }
    fprintf(stderr, "[picture] %d: %d\n", count, pc_gfx_capture_png(name, count));
    if (strchr(p + 1, ',') == NULL) { fflush(NULL); _exit(0); } /* that was the last one */
}
/* With RS_STEADY each tick lasts a thirtieth of a second, whatever the picture has taken. */
void things_picture(void) { things_picture_of(count); }
void things_shown(void) { static int shown; things_picture_of(++shown); } /* The pictures of a film or of a menu, counted from 1. */
int menus_count; void things_menu_shown(void) { things_picture_of(menus_count); }
f32 things_time(f32 dt) { static int read; if (!read) read = getenv("RS_STEADY") != NULL ? 2 : 1; return read == 2 ? 1 / 30.0f : dt; }

/* Without the Expansion Pak some effects are left out when memory is short. With RS_ROOMY it never is, and the log says how often it would have been. */
int things_room(int what, int has) {
    static int asked[4], short_of[4], roomy = -1; if (roomy < 0) roomy = getenv("RS_ROOMY") != NULL;
    asked[what]++; if (!has) short_of[what]++;
    if (asked[what] % 20 == 0 || (!has && short_of[what] < 4)) fprintf(stderr, "[room] %d: short %d of %d\n", what, short_of[what], asked[what]);
    return has || roomy;
}

/* RS_HIDE=<kind>: nobody of that kind is drawn, for a test. */
int things_hides(void *obj, u32 msg) { static int hide = -2; if (hide == -2) hide = getenv("RS_HIDE") ? atoi(getenv("RS_HIDE")) : -1; return hide >= 0 && msg == 4 && kind_of(((GameObj *)obj)->handler) == hide; }
