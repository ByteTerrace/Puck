/* The nine crafts of the player: xwing.c and the others, with stand-ins for the flight itself and for the models. */
typedef struct { ModelNode node; u32 flags; Vec3f pivot, scale; f32 rot[4]; Vec3f offset; } JointInfo;
f32 g_CtrlHeldTime[1][16];
s32 g_XwingFoilsClosed[1];
u8 g_CameraTracking;
f32 g_XwingFoilT[1];
const char k_speeder_node_botrns_l[2] = "a", k_speeder_node_botrns_r[2] = "b", k_speeder_node_uptrns_l[2] = "c", k_speeder_node_uptrns_r[2] = "d";
typedef struct { F5_PTR_CELL(void) cv, params, loc[2]; u8 state, boostOn, wanted, now; f32 time; } CraftTrail;
CraftTrail g_CraftTrails[1];
struct { F5_PTR_CELL(void) entries[4]; u8 count, quads; u8 rest[1024]; } g_TrailGlowState;
struct { f32 v[9]; } g_TrailGlowTuning[9];
Vec3f g_TrailWorldUp;
u32 g_TrailBoostColour, g_TrailColoursA[16], g_TrailColoursB[16];
u16 ribbon_trail_spawn_hardpoint(u16 a, f32 b, u8 c, void *d, u8 e, void *f, s32 g) { return 0xFFFF; }
void ribbon_trail_stop(u16 a) { }
extern s32 Ctrl_ButtonBitIndex(u16);
extern void craft_contrail_update(u8, f32);
extern void Xwing_Init(void *, s32, s16), Ywing_Init(void *, s32, s16), Awing_Init(void *, s32, s16), Vwing_Init(void *, s32, s16), craft_cfg_init_gian(void *, s32, s16),
    Falcon_Init(void *, s32, s16), Interceptor_Init(void *, s32, s16), T16_Init(void *, s32, s16), craft_cfg_init_stap(void *, s32, s16);
extern void Xwing_Control(void *, f32), Ywing_Control(void *, f32), Awing_Control(void *, f32), Vwing_Control(void *, f32), Speeder_Control(void *, f32),
    Falcon_Control(void *, f32), Interceptor_Control(void *, f32), T16_Control(void *, f32), Naboo_Control(void *, f32);
static void (*const begins[9])(void *, s32, s16) = { Xwing_Init, Ywing_Init, Awing_Init, Vwing_Init, craft_cfg_init_gian, Falcon_Init, Interceptor_Init, T16_Init, craft_cfg_init_stap };
static void (*const controls[9])(void *, f32) = { Xwing_Control, Ywing_Control, Awing_Control, Vwing_Control, Speeder_Control, Falcon_Control, Interceptor_Control, T16_Control, Naboo_Control };
static ModelNode joint_nodes[8];
static JointInfo joints[8];
static int joints_found;
static f32 camera_far, camera_stretch;
/* What each file has of its own, as far as it is looked at. */
typedef struct { s32 player; f32 foil; s32 closed; u32 nodes[2]; f32 scale; } XwingOwn;
typedef struct { s32 player; f32 brakes[2]; u32 nodes[8]; u8 towing, slow; } SpeederOwn;

void *Steering_Node(void *inst, void *name, void *info) {
    if (info != NULL) F5_PTR_SET(*(F5_PTR_CELL(JointInfo) *)info, JointInfo, &joints[joints_found]);
    return &joint_nodes[joints_found++];
}
s32 Ctrl_ButtonBitIndex(u16 mask) { s32 i = 0; while (!(mask >> i & 1)) i++; return i; }
void TowCable_Reset(void) { }
void Steering_Fly(void *c, f32 time) { }
void Camera_UpdateCraft(s32 p, f32 far, f32 far2, void *m, f32 stretch, f32 time) { camera_far = far; camera_stretch = stretch; }
static int refused;
void sndFXStart(s32 a, s32 b, s32 c) { if (a == 0x4C) did |= 1; if (a == 0x36) did |= 2; if (a == 0x66) refused = 1; }

static void draw_joints(int n) {
    int i;
    for (i = 0; i < n; i++) {
        joints[i].flags = draw() & 15;
        draw_point(&joints[i].pivot.x, 1.0f); draw_point(&joints[i].scale.x, 2.0f);
        joints[i].rot[0] = draw_within(1.0f); draw_point(&joints[i].rot[1], 1.0f);
        draw_point(&joints[i].offset.x, 1.0f);
    }
}
static u32 pressed(u32 how) {
    u32 b = 0;
    if ((how & 3) == 0) b |= 1 << 9;
    if ((how & 0xC) != 0) b |= 1 << 12;
    if ((how & 0x30) == 0) b |= 1 << 10;
    if ((how & 0xC0) == 0) b |= 1 << 11;
    if ((how & 0xF00) == 0) b |= 1 << 1;
    if ((how & 0x7000) == 0) b |= 1 << 2;
    if ((how & 0x38000) == 0) b |= 1 << 3;
    return b;
}
static void bind(void) {
    static const u8 bits[8][2] = { { 9, 9 }, { 12, 12 }, { 10, 10 }, { 11, 11 }, { 17, 1 }, { 16, 2 }, { 3, 3 }, { 13, 4 } };
    int i;
    memset(g_CtrlBindings, 0, sizeof g_CtrlBindings);
    for (i = 0; i < 8; i++) g_CtrlBindings[0][bits[i][0]] = 1 << bits[i][1];
    g_CtrlBindings[0][14] = 1 << 5; g_CtrlBindings[0][15] = 1 << 6;
}
static u32 own_vars[256];
static void begin_craft(u32 kind, int make) {
    static struct { u8 count; F5_PTR_CELL(void) defs; } params;
    static struct { F5_PTR_CELL(void) node; u8 sub, flags; f32 width, life; } def;
    static ModelInst inst;
    CraftVars *c = &g_Players[0].craft;
    memset(g_Players, 0, sizeof g_Players); memset(&flying_camera, 0, sizeof flying_camera); memset(own_vars, 0, sizeof own_vars);
    memset(g_PadStates, 0, sizeof g_PadStates); memset(joint_nodes, 0, sizeof joint_nodes); memset(g_CraftTrails, 0, sizeof g_CraftTrails);
    F5_PTR_SET(g_ViewCamera, Camera, &flying_camera); F5_PTR_SET(g_Viewports[0].cam, Camera, &flying_camera);
    F5_PTR_SET(c->inst, ModelInst, &inst);
    bind();
    g_LoopMode = 0; g_CurrentLevelId = 1; g_GameInfo.level = 1; g_GameInfo.cheatFlags = 0;
    g_GameInfo.progressFlags[0] = kind & 0x100 ? 0x40 : 0; g_SavedCheatFlags = kind & 0x200 ? 0x10000 : 0;
    params.count = 1; F5_PTR_SET(params.defs, void, &def);
    F5_PTR_SET(g_CraftTrails[0].cv, void, c); F5_PTR_SET(g_CraftTrails[0].params, void, &params);
    joints_found = 0;
    c->attachedList = 0xFFFF;
    if (make == 4 && (kind & 0x400)) ((SpeederOwn *)own_vars)->slow = 1;
    begins[make](own_vars, 0, kind & 0x800 ? 0x40 : 1);
}
static void fold_traits(CraftVars *c) {
    fold_float(c->maxHealth); fold_float(c->accelStep); fold_float(c->decelStep); fold_float(c->bankTurnGain); fold_float(c->hoverHeight);
    fold_float(c->rollGain); fold_float(c->pitchGain); fold_float(c->bankLimit); fold_float(c->pitchLimit); fold_float(c->deadzoneX);
    fold_float(c->deadzoneY); fold_float(c->pitchRecoverRate); fold_float(c->levelRate); fold_float(c->hitRollKick); fold_float(c->hitPitchKick);
    fold_float(c->pitchImpulseDecay);
}
static void steering(void) {
    static const u8 moving[9] = { 2, 0, 4, 2, 4, 0, 0, 0, 2 };
    CraftVars *c = &g_Players[0].craft;
    XwingOwn *x = (XwingOwn *)own_vars;
    SpeederOwn *s = (SpeederOwn *)own_vars;
    u32 kind = draw(), keys = 0;
    int make = (kind & 255) % 9, tick, i;
    f32 stick = 0.0f;
    draw_joints(4);
    begin_craft(kind, make);
    fold_traits(c); did = 0; force = 0xFF; fold_flyer(c);
    fold(g_GameInfo.cheatFlags >> 24 & 1);
    for (tick = 0; tick < 48; tick++) {
        u32 how = draw();
        f32 time = (how >> 28) == 0 ? size_within(0.25f) : 0.033333335f, turn[3];
        if ((how & 0x1C0000) == 0) keys = pressed(draw());
        if ((how & 0xE00000) == 0) stick = draw_within(1.0f);
        if ((how & 0x7000000) == 0) { draw_point(turn, 256.0f); mtx33_from_euler_deg(c->orient, turn[0], turn[1], turn[2]); }
        if (make == 4 && (how & 0x3FF) == 0) s->slow ^= 1;
        g_PadStates[0].buttons = keys;
        g_CtrlHeldTime[0][12] = keys >> 12 & 1 ? g_CtrlHeldTime[0][12] + time : 0.0f;
        g_CtrlAxes[0][0] = stick;
        c->statusFlags = (how & 0x3C00) == 0 ? 8 : 1;
        flying_camera.mode = how >> 14 & 3;
        did = 0; memset(g_PilotLineSaid, 0, sizeof g_PilotLineSaid);
        controls[make](own_vars, time);
        if (did & 1) did = 1;
        fold_float(c->speed); fold_float(c->targetSpeed); fold_float(c->yawGain); fold_float(c->turnScale); fold_float(c->boostTimer);
        fold_float(camera_far); fold_float(camera_stretch);
        if (make == 0) {
            fold_float(x->foil); fold(x->closed); fold_float(x->scale);
            if (c->statusFlags & 1) { g_XwingFoilsClosed[0] = x->closed; g_XwingFoilT[0] = x->foil; }
        }
        if (make == 4) fold_all(s->brakes, 2);
        for (i = 0; i < moving[make]; i++) fold_all(joint_nodes[i].local, make ? 12 : 9);
        craft_contrail_update(0, time);
        fold(g_CraftTrails[0].wanted | g_CraftTrails[0].now << 8); fold_float(g_CraftTrails[0].time);
    }
}
