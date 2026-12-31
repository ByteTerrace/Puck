/* How the others move: along a path, about an area, and after the player. */
typedef struct { s32 type; f32 a, b; s32 names; } PathChoice;
typedef struct { f32 when; u16 pad, link; } PathMark;
typedef struct { u8 head[0x10]; Vec3f pos; s32 count; F5_PTR_CELL(Vec3f) points; f32 length; s32 marks; F5_PTR_CELL(PathMark) events; u8 pad[0x10];
    s32 end_counter, end_delta, end_flag, end_to, reversed; PathChoice ways[8]; s32 links, links_at; u16 link[4][2]; char names[8][16]; Vec3f spots[16]; f32 times[16]; PathMark mark[4]; } PathMade;
typedef struct { LevelActor hdr; s32 need_flag, need_counter, need_count, counter, delta, flag, to; union { s32 i; f32 f; } u[5]; } PathThing;
typedef struct { union { s32 i; f32 f; } a0, a1; union { f32 f; u8 b[4]; } a2; f32 a3, a4, a5; u8 kind; } PathNote;
extern s32 ai_path_update(AiRec *, f32), ai_path_attach_ex(AiRec *, void *, f32, f32, f32, f32, f32), ai_path_set_turbulence(AiRec *, f32, f32, f32), ai_path_set_trail_params(AiRec *, f32, u8, u8, u8, s32);
extern u8 ai_path_attach_keep_state(AiRec *, void *, f32, f32, f32, f32, f32);
extern f32 ai_path_set_hover_height(AiRec *, f32), ai_path_get_speed(AiRec *);
extern void ai_path_trigger_pitch_up(AiRec *), ai_path_set_speed(AiRec *, f32, f32, f32, u8), ai_path_apply_impulse(AiRec *, void *), ai_path_update_flags(AiRec *, s32, s32);
extern s32 AiMove_StartFollow(AiRec *, const u8 *, f32, f32, s32);
extern u8 ai_wander_sphere_init(AiRec *, void *, f32, f32), ai_wander_box_init(AiRec *, void *, f32, f32);
extern s32 ai_wander_sphere_set_random(AiRec *, f32, f32, f32, f32, f32), ai_wander_box_set_random(AiRec *, f32, f32, f32, f32, f32);
extern void AiMove_Update(AiRec *, f32);
static PathMade path_made[3];
static PathThing path_things[10];
static u32 told, told_kind;
static PathNote told_note;
F5_PTR_CELL(Camera) g_ViewCamera;
PathNote g_AiPathEventMsg;
void *Following_Area(const char *name);
void *Following_Find(const char *name) { return Following_Area(name); }
s32 Following_Send(u16 to, u32 what, void *with) {
    if (what == 9) {
        told_note = *(PathNote *)with;
        if (told_note.kind == 3) told |= 1;
        else if (told_note.kind == 2) told |= 2;
        else { told |= 0x20; told_kind = told_note.kind; }
        if (told_note.kind == 1) ai_path_set_trail_params(&others[OTHERS].ai, told_note.a0.f, told_note.a2.b[1], told_note.a2.b[2], told_note.a2.b[0], told_note.a1.i);
    } else if (what == 5) { told |= to == others[OTHERS].obj.id ? 0x40 : 0x80; harm = ((HitMsg *)with)->damage; struck = to; }
    return 0;
}

static void paths(void) {
    AiRec *ai = &others[OTHERS].ai;
    AiTarget *t = (AiTarget *)ai->targetRaw;
    ObjFrame *me = &others[OTHERS].on;
    struct { s32 n; F5_PTR_CELL(void) at, end; Vec3f angles, up; F5_PTR_CELL(PathMade) def, next; f32 rate, part; s32 laps; } *p = (void *)ai->moveRaw;
    static LevelActors grid;
    static F5Ptr32 zones[10];
    u32 kind = draw(), how;
    int i, k, tick;
    memset(others, 0, sizeof others); memset(path_made, 0, sizeof path_made); memset(path_things, 0, sizeof path_things);
    memset(g_ScriptFlags, 0, 128); memset(g_GameCounters, 0, 512);
    F5_PTR_SET(others[OTHERS].obj.frame, void, me); F5_PTR_SET(others[OTHERS].obj.ai, void, ai); others[OTHERS].obj.id = 5; ai->myId = 5;
    F5_PTR_SET(g_TrigGrid, LevelActors, &grid); F5_PTR_SET(grid.zones, F5Ptr32, zones);
    for (i = 0; i < 3; i++) {
        PathMade *m = &path_made[i];
        int last;
        how = draw();
        m->count = 4 + (how & 255) % 9; last = m->count - 3;
        F5_PTR_SET(m->points, Vec3f, m->spots); F5_PTR_SET(m->events, PathMark, m->mark);
        for (k = 0; k < m->count; k++) draw_point(&m->spots[k].x, 8.0f);
        for (k = 0; k < m->count; k++) ((f32 *)&m->spots[m->count])[k] = (f32)k * (1.0f / (f32)last);
        m->pos.x = draw_within(16.0f); m->pos.z = draw_within(16.0f); m->pos.y = World_GetHeight(m->pos.x, m->pos.z, NULL, NULL) - size_within(4.0f);
        m->length = 0.5f + size_within(16.0f);
        m->reversed = how >> 8 & 1; m->end_counter = how >> 9 & 3; m->end_delta = (int)(how >> 11 & 3) - 1; m->end_flag = how >> 13 & 3; m->end_to = how >> 15 & 1;
        for (k = 0; k < 8; k++) {
            u32 b = draw();
            char *n = m->names[k];
            int j, count = 1 + (b >> 7 & 3);
            m->ways[k].type = (b & 7) == 0 ? 8 : b & 7; m->ways[k].a = b >> 3 & 3; m->ways[k].b = b >> 5 & 3; m->ways[k].names = n - (char *)m;
            *n++ = count;
            for (j = 0; j < count; j++) { if (j) *n++ = '|'; *n++ = 'p'; *n++ = '0' + (b >> (9 + 2 * j) & 3) % 3; }
        }
        m->marks = how >> 16 & 3; m->links = 3; m->links_at = (char *)m->link - (char *)m - 0xD4;
        for (k = 0; k < 3; k++) {
            u32 e = draw();
            PathThing *w = &path_things[i * 3 + k];
            static const u8 types[8] = { 0x1A, 0x1B, 0x1C, 0x1D, 0x20, 0x22, 0x23, 0x4E };
            f32 when = ((f32)k + size_within(1.0f)) * 0.25f, value = size_within(4.0f), time = size_within(2.0f);
            m->mark[k].when = when; m->mark[k].link = k; m->link[k][1] = i * 3 + k; F5_PTR_SET(zones[i * 3 + k], void, w);
            if ((e >> 21 & 3) == 0) time = 0.0f;
            w->hdr.baseType = types[e & 7];
            w->need_flag = (e >> 3 & 7) == 0 ? 1 + (e >> 6 & 1) : (e >> 3 & 15) == 1 ? 0x81 : 0;
            w->need_counter = (e >> 7 & 7) == 0 ? 1 + (e >> 10 & 1) : 0; w->need_count = (int)(e >> 11 & 3) - 1;
            w->flag = e >> 13 & 3; w->to = e >> 15 & 1; w->counter = e >> 16 & 3; w->delta = (int)(e >> 18 & 3) - 1;
            switch (e & 7) {
            case 1: case 2: w->u[0].f = value; w->u[1].i = e >> 20 & 1; w->u[2].f = time; break;
            case 3: w->u[0].i = e >> 23 & 1; break;
            case 4: w->u[0].i = (e >> 3 & 15) % 11; w->u[1].i = (e >> 7 & 15) % 11; w->u[4].f = value; w->u[2].i = (char *)w->u - (char *)w; break;
            case 5: w->u[0].f = time; w->u[1].i = (e >> 24 & 3) == 0 ? 1 + (e >> 26 & 1) : 0; w->u[2].i = e >> 27 & 1; w->u[3].i = (e >> 28 & 3) == 0 ? 1 + (e >> 30 & 1) : 0; w->u[4].i = 1; break;
            case 6: w->u[0].i = e >> 23 & 1; w->u[1].f = time; break;
            }
        }
        /* Beyond 10 the original takes an event from behind the list, which is one that does nothing here. */
        for (k = m->marks; k < 4; k++) m->mark[k].link = 3;
        m->link[3][1] = 9; F5_PTR_SET(zones[9], void, &path_things[9]);
    }
    Rand_Seed(draw() | 1);
    how = draw();
    {
        f32 speed = 0.5f + size_within(8.0f), after = size_within(1.0f), lift = size_within(2.0f), roll = draw_within(256.0f), leaning = size_within(2.0f);
        ai_path_attach_ex(ai, &path_made[how % 3], speed, after, kind & 0x100 ? lift : 0.0f, roll, leaning);
    }
    ai_path_update_flags(ai, kind & 0x1F, 0); if ((kind & 0xE0) == 0) ai_path_update_flags(ai, 0x20, 0);
    { f32 a = size_within(8.0f), b = size_within(1.0f), c = size_within(16.0f); if (kind >> 12 & 1) ai_path_set_turbulence(ai, a, b, c); }
    { f32 a = size_within(4.0f); ai_path_set_hover_height(ai, a); }
    if ((kind >> 13 & 7) == 0) ai_path_trigger_pitch_up(ai);
    fold_pose(me);
    for (tick = 0; tick < 32; tick++) {
        f32 time;
        how = draw();
        time = 0.0625f + size_within(0.25f); if (how & 7) time = 0.033333335f;
        if ((how >> 3 & 31) == 0) { Vec3f by; draw_point(&by.x, 4.0f); if ((how >> 26 & 3) == 0) by.x = by.y = by.z = 0.0f; ai_path_apply_impulse(ai, &by); }
        if ((how >> 8 & 31) == 0) { f32 a = size_within(8.0f), b = size_within(1.0f), c = size_within(1.0f); ai_path_set_speed(ai, a, b, how >> 28 & 1 ? c : 0.0f, how >> 13 & 1); }
        if ((how >> 14 & 15) == 0) { g_ScriptFlags[how >> 18 & 1] = how >> 19 & 1; g_GameCounters[how >> 20 & 1]++; }
        if ((how >> 21 & 63) == 0) { f32 a = 0.5f + size_within(8.0f), b = size_within(1.0f), c = size_within(2.0f); ai_path_attach_keep_state(ai, &path_made[(how >> 27) % 3], a, b, 0.0f, 0.0f, c); }
        told = told_kind = 0; ai->ownsObject = ai->applyFlags = ai->leftByPath = 0;
        ai_path_update(ai, time);
        told |= ai->ownsObject << 2 | ai->applyFlags << 3 | ai->leftByPath << 4;
        fold(told); fold(told_kind); fold_pose(me); fold_all(&me->vel.x, 3); fold_all(&p->angles.x, 3); fold_float(p->part); fold(p->laps);
        if (p->part > 9.0f) break;
        fold(F5_PTR_GET(p->def, PathMade) - path_made); fold_float(ai_path_get_speed(ai)); fold(t->mode1 | t->mode2 << 8);
        for (i = 0; i < 3; i++) { fold(g_ScriptFlags[i]); fold(g_GameCounters[i]); }
    }
}

typedef struct { LevelActor hdr; Vec3f size; } StayArea;
static StayArea stay_area;
u16 Following_Player(s32 n) { return 203; }
void *Following_PlayerFrame(s32 n) { return &others[3].on; }

static void begin_move(u32 kind) {
    AiRec *ai = &others[OTHERS].ai;
    ObjFrame *me = &others[OTHERS].on;
    f32 a[3];
    memset(others, 0, sizeof others); memset(&stay_area, 0, sizeof stay_area);
    ai->myId = kind & 0x8000 ? 100 : 5; others[OTHERS].obj.id = ai->myId;
    F5_PTR_SET(others[OTHERS].obj.frame, void, me); F5_PTR_SET(others[OTHERS].obj.ai, void, ai);
    if (ai->myId == 100) F5_PTR_SET(body_objects[0].frame, void, me);
    me->pos.x = draw_within(32.0f); me->pos.z = draw_within(32.0f); me->pos.y = World_GetHeight(me->pos.x, me->pos.z, NULL, NULL) - size_within(4.0f);
    draw_point(a, 256.0f); a[0] *= 0.0625f; a[2] *= 0.0625f; pose_set_euler(me, a[0], a[1], a[2]);
    for (int i = 0; i < 3; i++) { f32 x = 1.0f + size_within(8.0f); (&stay_area.size.x)[i] = x; }
    draw_point(&stay_area.hdr.pos.x, 4.0f);
    for (int i = 0; i < 3; i++) (&stay_area.hdr.pos.x)[i] += (&me->pos.x)[i] - (kind & 1 ? (&stay_area.size.x)[i] * 0.5f : 0.0f);
    stay_area.hdr.euler.x = stay_area.size.x; stay_area.hdr.noHealth = kind & 1 ? 6 : 7;
    Rand_Seed(draw() | 1);
}

static void strolls(void) {
    AiRec *ai = &others[OTHERS].ai;
    ObjFrame *me = &others[OTHERS].on;
    u32 kind = draw(), how;
    int tick;
    begin_move(kind & ~0x8000u);
    { f32 speed = size_within(8.0f), turn = size_within(8.0f); if (kind & 1) ai_wander_box_init(ai, &stay_area, speed, turn); else ai_wander_sphere_init(ai, &stay_area, speed, turn); }
    { f32 a = size_within(1.0f), b = size_within(1.0f), c = size_within(64.0f), d = size_within(64.0f), e = size_within(4.0f);
      if (kind & 2) { if (kind & 1) ai_wander_box_set_random(ai, a, b, c, d, e); else ai_wander_sphere_set_random(ai, a, b, c, d, e); } }
    if (kind & 4) ai_path_update_flags(ai, 4, 0);
    for (tick = 0; tick < 48; tick++) {
        f32 time;
        how = draw();
        time = size_within(0.25f); if (how & 7) time = 0.033333335f;
        AiMove_Update(ai, time);
        fold_pose(me); fold_all(&me->vel.x, 3);
    }
}

typedef struct { Vec3f prey, goal; f32 usual, most_turn, speed, turn, far, dodge_speed, chase_speed, slowness, behind, speed_goal, speed_time, speed_rate; struct { f32 yaw, pitch, range, clear; u8 grid[7][3]; } sense;
    Vec3f dodge; f32 dodge_time, dodge_pitch, dodge_yaw, dodge_clear, dodge_timer; s16 same, other; s8 side, last; u8 dodges; ObjFrame idle; Vec3f at, centre, size; s16 kind; u16 pad, blocker; s16 returns; f32 straight, last_far, hold, close; } ChaseMade;
void *Following_Area(const char *name) { return name[0] == 'p' ? (void *)&path_made[name[1] - '0'] : &stay_area; }
extern void AiMove_SenseHit(s32, Vec3 *, f32, void *), AiMove_SenseHitLow(s32, Vec3 *, f32, void *);
extern s32 AiMove_PickDirection(AiRec *, f32, f32 *, f32 *);
static void chases(void) {
    static Camera eye;
    AiRec *ai = &others[OTHERS].ai;
    ObjFrame *me = &others[OTHERS].on, *it = &others[3].on;
    ChaseMade *c = (void *)ai->moveRaw;
    u32 kind = draw(), how;
    int i, tick, list = 0;
    begin_move(kind);
    draw_bodies(&me->pos.x);
    for (i = 0; i < 20; i++) other_lists[i][0] = 0xFFFF;
    for (i = 0; i < 40; i++) g_ObjListIds[i] = i;
    for (i = 0; i < 4; i++) { g_AiProbeLists[i].list = i; g_AiProbeLists[i].ball = i & 1; }
    g_AiProbeLists[4].list = 0xFF;
    for (i = 0; i < 3; i++) {
        u16 *l; int n = 0;
        body_defs[i].radiusSq = size_within(4.0f);
        list += kind >> (16 + i) & 1; l = other_lists[list]; while (l[n] != 0xFFFF) n++; l[n] = 100 + i; l[n + 1] = 0xFFFF;
    }
    F5_PTR_SET(g_ViewCamera, Camera, &eye); eye.slot = kind >> 19 & 7; eye.flags = kind >> 22 & 1 ? 0x10 : 0;
    { f32 speed = 0.5f + size_within(8.0f), turn = size_within(256.0f); AiMove_StartFollow(ai, (const u8 *)(kind & 6 ? "a" : ""), speed, turn, (kind >> 23 & 15) % 11); }
    c->blocker = 0xFFFF; /* The original leaves here what stood there before. */
    ai_path_update_flags(ai, ((kind >> 27 & 3) == 0 ? 0x40 : 0) | ((kind >> 29 & 3) == 0 ? 0x80 : 0), 0);
    for (tick = 0; tick < 32; tick++) {
        f32 time;
        how = draw();
        time = 0.0625f + size_within(0.25f); if (how & 7) time = 0.033333335f;
        if (tick == 0 || (how >> 3 & 7) == 0) {
            draw_point(&it->pos.x, how >> 6 & 1 ? 4.0f : 32.0f); it->pos.x += me->pos.x; it->pos.y += me->pos.y; it->pos.z += me->pos.z;
            draw_point(&it->vel.x, 4.0f); others[3].obj.flags = (how >> 7 & 7) == 0 ? 0x10 : 0;
        }
        if ((how >> 10 & 15) == 0) c->other = 17 + (how >> 14 & 3);
        told = told_kind = harm = 0; struck = 0xFFFF;
        AiMove_Update(ai, time);
        fold(told_kind); fold(struck); fold(harm); fold_pose(me); fold_all(&me->vel.x, 3);
        for (i = 0; i < 7; i++) fold(c->sense.grid[i][0] | c->sense.grid[i][1] << 8 | c->sense.grid[i][2] << 16);
        fold_all(&c->goal.x, 3); fold_float(c->speed); fold_float(c->speed_goal); fold_float(c->chase_speed); fold_float(c->dodge_speed); fold_float(c->turn); fold_float(c->close);
        fold(c->dodges | c->returns << 1); fold(c->blocker);
    }
    /* What it has felt can also be anything. */
    for (tick = 0; tick < 8; tick++) {
        Vec3 n;
        f32 far, pitch, yaw;
        how = draw(); draw_point((f32 *)&n, 1.0f); far = 0.0001f + size_within(1.0f) * (c->sense.range - 0.0001f);
        for (i = 0; i < 21; i++) { u32 w = draw(); c->sense.grid[i / 3][i % 3] = (w & 0x300) == 0 ? 0xFF : how & 0x10 ? w & 0xFF : (w & 3) * (how >> 5 & 31); }
        if (how & 1) (how & 2 ? AiMove_SenseHitLow : AiMove_SenseHit)((how >> 2 & 3) % 3, &n, far, &c->sense);
        for (i = 0; i < 7; i++) fold(c->sense.grid[i][0] | c->sense.grid[i][1] << 8 | c->sense.grid[i][2] << 16);
        i = AiMove_PickDirection(ai, 0.0f, &pitch, &yaw); fold(i); fold_float(pitch); fold_float(yaw);
    }
    for (i = 0; i < 40; i++) g_ObjListIds[i] = i;
    g_ObjListIds[31] = 2; g_ObjListIds[5] = 3; g_ObjListIds[6] = g_ObjListIds[7] = 6; g_ObjListSolid = 5;
}
