/* How a craft flies: craft_common.c and craft_collide.c, with stand-ins for what they set off elsewhere. */
typedef struct { u16 duration, steps; F5_PTR_CELL(u16) on, off; } PadShake;
PlayerEntry g_Players[1];
PlayerView g_Viewports[1];
PadState g_PadStates[1];
f32 g_CtrlAxes[1][2];
u16 g_CtrlBindings[1][18], g_CtrlKeyLatch_ovl0[1], g_ObjListIds[40] = { 0, 1, 2, 3, 4, 3, 6, 6, [31] = 2 }, g_CollideClasses[3] = { 0, 1, 0xFFFF }, g_ObjListWingmen = 7;
F5_PTR_CELL(char) g_CollideLocators[5];
PadShake g_CraftFFParams[13];
u16 g_craft_rumble_duration[13], g_craft_rumble_step_count[13], g_craft_rumble_on_pulse[13], g_craft_rumble_off_pulse[13];
u16 g_CraftRumbleOnTable[13][20], g_CraftRumbleOffTable[13][20];
f32 g_LevelMinX, g_LevelMaxX, g_LevelMinZ, g_LevelMaxZ, g_CraftMinY, g_CraftMaxY, g_GroundPitchBlend, g_GroundRollBlend, g_WarningTimer;
Vec3f g_LevelCentre;
s32 g_LoopEvents, g_LoopFlags, g_LoopMode, g_SavedCheatFlags, g_Difficulty, g_GameCounters[128], g_LastPilotLine, g_PilotLines[14];
s32 g_HitLines[6] = { 1, 2, 3, 4, 5, 6 }, g_HitLines15[6] = { 1, 2, 3, 4, 5, 6 };
u8 g_AutoPitchActive, g_RegenEnabled, g_MissionOver, g_PlayerDying, g_CurPlayer, g_ScriptFlags[128], g_PilotLineSaid[14];
Camera g_TrackCameraDeath[1][4];
F5_PTR_CELL(LevelActors) g_TrigGrid;

/* What happened, in the bits of the port. */
static u32 did, force, struck, harm;
static ObjFrame spot_poses[5];
static char spot_names[5];
static Camera flying_camera;
#define BODIES 3
static struct { u32 def, lod; u16 flags; u8 l, slot; ModelNode nodes[1]; } body_models[BODIES];
static ModelDef body_defs[BODIES];
static Shape body_shapes[BODIES][2];
static GameObj body_objects[BODIES];

s32 Flying_Spot(void *inst, char *name, s32 n, ObjFrame *to, void *a, void *b) { *to = spot_poses[name - spot_names]; return 1; }
GameObj *Flying_Obj(s32 id);
/* What is asked for by its number: the bodies from 100 on, and from 300 on what can be aimed at. */
#define MARKS 6
static GameObj mark_objects[MARKS];
static u16 id_lists[8][20];
u16 List_Next(void *at) { u16 *n = at; return id_lists[n[0]][n[1]++]; }
u16 actor_list_iter_begin(u16 list, void *at) { u16 none[2], *n = at ? at : none; n[0] = list; n[1] = 0; return List_Next(n); }
static void set_list(int list, int first, int count) {
    int i;
    for (i = 0; i < count; i++) id_lists[list][i] = first + i;
    id_lists[list][count] = 0xFFFF;
}
GameObj *Flying_Obj(s32 id) { return id >= 300 ? &mark_objects[id - 300] : id >= 100 ? &body_objects[id - 100] : &no_object; }
static int asked_second, takes_hits, looked_up;
static s32 take_hit(u16 to, HitMsg *m), take_change(void *m);
s32 actor_send_msg(u16 to, u32 what, void *with) {
    if (what == 0xB) { looked_up = 1; return 0; }
    if (what == 6) return 0;
    if (what == 5 && takes_hits) return take_hit(to, with);
    if (what == 5) { did |= 0x400; struck = to - 100; harm = ((HitMsg *)with)->damage; return 0; }
    if (what == 10 && takes_hits) return take_change(with);
    if (what == 10 || what == 0x1000) return 0;
    if (what == 9) { did |= 0x800; return 0; }
    abort();
}
void hud_target_visibility(void) { }
void Speeder_NotifyCableCut(void) { }
void Camera_StartExplodeView(void *c) { }
void Camera_StartDeathView(void *c) { did |= 0x80; }
void craft_wake_spawn_alt(u16 of, Vec3f *at, f32 a, f32 b, f32 c, f32 d, f32 e, Vec3f *f, f32 g) { did |= 4; }
void _sndRemoveEmitter(void *e) { did |= 2; }
s32 sndUpdateEmitter(void *a, void *b, void *c, u8 d) { return 0; }
s32 sndAddEmitter(void *a, void *b, void *c, f32 d, f32 e, s32 f, s32 sound, s32 g, s32 h) {
    if (sound == 125 || sound == 126) did |= 1;
    if (sound == 0x3D) did |= 8;
    if (sound == 0xB) did |= 0x10;
    if (sound == 0x21) did |= 0x20;
    return 0;
}
void Flying_Burn(void *at, f32 a, f32 b, s32 c) { did |= 0x40; }
u16 glow_pulse_spawn_simple(Vec3f *at, u16 a, f32 b, f32 c, f32 d) { did |= 0x100; return 0xFFFF; }
void water_splash_spawn(Vec3f *at, f32 a, f32 b, f32 c, f32 d, f32 e) { did |= 0x100; }
void shockwave_spawn(s32 a, Vec3f *b, void *c, void *d, f32 e, f32 f, f32 g, f32 h) { }
void ion_spark_spawn(Vec3f *a, f32 b) { }
void random_cone_dir(Vec3f *a, Vec3f *b, f32 c, s32 d, s32 e, s32 f) { }
void vec3_scale_random_range(Vec3f *a, f32 b, f32 c) { }
void Sfx_SpawnDebris(Vec3f *a, Vec3f *b, f32 c, f32 d, f32 e) { }
u16 Sfx_SpawnSmokePuff(Vec3f *a, f32 b, f32 c) { return 0xFFFF; }
void spark_arc_actor_spawn(Vec3f *a, u16 b, f32 c, u8 d) { }
void fx_predict_position(void *a, void *b, void *c, f32 d) { }
u16 debris_trail_emitter_create(u16 a, Vec3f *b, f32 c, f32 d, f32 e) { return 0xFFFF; }
void craft_contrail_disable(s32 a) { }
void Cockpit_HitShake(void *a, Vec3f *b, f32 c) { }
void SongMgr_Stub2(s32 a, s32 b) { }
void Speech_Queue(s32 a, u8 b, f32 c, u16 d) { }
void L3d_CheckZone(void *a, f32 b, void *c) { }
void actor_entry_mark_dead(void *a) { }
void actor_entry_clear_dead(void *a) { }
static u16 target_list = 0xFFFF;
u16 actor_list_alloc_node(s32 a) { return target_list; }
void pad_controllers_reset_all(void) { }
void pad_record_flags_clear_by_channel(u8 a) { }
void sync_acquire_release_cycle(s32 a) { }
u8 get_pad_record_active_flag(u8 a) { return 0; }
s32 pad_press_record_author(u8 a, void *p) { force = (PadShake *)p - g_CraftFFParams; return 1; }
void *Actor_Find(char *name) { return NULL; }
void Camera_Setup(s32 a, s32 b, s32 c) { }

extern void Craft_Fly(CraftVars *, f32), Craft_OnHit(CraftVars *, HitMsg *);

static void fold_flyer(CraftVars *c) {
    fold_all(&c->pos.x, 12); fold_all(&c->yaw, 6); fold_all(c->orient, 12);
    fold_float(c->speed); fold_float(c->health); fold_float(c->crashGrace);
    fold_float(c->rollImpulse); fold_float(c->rollImpulseDecay); fold_float(c->pitchImpulse);
    fold(c->statusFlags); fold_float(c->invulnTimer); fold_float(c->explodeTimer); fold_float(c->altitude);
    if (c->groundNormalValid) fold_all(&c->groundNormal[0].x, 6);
    fold_float(g_GroundPitchBlend); fold_float(g_GroundRollBlend);
    fold(g_AutoPitchActive | g_RegenEnabled << 1 | c->scrapeActive << 2);
    fold(did | force << 16);
    if (did & 0x400) fold(struck | harm << 16);
}
static f32 size_within(f32 most) { return fabsf(draw_within(most)); }
/* What stands about a place. */
static void draw_bodies(f32 *near) {
    int i, k;
    for (i = 0; i < BODIES; i++) {
        f32 at[3], turn[3], low[3], high[3];
        u32 what = draw();
        ModelInst *m = (ModelInst *)&body_models[i];
        draw_point(at, 2.0f); draw_point(turn, 256.0f); draw_point(low, 1.0f); draw_point(high, 2.0f);
        at[0] += near[0]; at[1] += near[1]; at[2] += near[2];
        for (k = 0; k < 3; k++) high[k] = fabsf(high[k]);
        Mtx_FromPosEuler(body_models[i].nodes[0].local, at, turn);
        memset(&body_defs[i], 0, sizeof body_defs[i]);
        body_defs[i].radiusSq = 16.0f;
        body_models[i].flags = 0; body_models[i].slot = 0;
        F5_PTR_SET(m->def, ModelDef, &body_defs[i]);
        body_shapes[i][0].node = 0; body_shapes[i][0].type = what >> 8 & 1; body_shapes[i][1].node = 0xFF;
        if (body_shapes[i][0].type == 0) for (k = 0; k < 3; k++) high[k] = low[k] + high[k];
        memcpy(&body_shapes[i][0].low, low, 12); memcpy(&body_shapes[i][0].high, high, 12);
        F5_PTR_SET(body_defs[i].shapes, void, body_shapes[i]);
        F5_PTR_SET(body_defs[i].nodeNames, void, "");
        F5_PTR_SET(body_objects[i].inst, void, m);
    }
    *(s16 *)0x8012B030l = -1;
}
static void flights(void) {
    CraftVars *c = &g_Players[0].craft;
    static ModelInst inst;
    Vec3f offsets[5], ways[5], ups[5], angles;
    WorldHit ground;
    u32 kind = draw(), how;
    int i, k, tick, n;
    f32 clear;
    memset(g_Players, 0, sizeof g_Players); memset(&flying_camera, 0, sizeof flying_camera); memset(g_PilotLineSaid, 0, sizeof g_PilotLineSaid);
    memset(g_PadStates, 0, sizeof g_PadStates);
    F5_PTR_SET(g_ViewCamera, Camera, &flying_camera); F5_PTR_SET(g_Viewports[0].cam, Camera, &flying_camera);
    F5_PTR_SET(c->inst, ModelInst, &inst);
    for (i = 0; i < 5; i++) F5_PTR_SET(g_CollideLocators[i], char, &spot_names[i]);
    for (i = 0; i < 14; i++) g_PilotLines[i] = 0;
    g_PilotLines[3] = 0x122; g_PilotLines[4] = 0x123;
    g_CtrlBindings[0][16] = 1; g_CtrlBindings[0][3] = 2;
    /* The craft. */
    c->craftType = (kind & 255) % 9; c->objId = 5; c->ffHandle = -1; c->attachedList = 0xFFFF;
    c->maxHealth = 40.0f + size_within(128.0f); c->health = c->maxHealth;
    if (kind & 0x100) c->health = size_within(64.0f);
    c->crashGrace = (kind & 0x600) == 0 ? 1.0f : (kind & 0x600) == 0x200 ? size_within(1.0f) : 0.0f;
    c->turnScale = 1.0f + size_within(1.0f); c->bankTurnGain = 1.0f + size_within(1.0f); c->hoverHeight = size_within(8.0f);
    c->rollGain = draw_within(32.0f); c->pitchGain = draw_within(32.0f); c->yawGain = draw_within(64.0f);
    c->bankLimit = 30.0f + size_within(64.0f); c->pitchLimit = kind & 0x800 ? 180.0f : 45.0f;
    c->deadzoneX = 0.1f; c->deadzoneY = 0.15f;
    c->pitchRecoverRate = size_within(1.0f); c->levelRate = size_within(2.0f);
    c->hitRollKick = size_within(16.0f); c->rollImpulseDecay = size_within(kind & 0x300000 ? 8.0f : 256.0f); c->hitPitchKick = size_within(16.0f); c->pitchImpulseDecay = size_within(8.0f);
    c->speed = size_within(kind & 0x1000 ? 16.0f : 4.0f);
    c->statusFlags = (kind & 0xE000) == 0 ? 8 : (kind & 0xE000) == 0x2000 ? 0x190 : (kind & 0xE000) == 0x4000 ? 0x41 : 1;
    c->invulnTimer = size_within(0.5f); c->explodeTimer = size_within(1.0f);
    g_GroundPitchBlend = size_within(1.0f); g_GroundRollBlend = size_within(1.0f);
    g_RegenEnabled = 1; g_AutoPitchActive = 0;
    /* The level. */
    g_LevelMinX = world_hmap.minX + size_within(16.0f); g_LevelMaxX = world_hmap.maxX - size_within(16.0f);
    g_LevelMinZ = world_hmap.minZ + size_within(16.0f); g_LevelMaxZ = world_hmap.maxZ - size_within(16.0f);
    g_LevelCentre.x = 0.0f; g_LevelCentre.y = 0.0f; g_LevelCentre.z = 0.0f;
    g_CraftMinY = kind & 0xC00000 ? -15.0f : -size_within(8.0f); g_CraftMaxY = kind & 0x10000 ? 15.0f : size_within(8.0f);
    g_CurrentLevelId = (kind & 0x60000) == 0 ? 10 : 1; g_GameInfo.level = g_CurrentLevelId;
    g_Difficulty = kind & 0x80000 ? 3 : 0;
    takes_hits = 0; target_list = 0xFFFF;
    how = draw();
    g_GameInfo.cheatFlags = (how & 0x47) | ((how & 0x700) != 0 ? 0x01000000 : 0) | ((how & 0x7000) == 0 ? 0x800000 : 0);
    /* Where it is. */
    c->pos.x = draw_within(64.0f); c->pos.z = draw_within(64.0f);
    clear = size_within(how & 0x10000 ? 1.0f : 16.0f);
    c->pos.y = World_GetHeight(c->pos.x, c->pos.z, NULL, &ground) - clear;
    draw_point(&angles.x, 256.0f);
    if (how & 0x60000) { angles.x *= 0.125f; angles.z *= 0.125f; }
    pose_set_euler((ObjFrame *)&c->pos, angles.x, angles.y, angles.z);
    pose_to_mtx34_scaled((Mat3x4 *)c->orient, (ObjFrame *)&c->pos, 1.0f);
    mtx43_decompose_pos_euler(c->orient, &angles.x, &c->yaw);
    c->vel.x = c->fwd.x * c->speed; c->vel.y = c->fwd.y * c->speed; c->vel.z = c->fwd.z * c->speed;
    for (i = 0; i < 5; i++) { draw_point(&offsets[i].x, 0.5f); draw_point(&ways[i].x, 1.0f); draw_point(&ups[i].x, 1.0f); }
    /* What stands about. */
    /* The craft itself is the first of its list, and is not to touch itself. */
    n = (how >> 20 & 7) > 3 ? 0 : how >> 20 & 7;
    id_lists[0][0] = 5; for (i = 0; i < 2 && i < n; i++) id_lists[0][i + 1] = 100 + i;
    id_lists[0][i + 1] = 0xFFFF; set_list(1, 102, n > 2);
    draw_bodies(&c->pos.x);
    draw_point(&angles.x, 1.0f);
    for (tick = 0; tick < 12; tick++) {
        f32 time;
        u32 seed;
        how = draw();
        /* The stick changes now and then. */
        for (k = 0; k < 2; k++) { f32 x = draw_within(1.0f); if ((how >> k * 2 & 3) == 0) (&angles.x)[k] = (how >> (k + 4) & 1) ? x : 0.0f; }
        g_CtrlAxes[0][0] = angles.x; g_CtrlAxes[0][1] = angles.y;
        g_PadStates[0].buttons = ((how >> 6 & 3) == 0 ? 1 : 0) | ((how >> 8 & 15) == 0 ? 2 : 0);
        flying_camera.mode = how >> 12 & 3;
        time = (how & 0xF0000) == 0 ? 0.0f : (how & 0x70000) == 0x10000 ? size_within(0.25f) : 0.033333335f;
        if ((how & 0x780000) == 0) draw_point(&c->impulse.x, 32.0f);
        seed = draw() | 1;
        did = 0; force = 0xFF;
        if ((how & 0x3000000) == 0) {
            HitMsg hit;
            Vec3f at;
            memset(&hit, 0, sizeof hit);
            draw_point(&at.x, 1.0f);
            at.x += c->pos.x; at.y += c->pos.y; at.z += c->pos.z;
            hit.damage = how >> 26 & 31;
            if (how & 0x80000000) F5_PTR_SET(hit.pos, void, &at);
            Rand_Seed(seed);
            Craft_OnHit(c, &hit);
            fold_flyer(c);
        }
        for (i = 0; i < 5; i++) {
            spot_poses[i].pos.x = c->pos.x + offsets[i].x; spot_poses[i].pos.y = c->pos.y + offsets[i].y; spot_poses[i].pos.z = c->pos.z + offsets[i].z;
            spot_poses[i].fwd = ways[i]; spot_poses[i].up = ups[i];
        }
        did = 0; force = 0xFF; g_LoopEvents = 0;
        Rand_Seed(seed);
        Craft_Fly(c, time);
        if (g_LoopEvents & 2) did |= 0x200;
        fold_flyer(c);
    }
    g_CurrentLevelId = 1;
}
