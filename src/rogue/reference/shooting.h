/* The guns of the crafts, with a stand-in for the shot itself. */
u16 g_AimLists[3] = { 2, 3, 0xFFFF };
s32 g_xwing_laser_params[4], g_ywing_laser_params[4], g_awing_laser_params[4], g_vwing_laser_params[4], g_speeder_laser_params[4], g_falcon_laser_params[4],
    g_interceptor_laser_params[4], g_t16_laser_params[4], g_koelsch_laser_params[4];
Vec3f gun_seats[4], kYwingTurretCockpit, kAwingUp = { 0.0f, -1.0f, 0.0f }, kAwingRight = { 1.0f, 0.0f, 0.0f }, kYwingRight = { 1.0f, 0.0f, 0.0f };
f32 g_awing_cockpit_gun_offset_z;
F5_PTR_CELL(char) g_falcon_gun_locator_names[2];
F5_PTR_CELL(void) g_SpeederVars;
extern void hal_MtxSetScale(f32 *, f32, f32, f32);
extern void Xwing_Update(void *, f32), Ywing_Update(void *, f32), Awing_Update(void *, f32), Vwing_Update(void *, f32), Speeder_Update(void *, f32),
    Falcon_Update(void *, f32), Interceptor_Update(void *, f32), T16_Update(void *, f32), Naboo_Update(void *, f32);
static void (*const updates[9])(void *, f32) = { Xwing_Update, Ywing_Update, Awing_Update, Vwing_Update, Speeder_Update, Falcon_Update, Interceptor_Update, T16_Update, Naboo_Update };
static ObjFrame barrels[4], turret;
static struct { ObjFrame on; f32 speed; int type; } fired[8];
static int fired_count, gun_make, fired_lit;
static f32 fired_strength;
static Vec3f fired_size;
s32 Shooting_Spot(void *inst, char *name, s32 n, ObjFrame *to, void *a, void *b) {
    int i = name[0] == 'a' ? n : name[0] == 'b' ? (gun_make == 2 ? 1 : 2 + n) : name[0] == 'c' ? 2 + n : 4;
    *to = i == 4 ? turret : barrels[i];
    return 1;
}
u16 weapon_fire_projectile(s32 type, u16 of, void *on, void *size, s32 light, f32 speed, f32 strength) {
    fired[fired_count].on = *(ObjFrame *)on; fired[fired_count].speed = speed; fired[fired_count].type = type; fired_count++;
    fired_strength = strength; fired_lit = light; if (size) fired_size = *(Vec3f *)size; else fired_size.x = fired_size.y = fired_size.z = 1.0f;
    return 1;
}
u8 hud_target_update(u8 slot, f32 dt, ObjFrame *body, void *inst, u8 held, u16 *to, u16 id) { if (slot == 0) asked_second = 1; return 0; }
void hud_target_fire(u8 slot, u16 a, void *b, void *c, s32 d, s32 e, u16 f) { abort(); }
u16 TowCable_FindNearestLeg(f32 a, f32 *b, void *c, u32 *d) { return 0xFFFF; }
s32 TowCable_IsIdle(void) { return 1; }
void TowCable_Update(void *a, void *b, f32 c) { }

typedef struct { s32 player; f32 foil; s32 closed; u32 nodes[2]; f32 scale; u8 said, second; u16 target; Vec3f at; } XwingGuns;
typedef struct { s32 player; u16 target; f32 yaw_to, yaw; u32 info, node; } YwingGuns;
typedef struct { s32 player; u32 nodes[12]; u16 target; f32 pitch, pitch_to, sides[2]; u8 second; } AwingGuns;
typedef struct { s32 player; u32 nodes[4]; f32 spin, heat; u8 hot, waits, fired; u16 target; Vec3f at; } VwingGuns;
typedef struct { s32 player; f32 scale; u32 info[4], node[4]; u16 target[2]; f32 base[2][12]; Vec3f pivot[2]; f32 yaw_to[2], yaw[2], pitch_to[2], pitch[2]; } FalconGuns;
typedef struct { s32 player; f32 scale; u16 target; Vec3f at; } TieGuns;
typedef struct { s32 player; f32 brakes[2]; u32 nodes[8]; u8 rest[4]; ObjFrame anchor[4]; u16 leg; u32 corner; f32 time; Vec3f from; u8 state[2], laps; u16 target; Vec3f at; } SpeederGuns;
typedef struct { s32 player; u8 second; u16 target; Vec3f at; u32 nodes[4]; } NabooGuns;

static void draw_pose(ObjFrame *p, f32 most) {
    f32 e[3];
    draw_point(e, 256.0f); pose_set_euler(p, e[0], e[1], e[2]); draw_point(&p->pos.x, most);
}
static ModelInst mark_models[MARKS];
static ModelDef mark_defs[MARKS];
static ObjFrame mark_poses[MARKS];
static void draw_marks(f32 *near) {
    int i, k;
    for (i = 0; i < MARKS; i++) {
        u32 how = draw();
        f32 at[3], turn[3];
        memset(&mark_objects[i], 0, sizeof mark_objects[i]);
        mark_objects[i].flags = (how & 7) == 0 ? 0x100 : 0;
        draw_point(at, 8.0f); draw_point(turn, 256.0f); draw_point(&mark_defs[i].center.x, 1.0f); draw_point(&mark_poses[i].vel.x, 8.0f);
        if (near) for (k = 0; k < 3; k++) at[k] += near[k];
        Mtx_FromPosEuler(mark_models[i].local, at, turn);
        memcpy(&mark_poses[i].pos, at, 12);
        F5_PTR_SET(mark_models[i].def, ModelDef, &mark_defs[i]);
        F5_PTR_SET(mark_objects[i].frame, void, &mark_poses[i]);
        F5_PTR_SET(mark_objects[i].inst, void, how & 0x18 ? &mark_models[i] : NULL);
    }
    set_list(2, 300, 4); set_list(3, 304, 2);
}
static void guns(void) {
    static const u8 moving[9] = { 0, 1, 2, 0, 0, 4, 0, 0, 0 }, first_moving[9] = { 0, 0, 4, 0, 0, 0, 0, 0, 0 };
    CraftVars *c = &g_Players[0].craft;
    XwingGuns *x = (void *)own_vars; YwingGuns *y = (void *)own_vars; AwingGuns *a = (void *)own_vars; VwingGuns *v = (void *)own_vars;
    FalconGuns *f = (void *)own_vars; TieGuns *t = (void *)own_vars; SpeederGuns *q = (void *)own_vars; NabooGuns *n = (void *)own_vars;
    ModelInst *inst;
    f32 base[2][12], pivot[2][3], scale[12];
    u32 kind = draw(), keys = 0;
    int make = (kind & 255) % 9, tick, i;
    draw_joints(6);
    begin_craft(kind & 0xFF, make);
    gun_make = make;
    inst = F5_PTR_GET(c->inst, ModelInst);
    if (F5_PTR_GET(g_falcon_gun_locator_names[0], char) == NULL) {
        F5_PTR_SET(g_falcon_gun_locator_names[0], char, "a_b"); F5_PTR_SET(g_falcon_gun_locator_names[1], char, "c_d");
    }
    for (i = 0; i < 4; i++) draw_point(&gun_seats[i].x, 0.5f);
    draw_point(&kYwingTurretCockpit.x, 0.5f); g_awing_cockpit_gun_offset_z = draw_within(1.0f);
    for (i = 0; i < 2; i++) {
        f32 at[3], turn[3];
        draw_point(at, 1.0f); draw_point(turn, 256.0f); Mtx_FromPosEuler(base[i], at, turn); draw_point(pivot[i], 0.5f);
    }
    if (make == 5) { memcpy(f->base, base, sizeof base); memcpy(f->pivot, pivot, sizeof pivot); }
    draw_marks(NULL);
    memset(barrels, 0, sizeof barrels); memset(&turret, 0, sizeof turret);
    for (tick = 0; tick < 40; tick++) {
        u32 how = draw();
        f32 time = (how >> 28) == 0 ? size_within(0.25f) : 0.033333335f;
        CraftTrail *trail = &g_CraftTrails[0];
        if ((how & 7) == 0) keys = (how >> 3 & 3 ? 16 : 0) | (how >> 5 & 3 ? 0 : 64);
        /* What changes the way to fire counts once. */
        g_PadStates[0].buttons = keys; keys &= 16;
        if ((how & 0x380) == 0) { draw_pose((ObjFrame *)&c->pos, 4.0f); draw_marks(NULL); }
        if ((how & 0xC00) == 0) { for (i = 0; i < 4; i++) draw_pose(&barrels[i], 4.0f); draw_pose(&turret, 4.0f); }
        pose_to_mtx34_scaled((Mat3x4 *)c->orient, (ObjFrame *)&c->pos, 1.0f);
        hal_MtxSetScale(scale, 0.021875f, 0.021875f, 0.021875f); hal_MtxMul(c->orient, scale, inst->local);
        c->statusFlags = (how & 0xF000) == 0 ? 8 : 1;
        flying_camera.mode = how >> 16 & 3;
        if (make == 0 && (how & 0x1C0000) == 0) x->closed ^= 1;
        fired_count = 0; asked_second = 0; trail->state = 2;
        updates[make](own_vars, time);
        fold(fired_count);
        for (i = 0; i < fired_count; i++) { fold_pose(&fired[i].on); fold_float(fired[i].speed); fold(fired[i].type); }
        fold_float(c->refireTimer); fold(c->gunIndex); fold(c->fireMode); fold(asked_second);
        switch (make) {
        case 0: fold(x->target); if (x->target != 0xFFFF) fold_all(&x->at.x, 3); break;
        case 1: fold(y->target); fold_float(y->yaw_to); fold_float(y->yaw); break;
        case 2: fold(a->target); fold_float(a->pitch); fold_float(a->pitch_to); fold_all(a->sides, 2); break;
        case 3: fold_float(v->spin); fold_float(v->heat); fold(v->hot | v->waits << 1 | v->fired << 2); fold(v->target); if (v->target != 0xFFFF) fold_all(&v->at.x, 3); break;
        case 4: fold(q->target); if (q->target != 0xFFFF) fold_all(&q->at.x, 3); break;
        case 5: fold(f->target[0] | f->target[1] << 16); fold_all(f->yaw_to, 8); break;
        case 6: fold(t->target); if (t->target != 0xFFFF) fold_all(&t->at.x, 3); break;
        case 8: fold(n->target); if (n->target != 0xFFFF) fold_all(&n->at.x, 3); break;
        }
        for (i = 0; i < moving[make]; i++) fold_all(joint_nodes[first_moving[make] + i].local, 12);
    }
}
