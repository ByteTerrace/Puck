/* Whom the others go after, and their guns. */
typedef struct { f32 least, range, player_least, player_range, timer; F5_PTR_CELL(char) name; s8 mode1, mode2; u16 id, group, node; u8 active, enabled, idle, lock; } AiTarget;
typedef struct { f32 period, pause, variance, timer, delay, scale; F5_FPTR_CELL(void *) callback; s16 shots, shot; f32 range; s16 range100, speed100; u8 burst; s8 blocked, cone; u8 armed; } AiGun;
s32 g_AiPlayerPickChance[4], g_AiPlayerFirstChance[4];
struct { u8 list, ball; } g_AiProbeLists[5] = { { 0xFF, 0 } };
f32 g_AiWobblePitch, g_AiWobbleRoll;
extern s32 ai_acquire_target(AiRec *, s32, s32, f32), ai_has_valid_target(AiRec *), ai_is_target_in_cone(AiRec *), ai_check_line_of_fire(AiRec *, void *, void *, f32 *);
extern void ai_target_cone_init(AiRec *, f32, f32, f32, f32), ai_set_weapon_slot(AiRec *, f32, f32, f32, f32, void *, s32, f32, f32, f32), ai_update_weapon(AiRec *, f32, f32, s32);
extern void ai_set_weapon_sub_delay(AiRec *, f32, s32), ai_apply_aim_spread(AiRec *, ObjFrame *, u8), ai_turn_toward_lead_target(AiRec *, ObjFrame *, f32, f32);
#define OTHERS 8
static struct { GameObj obj; ObjFrame on; AiRec ai; ModelInst inst; ModelDef def; } others[OTHERS + 1];
static u16 other_lists[20][OTHERS + 2];
static LevelActor told_actor;
static u16 target_node;
static int fires, sub_shots;
static f32 sub_delay;
GameObj *Aiming_Obj(s32 id) { return id >= 100 && id < 103 ? &body_objects[id - 100] : id >= 200 && id < 200 + OTHERS ? &others[id - 200].obj : &others[OTHERS].obj; }
void *Aiming_Frame(s32 id) { return F5_PTR_GET(Aiming_Obj(id)->frame, void); }
void *Aiming_Find(char *name) { return &told_actor; }
u16 Aiming_Next(void *at) { u16 *n = at; return other_lists[n[0]][n[1]++]; }
u16 Aiming_Begin(u16 list, void *at) { u16 none[2], *n = at ? at : none; n[0] = list; n[1] = 0; return Aiming_Next(n); }
u16 Aiming_Add(u16 list, void *obj) { other_lists[19][0] = ((GameObj *)obj)->id; return ((GameObj *)obj)->id; }
void Aiming_Remove(u16 n, void *obj) { other_lists[19][0] = 0xFFFF; }
static s32 Aiming_Fire(void *obj, s8 part) { fires = part + 1; if (part < sub_shots) ai_set_weapon_sub_delay(&others[OTHERS].ai, sub_delay, 0); return 0; }

static void aims(void) {
    static const u16 lists[9] = { 0, 1, 5, 6, 7, 8, 9, 12, 13 };
    AiRec *ai = &others[OTHERS].ai;
    AiTarget *t = (AiTarget *)ai->targetRaw;
    AiGun *g = (AiGun *)ai->gunsRaw;
    ObjFrame *me = &others[OTHERS].on;
    u32 kind = draw();
    int i, k, tick, first, second;
    g_AiWobblePitch = g_AiWobbleRoll = 0.0f;
    memset(others, 0, sizeof others); g_Difficulty = 0; memset(&told_actor, 0, sizeof told_actor);
    for (i = 0; i < 40; i++) g_ObjListIds[i] = i;
    g_ObjListSolid = 18; for (i = 0; i < 3; i++) other_lists[18][i] = 100 + i; other_lists[18][3] = 0xFFFF; other_lists[19][0] = other_lists[19][1] = 0xFFFF;
    g_AiPlayerPickChance[0] = kind & 127; g_AiPlayerFirstChance[0] = kind >> 7 & 127;
    others[OTHERS].obj.id = 5; F5_PTR_SET(others[OTHERS].obj.frame, void, me); F5_PTR_SET(others[OTHERS].obj.ai, void, ai);
    ai->mode = kind >> 14 & 1 ? 1 : 2; ai->myId = kind & 0x8000 ? 100 : 5; if (ai->myId == 100) F5_PTR_SET(body_objects[0].frame, void, me);
    others[OTHERS].obj.id = ai->myId;
    me->pos.x = draw_within(32.0f); me->pos.z = draw_within(32.0f); me->pos.y = World_GetHeight(me->pos.x, me->pos.z, NULL, NULL) - size_within(4.0f);
    { f32 a[3]; draw_point(a, 256.0f); a[1] *= 0.0625f; pose_set_euler(me, a[0], a[1], a[2]); }
    Rand_Seed(draw() | 1);
    { f32 a = size_within(128.0f), b = size_within(64.0f), c = size_within(128.0f), e = size_within(64.0f); ai_target_cone_init(ai, a, b, c, e); }
    t->mode1 = kind >> 16 & 7 ? 6 : (kind >> 19 & 15) % 11; t->mode2 = kind >> 23 & 7 ? 6 : (kind >> 26 & 15) % 11; t->id = 0xFFFF; t->group = 19; t->node = 0xFFFF; t->active = 0; F5_PTR_SET(t->name, char, NULL);
    { f32 a = size_within(4.0f), b = size_within(4.0f), c = size_within(8.0f), e = size_within(1.0f), f = size_within(16.0f), h = size_within(64.0f), j = size_within(64.0f);
      ai_set_weapon_slot(ai, a, kind >> 30 ? b : 0.0f, c, kind & 0x100 ? e : 0.0f, Aiming_Fire, 0, f, h, j); }
    { static f32 near[3]; memcpy(near, &me->pos, 12); draw_bodies(near); }
    for (tick = 0; tick < 24; tick++) {
        u32 how = draw();
        f32 time = (how & 7) == 0 ? size_within(1.0f) : 0.25f, free;
        ObjFrame aim;
        s32 is;
        if (tick == 0 || (how & 0x38) == 0) {
            for (k = 0; k < 9; k++) other_lists[lists[k]][0] = 0xFFFF;
            for (i = 0; i < OTHERS; i++) {
                u32 what = draw();
                f32 mid[3];
                static f32 zero[3];
                others[i].obj.id = 200 + i; others[i].obj.flags = ((what & 15) == 0 ? 0x10 : 0) | (what >> 4 & 3) << 6; F5_PTR_SET(others[i].obj.frame, void, &others[i].on);
                others[i].ai.mode = what >> 6 & 3; F5_PTR_SET(others[i].obj.ai, void, what & 0x100 ? &others[i].ai : NULL);
                draw_point(&others[i].on.pos.x, 8.0f); draw_point(&others[i].on.vel.x, 8.0f); draw_point(mid, 1.0f);
                for (k = 0; k < 3; k++) { (&others[i].on.pos.x)[k] += (&me->pos.x)[k]; mid[k] += (&others[i].on.pos.x)[k]; }
                Mtx_FromPosEuler(others[i].inst.local, mid, zero); F5_PTR_SET(others[i].inst.def, ModelDef, &others[i].def);
                F5_PTR_SET(others[i].obj.inst, void, what & 0x200 ? &others[i].inst : NULL);
                for (k = 0; k < 9; k++) if (k == 1 ? i == 3 : what >> (10 + k) & 1) { u16 *l = other_lists[lists[k]]; int n = 0; while (l[n] != 0xFFFF) n++; l[n] = 200 + i; l[n + 1] = 0xFFFF; }
            }
            for (i = 0; i < 3; i++) { body_objects[i].flags = (draw() & 3) << 6; F5_PTR_SET(body_objects[i].ai, void, NULL); }
        }
        first = (how >> 6 & 15) % 11; second = (how >> 10 & 15) % 11;
        told_actor.objId = 200 + (how >> 14 & 7); F5_PTR_SET(t->name, char, (how & 0x60000) == 0 ? "x" : NULL);
        is_aiming_player = 203;
        ai_acquire_target(ai, first, second, time);
        fold(t->id); fold_float(t->timer); fold(t->idle | t->lock << 1);
        is = ai_has_valid_target(ai); fold(is); fold(t->id); fold(ai_is_target_in_cone(ai));
        fires = 0; sub_shots = how >> 20 & 3; sub_delay = size_within(0.5f);
        ai_update_weapon(ai, time, 0.0f, 0);
        fold(fires); fold_float(g->timer); fold_float(g->delay); fold(g->shot); fold(g->armed); fold(g->burst);
        aim = *me; ai_apply_aim_spread(ai, &aim, how >> 22 & 1); fold_all(&aim.fwd.x, 3); fold_all(&aim.up.x, 3);
        if (is) { f32 speed = size_within(16.0f), most = size_within(64.0f); ai_turn_toward_lead_target(ai, &aim, how & 0x800000 ? speed : 0.0f, most); fold_all(&aim.fwd.x, 3); fold_all(&aim.up.x, 3); }
        is = ai_check_line_of_fire(ai, &aim, NULL, &free); fold(is); fold(g->blocked); fold_float(g->range);
    }
    is_aiming_player = 5;
    for (i = 0; i < 40; i++) g_ObjListIds[i] = i;
    g_ObjListIds[31] = 2; g_ObjListIds[5] = 3; g_ObjListIds[6] = g_ObjListIds[7] = 6; g_ObjListSolid = 5;
}
