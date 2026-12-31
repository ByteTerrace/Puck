/* Lasers, bombs and missiles from where they begin to where they end, with stand-ins for what is seen and heard of them. */
extern u16 Real_Fire(s32, u16, void *, Vec3f *, s32, f32, f32);
extern s32 Laser_Create(void *, u32, void *), bomb_actor_handler(void *, u32, void *), missile_actor_handler(void *, u32, void *);
u8 g_weapon_phase_idx, g_laser_snd_free_count, g_missile_snd_free_count, g_missile_snd_free_slots[4], g_LaserEmitters[4][0x44], g_missile_snd_emitters[4][0x44];
s8 g_laser_snd_free_slots[4];

F5_PTR_CELL(void) g_weapon_lights_pal;
MissionStats g_MissionStats;
s32 Player_GetCraftType(s32 n) { return g_Players[0].craft.craftType; }
void Speech_Stub(s32 a) { }
void actor_list_remove(u16 a, void *b) { }
F5_PTR_CELL(ModelDef) g_weapon_models[15];
F5_PTR_CELL(u16) g_weapon_info_table;
F5_PTR_CELL(void) k_weapon_model_names[15];
u16 g_weapon_bomb_texmat, g_ObjListShotsA = 6, g_ObjListShotsB[1] = { 6 }, g_ObjListSolid = 5;
u8 k_weapon_light_colors[16];
f32 k_bomb_small_lod_dists[4], k_bomb_large_lod_dists[4];
Vec3 g_WorldUp = { 0.0f, 1.0f, 0.0f }, g_listener_pos;
f32 k_missile_lod_dists[4];
Vec3f k_cluster_submissile_scale = { 1.0f, 1.0f, 1.0f };
static u16 harms[32], parts_of[7];
static ModelDef shot_def;
static u32 (*shot_does)(void *, u32, void *);
static GameObj shot_obj;
static struct { u16 to, harm; f32 at[3]; } hits[8];
static int hits_count, stops, bursts, lands, parts_count;
static Vec3f where;

static u16 Create(void *handler, void *with) {
    if (handler != Laser_Create && handler != bomb_actor_handler && handler != missile_actor_handler) return 0x7777;
    shot_does = handler;
    memset(&shot_obj, 0, sizeof shot_obj); shot_obj.id = 50; shot_obj.priority = 1;
    F5_PTR_SET(shot_obj.data, void, heap_alloc(0x200, 0));
    shot_does(&shot_obj, MSG_CREATE, with);
    return 50;
}
static u16 Number_Of(void *obj) { return 300 + ((GameObj *)obj - mark_objects); }
static s32 take_hit(u16 to, HitMsg *m) {
    hits[hits_count].to = to; hits[hits_count].harm = m->damage;
    if (F5_PTR_GET(m->pos, void) != NULL) memcpy(hits[hits_count].at, F5_PTR_GET(m->pos, void), 12); else memset(hits[hits_count].at, 0, 12);
    hits_count++;
    if (stops && m->sourceId != 0xFFFF) m->sourceId = 0xFFFF;
    return 0;
}
/* What a shot from the second weapon is told of its target. */
static struct { u16 kind, target; s32 interval; f32 active, most, turn; u8 mode, pad[3]; int count; } changed;
static s32 take_change(void *m) { if (takes_hits == 2) { memcpy(&changed, m, 24); changed.count = 1; return 0; } if (((u16 *)m)[0] == 0 && parts_count < 7) parts_of[parts_count++] = ((u16 *)m)[1]; return 0; }
void *Shot_Create2(ModelDef *def, ModelInst *inst) { F5_PTR_SET(inst->def, ModelDef, def); return inst; }
void *Shot_Create(void *name) { return Shot_Create2(&shot_def, heap_alloc(sizeof(ModelInst), 0)); }
void Shot_Destroy(void *inst) { }
s32 weapon_impact_fx_spawn(Vec3 *pos, Vec3 *vel, u16 id, s32 a) { lands = 1; memcpy(&where, pos, 12); return World_GetSurfaceType(pos->x, pos->z, NULL) == 1; }
void explosion_spawn(Vec3 *pos) { bursts = 1; memcpy(&where, pos, 12); }
void ground_shockwave_spawn(Vec3f *pos, f32 a) { bursts = 1; memcpy(&where, pos, 12); }
u16 ribbon_trail_spawn(u16 a, f32 b, s32 c, Vec3 *d, u8 *e, s32 f, s32 g) { return 0xFFFF; }
s32 sndAddEmitterEx(void *a, void *b, void *c, f32 d, f32 e, s32 f, s32 g, s32 h, s32 i, s32 j) { return 0; }

/* The beginnings of what the original keeps of each kind. */
typedef struct { u8 inst[sizeof(ModelInst) + 0x4C]; ObjFrame body; Vec3f size; f32 age, life; u16 owner, light, damage; u8 type, slot; Vec3f way; f32 speed, cone, rate; u16 list, node; u8 homing; } Laser;
typedef struct { u32 inst; ObjFrame body; Vec3f size; f32 age; u16 owner, light, damage; s16 type; u16 list, node; u8 homing, has_target, burnt, shuns; f32 burn, speed, accel, timer, interval, rate, most, delay; } Missile;
typedef struct { u8 sprites[3 * 0x30]; Vec3f pos, trail[2], vel; f32 scale, scales[2], age, radius; u16 owner, damage; u8 type, hit; } Bomb;
typedef struct { s16 kind; u16 target; f32 interval, active, most, turn; u8 mode; f32 value; } MissileChange;
typedef struct { s16 kind; u16 target; f32 a, b, turn, cone; u32 c; f32 value; u8 mode; } LaserChange;

static void shots(void) {
    static const u8 kinds[16] = { 0, 1, 2, 3, 4, 5, 6, 12, 8, 9, 10, 11, 13, 14, 10, 14 };
    ObjFrame on;
    Vec3f size;
    u32 kind = draw(), how;
    int type = kinds[kind & 15], tick, i, is_missile = type == 10 || type == 11 || type >= 13, is_bomb = type == 8 || type == 9;
    f32 speed, strength;
    u16 owner = kind & 0x30 ? kind & 0x10 ? 5 : 100 : 0xFFFF, aimed = 0xFFFF;
    memset(heap, 0, heap_used); heap_used = 0;
    takes_hits = 1; target_list = 4; creating = Create; aimed_at = &aimed; number_of = Number_Of; looked_up = is_over = is_dark = 0;
    g_CurrentLevelId = (kind & 0x3C0) == 0 ? 10 : 1; g_InFrontend = 0; g_Difficulty = 0;
    for (i = 0; i < 32; i++) harms[i] = kind >> 16;
    F5_PTR_SET(g_weapon_info_table, u16, harms);
    for (i = 0; i < 15; i++) { F5_PTR_SET(g_weapon_models[i], ModelDef, &shot_def); F5_PTR_SET(k_weapon_model_names[i], void, "x"); }
    memset(&shot_def, 0, sizeof shot_def); shot_def.radiusSq = size_within(1.0f);
    memset(&on, 0, sizeof on);
    on.pos.x = draw_within(32.0f); on.pos.z = draw_within(32.0f);
    on.pos.y = World_GetHeight(on.pos.x, on.pos.z, NULL, NULL) - size_within(4.0f);
    { f32 a[3]; draw_point(a, 256.0f); pose_set_euler(&on, a[0], a[1], a[2]); }
    draw_point(&on.vel.x, 4.0f); draw_point(&size.x, 4.0f); size.x = fabsf(size.x); size.y = fabsf(size.y); size.z = fabsf(size.z);
    speed = size_within(16.0f); strength = size_within(2.0f);
    g_weapon_phase_idx = (kind >> 10 & 3) % 3;
    set_list(5, 100, BODIES); id_lists[6][0] = id_lists[4][0] = 0xFFFF;
    {
        f32 near[3];
        for (i = 0; i < 3; i++) near[i] = (&on.pos.x)[i] + (&on.fwd.x)[i] * 2.0f;
        draw_bodies(near);
    }
    {
        f32 near[3];
        for (i = 0; i < 3; i++) near[i] = (&on.pos.x)[i] + (&on.fwd.x)[i] * 14.0f;
        draw_marks(near);
    }
    Real_Fire(type, owner, &on, &size, kind >> 12 & 1, speed, strength);
    how = draw();
    if (is_missile) {
        MissileChange c = { 0 };
        c.target = 300 + (how & 7) % MARKS; c.interval = how & 8 ? size_within(0.25f) : 0.0f; c.active = how & 0x30 ? size_within(2.0f) : 0.0f;
        c.most = how & 0x40 ? size_within(16.0f) : 0.0f; c.turn = size_within(16.0f); c.mode = how >> 7 & 1;
        if (how & 0x300) shot_does(&shot_obj, 10, &c);
    } else if (!is_bomb) {
        LaserChange c = { 0 };
        c.target = 300 + (how & 7) % MARKS; c.turn = size_within(8.0f); c.cone = how & 0x38 ? size_within(128.0f) : 0.0f;
        if (how & 0xC00) shot_does(&shot_obj, 10, &c);
        c.kind = 2; c.value = how & 0x1000 ? size_within(16.0f) : 0.0f; c.mode = (how >> 13 & 3) % 3;
        if (how & 0x18000) shot_does(&shot_obj, 10, &c);
    }
    if ((how & 0x60000) == 0) { LaserChange c = { 1 }; MissileChange b = { 1 }; b.value = c.value = size_within(8.0f); shot_does(&shot_obj, 10, is_missile ? (void *)&b : (void *)&c); }
    id_lists[4][0] = aimed; id_lists[4][1] = 0xFFFF;
    for (tick = 0; tick < 64; tick++) {
        u32 now = draw();
        f32 time = (now & 7) == 0 ? size_within(0.25f) : 0.033333335f;
        void *own = F5_PTR_GET(shot_obj.data, void);
        Laser *l = own; Missile *m = own; Bomb *b = own;
        stops = now >> 3 & 1; hits_count = bursts = lands = parts_count = fired_count = 0; did = 0;
        if ((now & 0x3F00) == 0) id_lists[4][0] = 0xFFFF;
        g_RenderFrameCount = tick + (kind >> 28);
        is_over = 0;
        shot_does(&shot_obj, MSG_UPDATE, &time);
        fold(is_over);
        if (is_over && is_bomb) { did &= 0x100; shot_does(&shot_obj, MSG_DESTROY, NULL); }
        fold(bursts); if (bursts || lands) fold_all(&where.x, 3);
        fold(hits_count); for (i = 0; i < hits_count; i++) { fold(hits[i].to); fold(hits[i].harm); fold_all(hits[i].at, 3); }
        fold(fired_count);
        for (i = 0; i < fired_count; i++) { fold_all(&fired[i].on.pos.x, 3); fold_all(&fired[i].on.fwd.x, 3); fold_all(&fired[i].on.up.x, 3); fold(parts_count ? parts_of[i] : 0xFFFF); }
        if (is_over) break;
        if (is_bomb) { fold_all(&b->pos.x, 9); fold_all(&b->vel.x, 3); fold(b->damage); }
        else if (is_missile) { fold_pose(&m->body); fold_all(&m->body.vel.x, 3); fold_all(&m->size.x, 4); fold(m->damage); fold(m->burnt | m->shuns << 1 | m->homing << 2); fold_float(m->speed); fold_float(m->accel); }
        else { fold_pose(&l->body); fold_all(&l->body.vel.x, 3); fold_all(&l->size.x, 4); fold(l->damage); fold(l->homing); fold((l->light != 0xFFFF)); }
    }
    takes_hits = 0; aimed_at = NULL;
}
