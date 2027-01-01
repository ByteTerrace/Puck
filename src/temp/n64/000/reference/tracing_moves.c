/* Writes what goes into AiMove_Update and what comes out, for whoever moves by itself, and each path once. */
#include "types.h"
#include "rs_types.h"
#include "rs_enums.h"
#include "rs_globals.h"
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
extern uint32_t s_rand_seed;
extern u8 g_ScriptFlags[];
extern s32 g_GameCounters[];
extern F5_PTR_CELL(Camera) g_ViewCamera;
extern F5_PTR_CELL(LevelActors) g_TrigGrid;
extern struct { u8 list, ball; } g_AiProbeLists[];
extern u16 actor_list_iter_begin(u16, void *), List_Next(void *);
extern GameObj *Obj_Get(s32);
extern ObjFrame *Player_GetFrame(s32);
extern u16 Player_GetObjId(s32);
extern void *Actor_Find(const void *);
extern s32 Ai_GetChoice(void *, s32, void *);
extern s32 AiMove_StartFollow(AiRec *, const u8 *, f32, f32, s32);
extern void __real_AiMove_Update(AiRec *, f32);
extern void trace_model(ModelInst *, void (*)(uint32_t));
typedef struct { s32 type; f32 a, b; s32 names; } Branch;
typedef struct { f32 when; u16 pad, link; } Mark;
typedef struct { u8 head[0x10]; Vec3f pos; s32 count; F5_PTR_CELL(Vec3f) points; f32 length; s32 marks; F5_PTR_CELL(Mark) events; u8 pad[0x10];
    s32 end_counter, end_delta, end_flag, end_to, reversed; Branch ways[8]; s32 links, links_at; } Path;
typedef struct { LevelActor hdr; s32 need_flag, need_counter, need_count, counter, delta, flag, to; union { s32 i; f32 f; } u[5]; } Event;
typedef struct { s32 n; F5_PTR_CELL(Vec3f) at, end; Vec3f angles, up; F5_PTR_CELL(Path) def, next; f32 rate, part; s32 laps; f32 high; s32 event; f32 event_at, smooth, speed, from, goal, change, blend, blend_rate, most, told, swing, swing_rate, swing_time, bob_step, roll_step, bank,
    bob, bob_goal, bob_left, bob_part, bob_change, bob_from, roll, roll_goal, roll_left, roll_part, roll_change, roll_from; Vec3f last; f32 turn[4], turn_most; Vec3f spot; f32 lift, lift_roll, push_angle, push, push_part, push_rate, nose_rate, nose; u8 wait_flag, wait_to, wait_counter; s32 wait_count; f32 wait; } OnPath;
typedef struct { LevelActor hdr; Vec3f size; } Area;
typedef struct { Vec3f goal; f32 turn, rate, speed, left, turn_least, turn_varies, wait, wait_varies, whim; F5_PTR_CELL(Area) area; u8 turns, back; } Roam;
typedef struct { Vec3f prey, goal; f32 usual, most_turn, speed, turn, far, dodge_speed, chase_speed, slowness, behind, speed_goal, speed_left, speed_rate; struct { f32 yaw, pitch, range, clear; u8 grid[7][3]; } sense;
    Vec3f dodge; f32 dodge_time, dodge_pitch, dodge_yaw, dodge_clear, dodge_left; s16 same, other; s8 side, last; u8 dodges; ObjFrame idle; Vec3f at, centre, size; s16 kind; u16 pad, blocker; s16 returns; f32 straight, last_far, hold, close; } Chasing;

static uint32_t words[1 << 18]; static int used;
static void put(uint32_t w) { if (used < (1 << 18)) words[used++] = w; }
static void putf(f32 x) { uint32_t w; memcpy(&w, &x, 4); put(w); }
static void putv(const f32 *v, int n) { while (n-- > 0) putf(*v++); }
static FILE *out;
static void flush(void) { words[0] = used; fwrite(words, 4, used, out); fflush(out); }

/* Each path has its number from when it is first met. The ones that it leads to come right after it. */
static Path *known[256]; static int known_count;
static int number_of(Path *p) { int i; if (p == NULL) return 0xFFFF; for (i = 0; i < known_count; i++) if (known[i] == p) return i; if (known_count == 256) return 0xFFFF; known[known_count] = p; return known_count++; }
static void write_path(int n) {
    Path *p = known[n];
    int i, k;
    used = 1; put(100); put(n); put(p->count);
    putv(&F5_PTR_GET(p->points, Vec3f)->x, p->count * 3); putv((f32 *)(F5_PTR_GET(p->points, Vec3f) + p->count), p->count);
    putv(&p->pos.x, 3); putf(p->length); put(p->reversed); put(p->end_flag); put(p->end_to); put(p->end_counter); put(p->end_delta);
    for (i = 0; i < 8; i++) {
        Branch *b = &p->ways[i];
        u8 *names = (u8 *)p + b->names, name[256];
        int count = 0, at = 1;
        put(b->type); put((s32)b->a); put((s32)b->b); putf(b->a);
        if (b->type >= 2 && b->type <= 7 && b->type != 6) {
            while (names[at] && count < 8) { int j = 0; while (names[at] && names[at] != '|') name[j++] = names[at++]; name[j] = 0; if (names[at]) at++; words[used + 1 + count++] = number_of(Actor_Find(name)); }
            if (names[0] != count) fprintf(stderr, "[moves] a choice of %d has %d names\n", names[0], count);
        }
        put(count); used += count;
    }
    put(p->marks);
    for (i = 0; i < p->marks; i++) {
        Mark *m = &F5_PTR_GET(p->events, Mark)[i];
        u16 *links = (u16 *)((u8 *)p + p->links_at + 0xD4);
        Event *e = F5_PTR_IDX_LOAD(F5_PTR_GET(F5_PTR_GET(g_TrigGrid, LevelActors)->zones, F5Ptr32), links[m->link * 2 + 1], Event);
        putf(m->when); put(e->hdr.baseType); put(e->need_flag); put(e->need_counter); put(e->need_count); put(e->flag); put(e->to); put(e->counter); put(e->delta);
        for (k = 0; k < 5; k++) put(e->u[k].i);
    }
    flush();
}
static void path_state(OnPath *p) {
    put(number_of(F5_PTR_GET(p->def, Path))); putv(&p->angles.x, 6); putf(p->rate); putf(p->part); put(p->laps); putf(p->high); put(p->event); putf(p->event_at);
    putf(p->smooth); putf(p->speed); putf(p->from); putf(p->goal); putf(p->change); putf(p->blend); putf(p->blend_rate);
    putf(p->most); putf(p->swing); putf(p->swing_rate); putf(p->swing_time); putf(p->bank); putv(&p->bob, 12); putv(&p->last.x, 3); putv(p->turn, 5);
    putv(&p->spot.x, 3); putv(&p->lift, 8); putf(p->wait); put(p->wait_flag); put(p->wait_to); put(p->wait_counter); put(p->wait_count);
}
static void roam_state(Roam *r) {
    putv(&r->goal.x, 3); putv(&r->turn, 9); put(r->turns); put(r->back);
}
static void chase_state(Chasing *c) {
    int i;
    putv(&c->goal.x, 3); putf(c->usual); putf(c->most_turn); putf(c->speed); putf(c->turn); putf(c->dodge_speed); putf(c->chase_speed); putf(c->slowness); putf(c->behind); putf(c->speed_goal); putf(c->speed_left); putf(c->speed_rate);
    putf(c->sense.range); putf(c->sense.clear); for (i = 0; i < 7; i++) put(c->sense.grid[i][0] | c->sense.grid[i][1] << 8 | c->sense.grid[i][2] << 16);
    putf(c->dodge_clear); putf(c->dodge_left); put(c->other); put(c->side); put(c->last); put(c->dodges); put(c->returns); put(c->blocker); putf(c->straight); putf(c->last_far); putf(c->hold); putf(c->close);
}
static void state(AiRec *ai, int mode) {
    if (mode == 1) path_state((OnPath *)ai->moveRaw); else if (mode == 4) chase_state((Chasing *)ai->moveRaw); else roam_state((Roam *)ai->moveRaw);
}
static void census(void) {
    LevelActors *l = F5_PTR_GET(g_TrigGrid, LevelActors); int n[256] = {0}, i;
    for (i = 0; i < l->numActors; i++) { LevelActor *a = F5_PTR_IDX_LOAD(F5_PTR_GET(l->actors, F5Ptr32), i, LevelActor); n[a->baseType & 255]++; }
    fprintf(stderr, "[census] paths %d events %d:", l->numPaths, l->numEvents);
    for (i = 0; i < 256; i++) if (n[i]) fprintf(stderr, " %x=%d", i, n[i]);
    fprintf(stderr, "\n");
}
void __wrap_AiMove_Update(AiRec *ai, f32 dt) {
    static int count[5], written, counted; if (!counted && getenv("RS_TRACE")) { counted = 1; census(); }
    int mode = ai->moveMode, i;
    ObjFrame *me;
    if (getenv("RS_TRACE") == NULL || mode < 1 || mode > 4 || count[mode] >= (mode == 1 ? 12000 : 6000)) { __real_AiMove_Update(ai, dt); return; }
    /* With RS_CHASE whoever flies along a path goes after the player instead, since few levels have someone who does. */
    if (mode == 1 && getenv("RS_CHASE") && !(ai->moveFlags & 0x14)) {
        AiMove_StartFollow(ai, (const u8 *)"", ((OnPath *)ai->moveRaw)->speed, 45.0f + ai->myId % 4 * 30.0f, ai->myId % 11);
        ((Chasing *)ai->moveRaw)->blocker = 0xFFFF; ai->moveFlags &= ~0xC0; mode = 4;
    }
    if (out == NULL) { char path[512]; snprintf(path, sizeof path, "%s/moves.bin", getenv("RS_TRACE")); out = fopen(path, "wb"); }
    if (mode == 1) { number_of(F5_PTR_GET(((OnPath *)ai->moveRaw)->def, Path)); while (written < known_count) write_path(written++); }
    count[mode]++;
    me = Obj_Get(ai->myId) ? F5_PTR_GET(Obj_Get(ai->myId)->frame, ObjFrame) : NULL;
    used = 1; put(mode); putf(dt); put(s_rand_seed); put((u16)ai->moveFlags); put(ai->myId); putv(&me->pos.x, 12);
    state(ai, mode);
    if (mode == 1) { for (i = 0; i < 128; i++) put(g_ScriptFlags[i] | (u32)g_GameCounters[i] << 8); }
    else if (mode < 4) { Area *a = F5_PTR_GET(((Roam *)ai->moveRaw)->area, Area); putv(&a->hdr.pos.x, 3); if (mode == 2) { putf(a->hdr.euler.x); putf(0); putf(0); } else putv(&a->size.x, 3); }
    else {
        Chasing *c = (Chasing *)ai->moveRaw;
        ObjFrame *it = Player_GetFrame(0); Camera *eye = F5_PTR_GET(g_ViewCamera, Camera);
        int at, n = 0;
        put(c->kind); putv(&c->at.x, 9);
        put((Obj_Get(Player_GetObjId(0))->flags & 0x10) == 0); putv(&it->pos.x, 3); putv(&it->vel.x, 3); put(eye->slot >= 4 || (eye->flags & 0x10));
        at = used++;
        if (!(ai->moveFlags & 0x80)) for (i = 0; g_AiProbeLists[i].list != 0xFF; i++) {
            struct { u16 a; u8 rest[14]; } iter;
            u16 id = actor_list_iter_begin(g_ObjListIds[g_AiProbeLists[i].list], &iter);
            for (; id != 0xFFFF && id != ai->myId; id = List_Next(&iter)) {
                ModelInst *m = F5_PTR_GET(Obj_Get(id)->inst, ModelInst);
                if (m == NULL) continue;
                put(id); put(i); put(g_AiProbeLists[i].ball); trace_model(m, put); n++;
            }
        }
        words[at] = n;
    }
    __real_AiMove_Update(ai, dt);
    put(ai->moveMode); put(s_rand_seed); me = Obj_Get(ai->myId) ? F5_PTR_GET(Obj_Get(ai->myId)->frame, ObjFrame) : me; putv(&me->pos.x, 12);
    state(ai, mode);
    if (mode == 1) for (i = 0; i < 128; i++) put(g_ScriptFlags[i] | (u32)g_GameCounters[i] << 8);
    flush();
    i = count[1] + count[2] + count[3] + count[4];
    if (i % 1000 == 0) fprintf(stderr, "[moves] %d on paths, %d in balls, %d in boxes, %d after the player, %d paths\n", count[1], count[2], count[3], count[4], known_count);
}
