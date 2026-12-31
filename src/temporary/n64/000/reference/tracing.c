/* Writes what goes into Craft_Fly and what comes out, tick by tick, and the ground once. */
#include "types.h"
#include "rs_types.h"
#include "rs_globals.h"
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
extern uint32_t s_rand_seed;
extern u16 g_CollideClasses[]; extern F5_PTR_CELL(char) g_CollideLocators[];
extern f32 g_LevelMinX, g_LevelMaxX, g_LevelMinZ, g_LevelMaxZ, g_CraftMinY, g_CraftMaxY, g_GroundPitchBlend, g_GroundRollBlend;
extern u8 g_AutoPitchActive, g_RegenEnabled, g_PilotLineSaid[];
extern F5_PTR_CELL(Camera) g_ViewCamera;
extern s32 g_WaterSampleLevel;
extern WorldMap world_hmap;
extern u16 actor_list_iter_begin(u16, void *), List_Next(void *);
extern GameObj *Obj_Get(s32);
extern s32 hob_inst_get_hardpoint(void *, void *, s32, void *, s32, s32);
extern void __real_Craft_Fly(CraftVars *, f32);
typedef struct { u8 type, node; Vec3f low, high; } Shape;
static uint32_t words[1 << 18]; static int used;
static void put(uint32_t w) { if (used < (1 << 18)) words[used++] = w; }
static void putf(f32 x) { uint32_t w; memcpy(&w, &x, 4); put(w); }
static void puts_of(const f32 *v, int n) { while (n-- > 0) putf(*v++); }
static void state(CraftVars *c) {
    puts_of(&c->pos.x, 12); puts_of(&c->yaw, 6); puts_of(c->orient, 12);
    putf(c->speed); putf(c->targetSpeed); putf(c->turnScale); putf(c->yawGain); putf(c->health); putf(c->crashGrace);
    putf(c->rollImpulse); putf(c->rollImpulseDecay); putf(c->pitchImpulse); puts_of(&c->impulse.x, 3);
    put(c->statusFlags); putf(c->invulnTimer); putf(c->explodeTimer); putf(c->altitude);
    puts_of(&c->groundNormal[0].x, 6); put(c->groundNormalValid);
    putf(g_GroundPitchBlend); putf(g_GroundRollBlend); put(g_AutoPitchActive); put(g_RegenEnabled); put(c->scrapeActive);
    put(g_PilotLineSaid[3] + g_PilotLineSaid[4]);
}
static FILE *file_of(const char *name) {
    char path[512]; const char *dir = getenv("RS_TRACE");
    snprintf(path, sizeof path, "%s/%s", dir, name); return fopen(path, "wb");
}
static void ground(void) {
    FILE *f = file_of("ground.bin");
    int i, n = world_hmap.width * world_hmap.height, most = 0;
    u16 *cells = F5_PTR_GET(world_hmap.tileGrid, u16);
    u8 *tiles = F5_PTR_GET(world_hmap.tiles, u8);
    used = 0;
    putf(world_hmap.heightScale); puts_of(&world_hmap.origin.x, 3);
    putf(world_hmap.minX); putf(world_hmap.maxX); putf(world_hmap.minZ); putf(world_hmap.maxZ);
    put(world_hmap.width); put(world_hmap.height); put(g_WaterSampleLevel);
    for (i = 0; i < n; i++) if ((cells[i] & 0x1FFF) > most) most = cells[i] & 0x1FFF;
    put(most + 1);
    fwrite(words, 4, used, f); fwrite(cells, 2, n, f); fwrite(tiles, 30, most + 1, f); fclose(f);
    fprintf(stderr, "[trace] ground %d x %d, %d tiles\n", world_hmap.width, world_hmap.height, most + 1);
}
static void putf_to(void (*put)(uint32_t), f32 x) { uint32_t w; memcpy(&w, &x, 4); put(w); }
static void puts_to(void (*put)(uint32_t), const f32 *v, int n) { while (n-- > 0) putf_to(put, *v++); }
void trace_model(ModelInst *m, void (*put)(uint32_t)) {
    ModelDef *d; Shape *s; ModelNode *nodes; int k, parts, shapes = 0;
    d = F5_PTR_GET(m->def, ModelDef); s = F5_PTR_GET(d->shapes, Shape);
    nodes = (ModelNode *)((u8 *)m + 0x0C);
    parts = *F5_PTR_GET(d->skeleton, u16);
    puts_to(put, &d->center.x, 3); putf_to(put, d->radiusSq); put(m->flags);
    if (m->sphereSlot) { put(1); puts_to(put, (f32 *)(uintptr_t)(0x8012A820u + m->sphereSlot * 16u), 4); } else { put(0); for (k = 0; k < 4; k++) put(0); }
    put(parts);
    for (k = 0; k < parts; k++) { ModelNode *p = F5_PTR_GET(nodes[k].parent, ModelNode); put(k == 0 || p == NULL ? 0xFF : p - nodes); puts_to(put, nodes[k].local, 12); }
    if (s != NULL) while (s[shapes].node != 0xFF) shapes++;
    put(s != NULL); put(shapes);
    for (k = 0; k < shapes; k++) { put(s[k].type); put(s[k].node); puts_to(put, &s[k].low.x, 3); puts_to(put, &s[k].high.x, 3); }
}
static int bodies(CraftVars *c) {
    struct { u16 a; u8 rest[14]; } iter; struct { s16 a0, a2; s32 pad; } ask;
    int j, n = 0;
    for (j = 0; g_CollideClasses[j] != 0xFFFF; j++) {
        u16 id = actor_list_iter_begin(g_ObjListIds[g_CollideClasses[j]], &iter);
        for (; id != 0xFFFF; id = List_Next(&iter)) {
            GameObj *o; ModelInst *m;
            if (id == c->objId) continue;
            o = Obj_Get(id); m = F5_PTR_GET(o->inst, ModelInst);
            if (m == NULL) continue;
            ask.a2 = -1; actor_send_msg(id, 0xB, &ask);
            if (ask.a2 >= 0x1000) continue;
            trace_model(m, put);
            n++;
        }
    }
    return n;
}
void __wrap_Craft_Fly(CraftVars *c, f32 dt) {
    static FILE *out; static int count;
    int i, at; Camera *own;
    uint32_t bits;
    if (getenv("RS_TRACE") == NULL) { __real_Craft_Fly(c, dt); return; }
    if (out == NULL) { ground(); out = file_of("flight.bin"); }
    used = 1;
    own = F5_PTR_GET(g_Viewports[c->player].cam, Camera);
    memcpy(&bits, &dt, 4);
    put(bits); put(s_rand_seed); put(g_LoopMode);
    putf(g_CtrlAxes[c->player][0]); putf(g_CtrlAxes[c->player][1]);
    put((g_PadStates[c->player].buttons & g_CtrlBindings[c->player][16]) != 0); put((g_PadStates[c->player].buttons & g_CtrlBindings[c->player][3]) != 0);
    put(((GameInfo *)((u8 *)&g_GameInfo + c->player * 4))->cheatFlags); put(own->mode); put(F5_PTR_GET(g_ViewCamera, Camera)->mode); put(g_PlayerDying != 0 && (own->flags & 0x80));
    putf(g_LevelMinX); putf(g_LevelMaxX); putf(g_LevelMinZ); putf(g_LevelMaxZ); puts_of(&g_LevelCentre.x, 3); putf(g_CraftMinY); putf(g_CraftMaxY);
    put(g_CurrentLevelId); put(g_Difficulty);
    put(c->craftType); putf(c->maxHealth); putf(c->accelStep); putf(c->decelStep); putf(c->bankTurnGain); putf(c->hoverHeight);
    putf(c->rollGain); putf(c->pitchGain); putf(c->bankLimit); putf(c->pitchLimit); putf(c->deadzoneX); putf(c->deadzoneY);
    putf(c->pitchRecoverRate); putf(c->levelRate); putf(c->hitRollKick); putf(c->hitPitchKick); putf(c->pitchImpulseDecay);
    for (i = 0; i < 5; i++) { ObjFrame p; hob_inst_get_hardpoint(F5_PTR_GET(c->inst, void), F5_PTR_GET(g_CollideLocators[i], char), 0, &p, 0, 0); puts_of(&p.pos.x, 9); }
    state(c);
    at = used++; words[at] = bodies(c);
    __real_Craft_Fly(c, dt);
    state(c);
    words[0] = used;
    fwrite(words, 4, used, out); fflush(out);
    if (++count % 300 == 0) fprintf(stderr, "[trace] %d ticks, %d bodies, at %g %g %g\n", count, words[at], c->pos.x, c->pos.y, c->pos.z);
}
#include <math.h>
float __libm_qnan_f = NAN;
