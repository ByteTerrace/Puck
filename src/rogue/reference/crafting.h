/* Crafts of parts, what shines on them, and their shadows. */

/* ---- Crafts: the level of detail, the parts, and the places on them. */
typedef struct HobNode { F5_PTR_CELL(struct HobNode) next, prev, parent, children; F5_PTR_CELL(void) objects; s32 flags, extra; f32 local[12]; } HobNode;
typedef struct HobDraw { F5_PTR_CELL(struct HobDraw) next, prev; F5_PTR_CELL(void) data; s32 flags; u8 rest[0x4C]; } HobDraw;
typedef struct { F5_PTR_CELL(ModelDef) def; F5_PTR_CELL(f32) far; u16 flags; u8 lod, slot; HobNode nodes[6]; HobDraw draws[40]; } Craft;
typedef struct { u8 name[6], node, count; f32 at[3], ahead[3], up[3]; } Mount;
typedef struct { u16 nodes, most; F5_PTR_CELL(void) lists[48]; } LevelList;
typedef struct { u16 nodes, objects; } Skeleton;
typedef struct { u16 next; F5_PTR_CELL(ModelDef) def; F5_PTR_CELL(void) block; } ModelEntry;
u16 g_hob_tagged_inst_count, g_hob_extra_inst_count, g_hob_slot_free_top, g_hob_hash_buckets[25], g_hob_hash_free_head, g_hob_hash_tail_next;
u8 g_hob_inst_free_count, g_hob_inst_free_stack[96], g_hob_slot_free_stack[128], g_InFrontend, g_FrontendActive;
F5_PTR_CELL(u8) g_hob_inst_pool;
s32 g_hob_pool_active_count;
f32 k_hob_default_lod_dist_sq[4];
ModelEntry g_hob_hash_nodes[96];
void c_memcpy(void *, void *, u32);
extern s32 Model_Draw(void *, void *, void *, f32), hob_inst_submit_scaled_visible(void *, void *, void *, f32, f32);
extern s32 hob_inst_get_hardpoint_indexed(void *, u8 *, s32, s32 *, void *, void *, s32);
extern void hob_inst_set_lod(void *, s32);
extern void hob_mesh_scale_vertex_colors(void *, void *), hob_inst_tint_vertex_colors(void *, void *);
typedef struct { u32 size[1]; HalObject obj; HalMesh mesh; struct { u32 flags, layout, mat, inks[4]; } faces[4]; } SmallModel;

static void draw_inks(SmallModel *m) {
    int i, k;
    for (i = 0; i < 4; i++) {
        m->faces[i].flags = draw() & 0x18;
        m->faces[i].layout = 7u << 24 | 3 << 12;
        for (k = 0; k < 4; k++) m->faces[i].inks[k] = draw();
    }
    F5_PTR_SET(m->obj.next, HalObject, NULL);
    F5_PTR_SET(m->obj.prims, void, &m->mesh);
    F5_PTR_SET(m->mesh.next, HalMesh, NULL); F5_PTR_SET(m->mesh.polys, void, m->faces);
    m->mesh.numPolys = 4;
    m->size[0] = sizeof(SmallModel) - 4;
}
static void fold_inks(void *faces) {
    u32 *w = faces;
    int i, k;
    for (i = 0; i < 4; i++, w += 7) for (k = 0; k < (w[0] & 0x10 ? w[0] & 8 ? 4 : 3 : 1); k++) fold(w[3 + k]);
}

static void crafts(void) {
    static ModelDef def;
    static LevelList levels[4];
    static Skeleton skeleton;
    static Mount mounts[5];
    static Craft all[3];
    static u8 meshes[8];
    static f32 far[4];
    static SmallModel plain;
    HalView view;
    f32 scale[3];
    u32 kind = draw();
    int n = 1 + (kind & 255) % 6, count = 1 + (kind >> 8 & 3), i, k, tick;
    memset(&def, 0, sizeof def); memset(levels, 0, sizeof levels); memset(all, 0, sizeof all); memset(mounts, 0, sizeof mounts);
    g_hob_tagged_inst_count = kind >> 12 & 1; g_hob_extra_inst_count = 0;
    for (i = 0; i < n; i++) {
        u32 how = draw();
        f32 place[3], turn[3];
        HobNode *own = &all[0].nodes[i];
        draw_point(place, 2.0f); draw_point(turn, 256.0f);
        Mtx_FromPosEuler(own->local, place, turn);
        if (i) {
            HobNode *under = &all[0].nodes[(how & 255) % i];
            F5_PTR_SET(own->parent, HobNode, under);
            F5_PTR_SET(own->next, HobNode, F5_PTR_GET(under->children, HobNode));
            F5_PTR_SET(under->children, HobNode, own);
        }
    }
    skeleton.nodes = n;
    for (i = 0; i < count; i++) {
        u32 how = draw();
        int at = 0, most = 0;
        for (k = 0; k < n; k++) {
            int c = how >> (k * 3) & 3;
            for (; c > 0; c--) { F5_PTR_SET(levels[i].lists[at], void, &meshes[(how >> 18) + at * 3 & 7]); at++; most++; }
            F5_PTR_SET(levels[i].lists[at], void, NULL); at++;
        }
        levels[i].nodes = n; levels[i].most = most;
        if (i == 0) skeleton.objects = most + (kind >> 16 & 7);
        F5_PTR_SET(def.lod[i], void, &levels[i]);
    }
    for (i = 0; i < 4; i++) far[i] = fabsf(draw_within(8.0f)) + i * 4.0f;
    def.boundRadius = fabsf(draw_within(1.0f));
    F5_PTR_SET(def.skeleton, void, &skeleton);
    for (i = 0; i < 4; i++) {
        mounts[i].name[0] = 'a'; mounts[i].count = 1;
        mounts[i].node = draw() % n;
        draw_point(mounts[i].at, 2.0f); draw_point(mounts[i].ahead, 1.0f); draw_point(mounts[i].up, 1.0f);
    }
    F5_PTR_SET(def.locators, void, mounts);
    for (i = 0; i < 3; i++) {
        if (i) for (k = 0; k < n; k++) {
            HobNode *to = &all[i].nodes[k], *from = &all[0].nodes[k];
            memcpy(to->local, from->local, 48);
            F5_PTR_SET(to->parent, HobNode, F5_PTR_GET(from->parent, HobNode) ? to - (from - F5_PTR_GET(from->parent, HobNode)) : NULL);
        }
        F5_PTR_SET(all[i].def, ModelDef, &def); F5_PTR_SET(all[i].far, f32, far);
    }
    /* The first level is there from the beginning, as if from another one. */
    for (i = 0; i < 3; i++) hob_inst_set_lod(&all[i], 0);
    draw_lens(&view, 8.0f);
    for (tick = 0; tick < 6; tick++) {
        g_RenderFrameCount = tick;
        F5_PTR_SET(view.root, void, NULL);
        for (i = 0; i < 3; i++) {
            u32 how = draw();
            ObjFrame on;
            f32 e[3], radius;
            int is;
            memset(&on, 0, sizeof on);
            draw_point(e, 256.0f); pose_set_euler(&on, e[0], e[1], e[2]);
            draw_point(&on.pos.x, 16.0f);
            radius = fabsf(draw_within(2.0f));
            if (how & 3) is = Model_Draw(&view, &all[i], &on.pos, radius);
            else { f32 more = fabsf(draw_within(2.0f)); is = hob_inst_submit_scaled_visible(&view, &all[i], &on, radius, more); fold_all(all[i].nodes[0].local, 12); }
            fold(is); fold(all[i].lod);
            if (!is) continue;
            if (F5_PTR_GET(view.root, HobNode) != all[i].nodes) abort();
            fold(F5_PTR_GET(all[i].nodes[0].next, HobNode) == NULL);
            for (k = 0; k < n; k++) {
                HobDraw *d = F5_PTR_GET(all[i].nodes[k].objects, HobDraw);
                for (; d; d = F5_PTR_GET(d->next, HobDraw)) fold((u32)(F5_PTR_GET(d->data, u8) - meshes));
                fold(0xFFFF);
            }
        }
        k = draw() & 3;
        { ObjFrame out; hob_inst_get_hardpoint_indexed(&all[tick % 3], NULL, 0, &k, &out, NULL, 0); fold_pose(&out); }
    }
    draw_inks(&plain);
    draw_point(scale, 2.0f);
    hob_mesh_scale_vertex_colors(&plain.obj, scale);
    fold_inks(plain.faces);
}

/* ---- What shines. */
typedef struct { u16 objId; s16 kind; F5_PTR_CELL(ModelInst) inst; F5_PTR_CELL(void) wnd, crmA, crmB, engMesh[2], engVerts[2]; s16 engState[2]; u8 pad[4]; f32 least, greatest; } CraftGlow;
typedef struct { u8 type, phase; s16 steps; u8 count, sub, slot; Sprite spr; } Flare;
typedef struct { u32 flags, layout, mat; u16 at[4]; s16 uv[8]; Color4 inks[4]; } TrailFace;
typedef struct { u16 ref, owner, count, most; u8 dirty, off, fades, node; s32 part; f32 wide, owed, rate; Vec3f origin, offset; Color4 ink; F5_PTR_CELL(Color4) inks;
    ModelNode n; HalObject obj; HalMesh prims; TrailFace faces[7]; s16 spots[16][4]; } Trail;
typedef struct { u16 owner; s16 life; u8 node; s32 part; f32 wide; F5_PTR_CELL(Vec3f) offset; F5_PTR_CELL(Color4) ink; u8 direct, has_inks; } TrailOrder;
typedef struct { F5_PTR_CELL(ModelInst) inst; ObjFrame on; Color4 tint; u32 type; f32 size, growth, left, rate, turning, spin; } Ring;
typedef struct { F5_PTR_CELL(ObjFrame) on; F5_PTR_CELL(Color4) ink; u32 type; f32 size, last, life; } RingOrder;
u16 g_GlowNormalKey[16], g_GlowDirKey[16], g_GlowMaterial, g_explo_texmat_ids[32], g_ion_exp_texmat_ids[32];
Vec3f g_GlowNormals[16], g_GlowDirs[16];
f32 k_sfx_glow_normal_offsets[32], k_sfx_glow_sizes[32];
Color4 k_sfx_glow_colors[32];
F5_PTR_CELL(void) k_sfx_model_names[4], g_glowFreeList, g_glowFrames;
__typeof__(g_glowFreeCount) g_glowFreeCount;
__typeof__(g_sfxTrailCount) g_sfxTrailCount;
__typeof__(g_PlayerStatusFlags) g_PlayerStatusFlags;
u32 g_GameInfoFlags;
u8 g_sfxTrailTemplate[0x224];
static u16 is_aiming_player = 5;
u16 Player_GetObjId(s32 n) { return is_aiming_player; }
static GameObj no_object;
GameObj *Obj_Get(s32 id) { return &no_object; }
void *gsys_malloc(u32 size, u16 kind) { return heap_alloc(size, kind); }
extern s16 Rand_Next(void);
extern void Glow_MapCanopy(HalObject *, void *, Vec3f *), Glow_MapChrome(HalObject *, void *, Vec3f *), Glow_Draw(void *, Vec3f *, f32);
extern void model_flares_submit(void *, void *, DrawMsgArgs *);
extern s32 actor_ribbon_trail_handler(GameObj *, u16, void *), actor_shockwave_handler(GameObj *, u16, void *);
static Camera eye_camera;

static void fold_places(const u32 *w, int count) {
    int i, k;
    for (i = 0; i < count; i++, w += (w[1] >> 24) & 63) for (k = 0; k < (w[0] & 8 ? 4 : 3); k++) fold(w[(w[1] & 63) + k]);
}
static void shines(void) {
    static u32 faces[8 * 20];
    static s16 points[12][4], normals[8][4], flame[2][16][4], flame_from[2][16][4];
    static HalObject mesh, flames[2];
    static F5_PTR_CELL(HalObject) flame_at[2];
    static HalMesh prims;
    static ObjFrame frames[2];
    u16 materials[8] = { 0 };
    f32 place[3], turn[3], frame[12];
    Vec3f eye;
    u32 kind = draw();
    int i, k;
    memset(heap, 0, heap_used); heap_used = 0;
    /* Glass and metal. */
    draw_vectors(points, 12, 2.0f, 0); draw_vectors(normals, 8, 1.0f, 0);
    draw_faces(faces, 6, materials);
    F5_PTR_SET(mesh.verts, void, points); F5_PTR_SET(mesh.normals, void, normals); F5_PTR_SET(mesh.prims, void, &prims);
    F5_PTR_SET(prims.polys, void, faces); prims.numPolys = 6;
    draw_point(place, 4.0f); draw_point(turn, 256.0f); Mtx_FromPosEuler(frame, place, turn);
    draw_point(&eye.x, 8.0f);
    Glow_MapCanopy(&mesh, frame, &eye); fold_places(faces, 6);
    Glow_MapChrome(&mesh, frame, &eye); fold_places(faces, 6);
    /* Flames. */
    {
        CraftGlow g;
        f32 speed;
        memset(&g, 0, sizeof g); memset(flame, 0, sizeof flame);
        for (i = 0; i < 16; i++) flame_from[0][i][2] = i == 15 ? 0x100 : (s16)(draw() % 20 + (i > 9 ? 12 : 0));
        flame_from[0][0][2] &= 15;
        memcpy(flame_from[1], flame_from[0], sizeof flame_from[0]);
        for (i = 0; i < 2; i++) {
            F5_PTR_SET(flames[i].verts, void, flame[i]);
            F5_PTR_SET(flame_at[i], HalObject, &flames[i]);
            F5_PTR_SET(g.engMesh[i], void, &flame_at[i]); F5_PTR_SET(g.engVerts[i], void, flame_from[i]);
        }
        g.least = fabsf(draw_within(4.0f)); g.greatest = g.least + 1.0f + fabsf(draw_within(4.0f));
        speed = fabsf(draw_within(16.0f));
        Rand_Seed(draw() | 1);
        g_RenderFrameCount = kind & 1;
        Glow_Draw(&g, &eye, speed);
        for (i = 0; i < 16; i++) fold((u16)flame[~kind & 1][i][2]);
    }
    /* A light that is seen from in front. */
    for (i = 0; i < 4; i++) {
        Flare f;
        DrawMsgArgs args;
        u32 how = draw(), ink = draw();
        static HalObject over;
        static ModelInst inst;
        memset(&f, 0, sizeof f); memset(&args, 0, sizeof args);
        F5_PTR_SET(over.prims, void, NULL);
        F5_PTR_SET(args.overlay, ModelInst, &over);
        f.type = how & 0x40; f.phase = how & 0x300 ? 0 : how >> 10 & 3; f.steps = how >> 16 & 255; f.slot = 1;
        memcpy(&k_sfx_glow_colors[0], &ink, 4); memcpy(&f.spr.rgba, &ink, 4);
        k_sfx_glow_normal_offsets[0] = draw_within(1.0f);
        draw_point(&args.camPos.x, 8.0f); draw_point(&args.camFwd.x, 1.0f);
        F5_PTR_SET(g_glowFrames, void, frames);
        draw_point(&frames[1].pos.x, 8.0f); draw_point(&frames[1].fwd.x, 1.0f);
        model_flares_submit(&f, &inst, &args);
        fold(F5_PTR_GET(over.prims, void) != NULL);
        memcpy(&ink, &f.spr.rgba, 4); fold(ink);
        if (F5_PTR_GET(over.prims, void)) { fold_float(f.spr.angle); fold_place(f.spr.pos); }
    }
}
static void trails(void) {
    static GameObj obj;
    static Vec3f offset;
    static Color4 inks[8];
    HalView view;
    DrawMsgArgs args;
    TrailOrder o;
    Trail *t;
    u32 kind = draw();
    f32 e[3];
    int i, k;
    memset(heap, 0, heap_used); heap_used = 0;
    memset(&o, 0, sizeof o); memset(&obj, 0, sizeof obj); memset(&args, 0, sizeof args); memset(&eye_camera, 0, sizeof eye_camera);
    F5_PTR_SET(g_ViewCamera, Camera, &eye_camera);
    F5_PTR_SET(args.view, HalView, &view);
    o.owner = 1; o.life = 1 + (kind & 63); o.part = -1;
    o.wide = fabsf(draw_within(0.5f));
    draw_point(&offset.x, 1.0f);
    F5_PTR_SET(o.offset, Vec3f, &offset); F5_PTR_SET(o.ink, Color4, inks);
    for (i = 0; i < 8; i++) { u32 c = draw(); memcpy(&inks[i], &c, 4); }
    o.has_inks = kind >> 8 & 1;
    is_there = 1; is_over = 0;
    draw_point(e, 256.0f); pose_set_euler(&hung_on, e[0], e[1], e[2]); draw_point(&hung_on.pos.x, 8.0f);
    actor_ribbon_trail_handler(&obj, MSG_CREATE, &o);
    t = F5_PTR_GET(obj.data, Trail);
    for (k = 0; k < 14; k++) {
        u32 how = draw();
        f32 time = fabsf(draw_within(0.5f)), by[3];
        draw_lens(&view, 8.0f);
        draw_point(by, (how & 0x1F0000) == 0 ? 128.0f : 1.0f);
        if (how & 0xF0) { hung_on.pos.x += by[0]; hung_on.pos.y += by[1]; hung_on.pos.z += by[2]; }
        if ((how & 0xF00) == 0) is_there = 0;
        if ((how & 0x7000) == 0) actor_ribbon_trail_handler(&obj, MSG_RESET, NULL);
        draw_point(&eye_camera.view.m[9], 8.0f);
        F5_PTR_SET(view.root, void, NULL);
        actor_ribbon_trail_handler(&obj, MSG_UPDATE, &time);
        fold(is_over);
        if (is_over) break;
        if ((how & 7) == 0) continue;
        actor_ribbon_trail_handler(&obj, MSG_DRAW, &args);
        fold(t->count); fold_float(t->owed); fold_all(&t->origin.x, 3); fold(F5_PTR_GET(view.root, void) != NULL);
        if (F5_PTR_GET(view.root, void) == NULL) continue;
        fold(t->prims.numPolys);
        for (i = 0; i < t->prims.numPolys; i++) {
            int j;
            TrailFace *f = &t->faces[i];
            for (j = 0; j < 4; j++) { u32 c; memcpy(&c, &f->inks[j], 4); fold_place(t->spots[f->at[j]]); fold((u16)f->uv[j * 2 + 1]); fold(c); }
        }
    }
}
static void growing_rings(void) {
    static GameObj obj;
    static ObjFrame on;
    static ModelDef def;
    static struct { u16 nodes, most; F5_PTR_CELL(void) obj[2]; } level;
    static SmallModel model;
    static Color4 ink;
    static HobNode root;
    HalView view;
    DrawMsgArgs args;
    RingOrder o;
    Ring r;
    u32 kind = draw(), c;
    f32 e[3];
    int i, k;
    memset(heap, 0, heap_used); heap_used = 0;
    memset(&r, 0, sizeof r); memset(&o, 0, sizeof o); memset(&obj, 0, sizeof obj); memset(&args, 0, sizeof args); memset(&def, 0, sizeof def);
    memset(&view, 0, sizeof view);
    F5_PTR_SET(args.view, HalView, &view);
    for (i = 0; i < 25; i++) g_hob_hash_buckets[i] = 0;
    for (i = 0; i < 32; i++) { g_explo_texmat_ids[i] = i; g_ion_exp_texmat_ids[i] = i; }
    def.name[0] = 'a';
    F5_PTR_SET(g_hob_hash_nodes[0].def, ModelDef, &def);
    F5_PTR_SET(def.lod[0], void, &level); F5_PTR_SET(level.obj[0], void, &model.obj);
    F5_PTR_SET(def.root, void, &root); F5_PTR_SET(root.objects, void, &model.obj);
    for (i = 0; i < 4; i++) F5_PTR_SET(k_sfx_model_names[i], void, def.name);
    draw_inks(&model);
    F5_PTR_SET(obj.data, void, &r);
    draw_point(e, 256.0f); memset(&on, 0, sizeof on); pose_set_euler(&on, e[0], e[1], e[2]); draw_point(&on.pos.x, 8.0f); draw_point(&on.vel.x, 2.0f);
    F5_PTR_SET(o.on, ObjFrame, &on);
    c = draw(); memcpy(&ink, &c, 4); F5_PTR_SET(o.ink, Color4, &ink);
    o.type = (kind & 3) | (kind & 0x100 ? 0x8000 : 0);
    o.size = fabsf(draw_within(2.0f)); o.last = fabsf(draw_within(8.0f)); o.life = 0.25f + fabsf(draw_within(2.0f));
    is_over = 0;
    actor_shockwave_handler(&obj, MSG_CREATE, &o);
    for (k = 0; k < 8; k++) {
        f32 time = fabsf(draw_within(0.5f));
        actor_shockwave_handler(&obj, MSG_UPDATE, &time);
        fold(is_over);
        if (is_over) break;
        actor_shockwave_handler(&obj, MSG_DRAW, &args);
        fold_all(F5_PTR_GET(r.inst, ModelInst)->local, 12);
        {
            HalObject *own = F5_PTR_GET(F5_PTR_GET(r.inst, ModelInst)->rootObjects, HalObject);
            u32 *w = F5_PTR_GET(F5_PTR_GET(own->prims, HalMesh)->polys, u32);
            fold_inks(w);
            fold((kind & 3) < 2 ? 0 : w[2] >> 16);
        }
    }
}

/* ---- Shadows. */
typedef struct { u32 flags, offsets, mat; u16 vtx[4], uv[4][2]; u8 rgba[4]; } ShadowFace;
typedef struct { f32 aside, ahead, wide, length, lean, high, most; s16 wait, shown; ModelNode node; HalObject obj; HalMesh prims; ShadowFace faces[4]; Vec3f spots[9]; } ShadowMesh;
extern void shadow_mesh_submit(ModelNode **, void *, ObjFrame *, ShadowMesh *);
extern void shadow_project_grid_verts(Vec3f *, ShadowMesh *, ObjFrame *, f32, f32);
static struct { u8 pad[16]; f32 x, y, z; } sun;
F5_PTR_CELL(void) g_WorldSun;
s32 g_HeightCache, g_shadow_raycast_last_frame;
u16 g_shadow_raycast_frame_cnt;
static void shadows(void) {
    static ShadowMesh all[6];
    static ObjFrame on[6];
    static ModelNode *list;
    HalView view;
    int i, k, tick;
    memset(all, 0, sizeof all);
    F5_PTR_SET(g_WorldSun, void, &sun); F5_PTR_SET(g_ViewCamera, Camera, &eye_camera);
    draw_point(&sun.x, 1.0f);
    Rand_Seed(draw() | 1);
    g_shadow_raycast_last_frame = -1;
    for (i = 0; i < 6; i++) {
        u32 how = draw();
        f32 e[3];
        ShadowMesh *s = &all[i];
        s->aside = how & 1 ? draw_within(1.0f) : 0.0f; s->ahead = how & 2 ? draw_within(1.0f) : 0.0f;
        s->wide = fabsf(draw_within(2.0f)); s->length = fabsf(draw_within(2.0f));
        s->lean = 0.5f; s->high = how & 4 ? 2.0f : 8.0f; s->most = how & 8 ? 1.0f : 0.75f; s->shown = 0xFF;
        F5_PTR_SET(s->prims.polys, void, s->faces); s->prims.numPolys = 4;
        draw_point(e, 256.0f); pose_set_euler(&on[i], e[0], e[1], e[2]);
        draw_point(&on[i].pos.x, 8.0f);
        on[i].pos.y = World_GetHeight(on[i].pos.x, on[i].pos.z, NULL, NULL) - fabsf(draw_within(4.0f));
        if ((how & 0x30) == 0) {
            /* One that lies where it is. */
            s->node.local[9] = on[i].pos.x; s->node.local[11] = on[i].pos.z;
            s->node.local[10] = World_GetHeight(on[i].pos.x, on[i].pos.z, NULL, NULL);
            shadow_project_grid_verts((Vec3f *)&s->node.local[9], s, &on[i], 0.5f, 0.5f);
            fold_all(&s->spots[0].x, 27);
        }
        s->obj.numVerts = (how & 0x30) == 0;
    }
    draw_lens(&view, 8.0f);
    for (tick = 0; tick < 10; tick++) {
        f32 at[3];
        g_RenderFrameCount = tick;
        draw_point(at, 16.0f); at[1] = World_GetHeight(at[0], at[2], NULL, NULL) - fabsf(draw_within(4.0f));
        memcpy(&eye_camera.view.m[9], at, 12);
        for (i = 0; i < 6; i++) {
            ShadowMesh *s = &all[i];
            f32 by[3];
            draw_point(by, 0.5f);
            on[i].pos.x += by[0]; on[i].pos.y += by[1]; on[i].pos.z += by[2];
            list = NULL;
            shadow_mesh_submit(&list, &view, s->obj.numVerts ? NULL : &on[i], s);
            fold(list != NULL); fold((u16)s->wait | (u32)(u16)s->shown << 16);
            if (list == NULL) continue;
            fold(s->faces[3].rgba[3]); fold_all(&s->node.local[9], 3); fold_all(&s->spots[0].x, 27);
        }
    }
}
