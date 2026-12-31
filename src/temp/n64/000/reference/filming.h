/* The cameras of a flight, with a craft that turns and flies as it likes. */
typedef struct { u16 mode, type, flags; f32 speed; Vec3f pos, euler, offset, aim; } CameraDef;
Camera g_Cameras[2][6], g_TrackCameras[1][4], g_TrackCameraAlt[1][4];
F5_PTR_CELL(PlayerView) g_AltViewport;
F5_PTR_CELL(char) g_CableCamName, cut_scene_camera_name;
F5_PTR_CELL(void) g_CraftCameraTables[9];
Mat3x4 g_CamCutsceneMtx, g_CamDefaultMtx = { { 1.0f, 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f } };
struct { s32 a[2 * 22]; } g_CameraSlots;
struct { f32 yaw, least, most; } g_CockpitLookLimits[9];
s32 g_CtrlKeyLatch[2][16], g_DrawPlayerList = 1, g_ViewportRects[1][4];
u16 g_CtrlFreeCamAltButton, g_CtrlLookButton, g_TowCamObj;
u8 g_PauseActive, g_PauseRequested, looks_down;
void sound_listener_snap_to_camera(void) { }
void hal_QuatToMtx(void *q, void *m) { quat_to_matrix_convert(q, m); }
f32 Filming_HideTimer(void) { return looks_down ? 1.0f : 0.0f; }
s32 Filming_GetAmmo(void) { return 1; }
s32 Filming_IsBomb(void) { return 0; }
extern void Camera_SetupForCraft(CameraDef *, s32, void *, f32, s32), Camera_UpdateAll(f32), Real_UpdateCraft(s32, f32, f32, void *, f32, f32), Camera_Control(void);
extern void Real_ExplodeView(CraftVars *), Real_DeathView(CraftVars *);
static u16 number_of_camera(Camera *c) { return c >= g_TrackCameras[0] && c < g_TrackCameras[1] ? 6 + (c - g_TrackCameras[0]) : c - g_Cameras[0]; }

static void turn_craft(CraftVars *c, const f32 *angles) {
    pose_set_euler((ObjFrame *)&c->pos, angles[0], angles[1], angles[2]);
    pose_to_mtx34_scaled((Mat3x4 *)c->orient, (ObjFrame *)&c->pos, 1.0f);
    { Vec3f at; mtx43_decompose_pos_euler(c->orient, &at.x, &c->yaw); }
}
static void cameras(void) {
    static const u8 usual[6][3] = { { 3, 1, 0 }, { 2, 3, 0 }, { 1, 3, 0 }, { 1, 3, 0 }, { 1, 3, 10 }, { 0, 2, 64 } };
    static const u8 others[8][2] = { { 1, 1 }, { 2, 2 }, { 4, 2 }, { 0, 0 }, { 0, 3 }, { 1, 2 }, { 2, 3 }, { 0, 2 } };
    static const u16 flags[8] = { 0, 2, 8, 64, 0x200, 72, 0, 0x400 }, buttons[8] = { 0, 1, 1, 2, 4, 8, 16, 1 };
    static ModelInst inst;
    CraftVars *c = &g_Players[0].craft;
    CameraDef defs[6];
    u32 kind = draw(), held = 0;
    f32 angles[3], rates[3];
    int i, k, tick, dying = 0;
    memset(g_Players, 0, sizeof g_Players); memset(g_Cameras, 0, sizeof g_Cameras); memset(g_TrackCameras, 0, sizeof g_TrackCameras); memset(g_PadStates, 0, sizeof g_PadStates);
    memset(g_CtrlBindings, 0, sizeof g_CtrlBindings); memset(&g_Viewports[0], 0, sizeof g_Viewports[0]);
    g_CtrlBindings[0][1] = 1; g_CtrlBindings[0][2] = 2; g_CtrlBindings[0][4] = 4; g_CtrlBindings[0][5] = 8; g_CtrlBindings[0][6] = 16;
    g_CtrlBindings[0][16] = 32; g_CtrlBindings[0][3] = 64; g_CtrlBindings[0][10] = 128;
    F5_PTR_SET(g_AltViewport, PlayerView, &g_Viewports[0]);
    F5_PTR_SET(c->inst, ModelInst, &inst);
    ((u8 *)&g_Viewports[0])[0] = 1;
    {
        HalView *v = (HalView *)g_Viewports[0].pad08;
        v->width = kind & 0x100 ? 320 : 448; v->height = kind & 0x200 ? 240 : 360; v->fovDeg = 45.0f + size_within(32.0f); v->zNear = 0.1171875f;
    }
    takes_hits = 0; g_LoopMode = 0; g_PlayerDying = g_MissionOver = g_PauseActive = g_PauseRequested = 0; g_InFrontend = 0;
    g_CurrentLevelId = (kind & 0x1C00) == 0 ? 10 : (kind & 0x1C00) == 0x400 ? 0x14 : 1; g_GameInfo.level = g_CurrentLevelId;
    c->craftType = (kind & 255) % 9; c->objId = 5; g_Players[0].active = 1; g_Players[0].playerObjId = 5; c->cameraMode = (kind >> 13 & 7) % 5;
    c->statusFlags = 1;
    g_GameInfo.cheatFlags = (kind & 0x10000 ? 0x01000000 : 0) | ((kind & 0x60000) == 0 ? 0x20 : 0) | (kind & 0x80000 ? 0x100 : 0);
    looks_down = (kind & 0x300000) == 0;
    g_CockpitLookLimits[c->craftType].yaw = size_within(128.0f); g_CockpitLookLimits[c->craftType].least = -size_within(64.0f); g_CockpitLookLimits[c->craftType].most = size_within(64.0f);
    for (i = 0; i < 6; i++) {
        u32 how = draw();
        CameraDef *d = &defs[i];
        d->mode = usual[i][0]; d->type = usual[i][1]; d->flags = usual[i][2];
        if ((how & 7) == 0) { d->mode = others[how >> 3 & 7][0]; d->type = others[how >> 3 & 7][1]; }
        if ((how & 0xC0) == 0) d->flags = flags[how >> 8 & 7];
        /* The one in the cockpit looks at nothing that it could stay behind. */
        if (d->mode == 3) d->flags &= ~8;
        d->speed = 1.0f + size_within(8.0f); draw_point(&d->pos.x, 4.0f); draw_point(&d->euler.x, 4.0f); draw_point(&d->offset.x, 8.0f); draw_point(&d->aim.x, 8.0f);
        if (how & 0x800) d->pos.x = d->pos.y = d->pos.z = 0.0f;
        if (how & 0x3000) d->offset.x = d->aim.x = 0.0f;
        if (how & 0xC000) d->euler.x = d->euler.y = d->euler.z = 0.0f;
        if (d->type == 1 && how & 0x10000) d->offset.x = d->offset.y = d->offset.z = 0.0f;
    }
    c->pos.x = draw_within(32.0f); c->pos.z = draw_within(32.0f);
    c->pos.y = World_GetHeight(c->pos.x, c->pos.z, NULL, NULL) - size_within(kind & 0x400000 ? 1.0f : 8.0f);
    draw_point(angles, 256.0f); angles[1] *= 0.125f; angles[2] *= 0.25f;
    draw_point(rates, 8.0f);
    c->speed = size_within(8.0f);
    set_list(5, 100, BODIES);
    draw_bodies(&c->pos.x);
    turn_craft(c, angles);
    Camera_SetupForCraft(defs, 0, NULL, 0.046875f, c->cameraMode);
    for (tick = 0; tick < 80; tick++) {
        u32 how = draw();
        f32 time = (how >> 28) == 0 ? size_within(0.25f) : kind & 0x800000 ? 0.1f : 0.033333335f, far, near, scale, x, y;
        for (k = 0; k < 3; k++) (&c->pos.x)[k] += (&c->fwd.x)[k] * (c->speed * time);
        x = draw_within(1.0f); y = draw_within(1.0f);
        if ((how & 7) == 0) { rates[0] = x * 16.0f; rates[1] = y * 4.0f; rates[2] = x * 32.0f; }
        for (k = 0; k < 3; k++) angles[k] += rates[k];
        turn_craft(c, angles);
        if ((how & 0x18) == 0 && (tick & 1 || !(kind & 0x1000000))) { held = how >> 5 & 7; g_CtrlAxes[0][0] = how & 0x100 ? x : 0.0f; g_CtrlAxes[0][1] = how & 0x200 ? y : 0.0f; }
        c->statusFlags = (how & 0xF00000) == 0 ? 3 : (how & 0xF00000) == 0x100000 ? 8 : 1;
        far = size_within(4.0f); near = size_within(4.0f); scale = size_within(2.0f);
        g_PadStates[0].buttons = held << 5;
        Real_UpdateCraft(0, far, near, c->orient, scale, time);
        Rand_Seed(how | 1);
        if ((how & 0x1F000000) == 0 && tick > 8) { if (how & 0x800) Real_ExplodeView(c); else Real_DeathView(c); dying = (how & 0x3000) == 0; g_PlayerDying = dying; }
        g_PadStates[0].buttons |= (how & 0x1C00) == 0 ? buttons[how >> 13 & 7] : 0;
        Camera_Control();
        if ((how & 0x70000) == 0) draw_bodies(&F5_PTR_GET(g_Viewports[0].cam, Camera)->pos.x);
        Camera_UpdateAll(time);
        fold(number_of_camera((Camera *)F5_PTR_GET(g_Viewports[0].cam, Camera))); fold(c->cameraMode);
        for (i = 0; i < 10; i++) {
            Camera *cam = i < 6 ? &g_Cameras[0][i] : &g_TrackCameras[0][i - 6];
            fold(cam->flags);
            if (!(cam->flags & 1)) continue;
            fold_all(&cam->pos.x, 3); fold_all(cam->euler, 3); fold_all(cam->view.m, 12); fold_float(cam->speed); fold_float(cam->restDist); fold_float(cam->lookYaw); fold_float(cam->lookPitch); fold_float(cam->blendTimer); fold_float(cam->blockedTimer);
        }
    }
    g_CurrentLevelId = 1;
}
