/* The second weapon: its sight, what it goes after and what it fires. */
typedef struct {
    u8 type, state, ammo, initial, upgraded, cheat, on_release, released, gauge; u16 mid[10]; f32 timer, power; FontLayer sprites[10];
    u16 target; f32 lock_timer; u8 locked, quick; u16 ref; f32 switch_time, hold; Vec3f at; u8 launch; f32 charge; u8 emitter[0x44], emitting;
} Secondary;
extern u8 Real_target_update(u8, f32, ObjFrame *, void *, u8, u16 *, u16), hud_target_entry_init(u8, u8, u8, u8);
extern void Real_target_fire(u8, u16, ObjFrame *, void *, s32, s32, u16), hud_target_reticle_update(u8, DrawMsgArgs *, ObjFrame *), hud_target_entry_reset(void);
Secondary g_Secondary[2];
u16 g_LockLists[3] = { 2, 3, 0xFFFF };
u8 kLockMarkerAnchor[10], g_ProfileSecondary;
u32 g_PlayerCtrlFlags;
f32 kLockMarkerOfs[10];
u16 Launch_Tex(void *name, s32 a, s32 b) { return 0; }
F5_PTR_CELL(char) g_hud_target_tex_names[10];
struct { u8 lives, rank, type, ammo; } g_GameState;
f32 g_SecSpeedType2[2], g_SecDamageType2[2], g_SecSpeedType5[2], g_SecDamageType5[2], g_SecHomingA3[2], g_SecHomingB3[2], g_SecDamageType3[2], g_SecHomingA8[2], g_SecHomingB8[2],
    g_SecDamageType8[2], g_SecSpeedType7[2], g_SecDamageType7[2], g_SecDamageBomb[2];
Vec3f g_SecParamsOne = { 1.0f, 1.0f, 1.0f }, g_SecCockpitOffset;
static int is_folded, has_gone;
static u16 looked_at;
s32 Launch_Boosting(s32 n) { return !is_folded; }
u16 Launch_MakeRef(s32 a, u16 id) { looked_at = id; return 9; }
u16 Launch_GetId(u16 ref) { return has_gone ? 0xFFFF : looked_at; }
void Launch_Free(u16 a) { }
void sndFXPitchbend(s32 a, s32 b) { }
s32 sndEmitterVoiceID(void *a) { return 0; }
static ObjFrame second_spot, bomb_spot;
s32 Launching_Spot(void *inst, char *name, s32 n, ObjFrame *to, void *a, void *b) { *to = name[0] == 's' ? second_spot : bomb_spot; return 1; }

static void launchers(void) {
    static const u8 kinds[8] = { 1, 2, 3, 4, 5, 7, 8, 9 };
    CraftVars *c = &g_Players[0].craft;
    Secondary *s = &g_Secondary[0];
    static HalView view;
    static DrawMsgArgs draws;
    f32 loads[10][4];
    u32 kind = draw(), held = 0;
    int type = kinds[kind & 7], i, k, tick, folds = 0;
    memset(g_Players, 0, sizeof g_Players); memset(g_Secondary, 0, sizeof g_Secondary); memset(&view, 0, sizeof view); memset(&draws, 0, sizeof draws);
    takes_hits = 0; creating = NULL;
    c->craftType = kind & 8 ? 0 : 1; is_folded = 0;
    F5_PTR_SET(g_Viewports[0].cam, Camera, &flying_camera); flying_camera.mode = kind >> 4 & 3; *(u8 *)&g_Viewports[0].flags = 1;
    for (i = 0; i < 10; i++) for (k = 0; k < 4; k++) loads[i][k] = size_within(8.0f);
    g_SecSpeedType2[0] = loads[2][0]; g_SecDamageType2[0] = loads[2][1]; g_SecDamageType3[0] = loads[3][1]; g_SecHomingA3[0] = loads[3][2]; g_SecHomingB3[0] = loads[3][3];
    g_SecDamageBomb[0] = loads[4][1]; g_SecSpeedType5[0] = loads[5][0]; g_SecDamageType5[0] = loads[5][1]; g_SecSpeedType7[0] = loads[7][0]; g_SecDamageType7[0] = loads[7][1];
    g_SecDamageType8[0] = loads[8][1]; g_SecHomingA8[0] = loads[8][2]; g_SecHomingB8[0] = loads[8][3];
    draw_point(&g_SecCockpitOffset.x, 0.5f);
    for (i = 0; i < 10; i++) F5_PTR_SET(g_hud_target_tex_names[i], char, "x");
    g_LoopFlags = kind & 0x40 ? 0x400 : 0;
    hud_target_entry_init(0, type, (kind >> 8 & 3) == 0 ? 0xFF : kind >> 8 & 3, 0);
    for (tick = 0; tick < 60; tick++) {
        u32 how = draw();
        f32 time = (how >> 28) == 0 ? size_within(0.5f) : (kind & 0x400) ? 0.1f : 0.033333335f;
        u16 target = 0xFFFF;
        u8 fire;
        if ((how & 7) == 0) held ^= 1;
        if ((how & 0xF8) == 0) folds ^= 1;
        is_folded = folds && c->craftType == 0;
        if (tick == 0 || (how & 0xF00) == 0) {
            f32 a[3], near[3];
            c->pos.x = draw_within(32.0f); c->pos.z = draw_within(32.0f);
            c->pos.y = World_GetHeight(c->pos.x, c->pos.z, NULL, NULL) - size_within(8.0f);
            draw_point(a, 256.0f); a[0] *= 0.0625f; a[2] *= 0.25f; pose_set_euler((ObjFrame *)&c->pos, a[0], a[1], a[2]);
            if (how & 0x3000) { c->up.x = -c->up.x; c->up.y = fabsf(c->up.y); c->up.z = -c->up.z; }
            draw_point(&c->vel.x, 4.0f);
            for (i = 0; i < 3; i++) near[i] = (&c->pos.x)[i] + (&c->fwd.x)[i] * 40.0f;
            draw_marks(near);
            for (i = 0; i < MARKS; i++) {
                /* Most of them close to what lies straight ahead. */
                f32 far = 2.0f + size_within(16.0f), off[3];
                ModelInst *m = F5_PTR_GET(mark_objects[i].inst, ModelInst);
                draw_point(off, 0.5f);
                for (k = 0; k < 3; k++) (&mark_poses[i].pos.x)[k] = (&c->pos.x)[k] + (&c->fwd.x)[k] * far + off[k];
                if (m) { memcpy(&mark_models[i].local[9], &mark_poses[i].pos, 12); memset(&mark_defs[i].center, 0, 12); }
            }
            draw_pose(&second_spot, 4.0f); draw_pose(&bomb_spot, 4.0f);
            for (k = 0; k < 3; k++) { (&second_spot.pos.x)[k] += (&c->pos.x)[k]; (&bomb_spot.pos.x)[k] = (&c->pos.x)[k]; }
        }
        has_gone = (how & 0x1F0000) == 0; refused = 0; fired_count = parts_count = 0; memset(&changed, 0, sizeof changed); takes_hits = 2;
        fire = Real_target_update(0, time, (ObjFrame *)&c->pos, NULL, held, &target, 5);
        fold(fire); fold(refused); fold(s->state); fold(s->ammo); fold(s->gauge); fold_float(s->timer); fold_float(s->power); fold(s->locked);
        if (s->state == 2 && (type == 3 || type == 8)) { fold(s->target); fold_float(s->lock_timer); }
        if (s->locked) fold_all(&s->at.x, 3);
        if (type == 4 && s->state) { fold(s->launch); if (s->launch) fold_all(&s->at.x, 3); }
        if (type == 1) fold_float(s->charge);
        if (fire) {
            Real_target_fire(0, 5, (ObjFrame *)&c->pos, NULL, type, 0, target);
            fold(fired_count); fold_pose(&fired[0].on); fold_float(fired[0].speed); fold(fired[0].type); fold_float(fired_strength); fold_all(&fired_size.x, 3); fold(fired_lit);
            if (type == 4) fold_all(&fired[0].on.vel.x, 3);
            fold(changed.count);
            if (changed.count && type != 9) { fold(changed.target); fold(changed.interval); fold_float(changed.active); fold_float(changed.most); fold_float(changed.turn); fold(changed.mode); }
        }
        takes_hits = 0;
        /* The camera looks the way of the craft, or a little beside it. */
        {
            f32 m[12], a[3], into[12];
            draw_point(a, how & 0x600000 ? 8.0f : 64.0f);
            Mtx_FromPosEuler(m, &c->pos.x, a);
            { f32 own[12], t[12]; Mat3x4 *o = (Mat3x4 *)own; pose_to_mtx34_scaled(o, (ObjFrame *)&c->pos, 1.0f); m[9] = m[10] = m[11] = 0.0f; hal_MtxMul(own, m, t); hal_MtxInverse(into, t); }
            memcpy(view.matrix, into, 48); view.fovDeg = 45.0f; view.width = 320; view.height = 240; view.zNear = 0.1f; view.zFar = 100.0f;
            F5_PTR_SET(view.bitmaps, void, NULL); F5_PTR_SET(draws.view, void, &view);
            s->sprites[3].x = s->sprites[3].y = 0.0f; s->sprites[3].scaleX = 0.0f;
            hud_target_reticle_update(0, &draws, (ObjFrame *)&c->pos);
            fold(s->locked); fold(s->sprites[3].scaleX != 0.0f); fold_float(s->sprites[3].x); fold_float(s->sprites[3].y);
        }
    }
}
