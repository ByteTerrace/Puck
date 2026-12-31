/* What the original draws and with what: smoke, textures, models, trails and shine. The renderer writes command lists
 * for the graphics processor of the console. [walk] reads them back into triangles with all that holds for each, so the
 * port is compared with what is drawn and not with how the console is told. */

/* ---- Smoke, sparks and dust. */
typedef struct { f32 radius; Vec3f pos, vel; f32 speedVar; Vec3f dir, side; f32 spawnRadius; s16 spreadDir, spreadSide;
    f32 rate, rateVar, rateDecay, life, lifeVar, drag, alphaScale, alphaDecay; F5_PTR_CELL(void) childHandler;
    F5_PTR_CELL(u16) frames; F5_PTR_CELL(Color4) colors; u8 numFrames, numColors; u16 fixedFrameSpeed, sizeStart, sizeEnd,
    maxParticles; u32 meshFlags; u16 flags; } SprayOrder;
typedef struct { SprayOrder order; ModelNode node; HalObject obj; f32 owed, time; u16 particles; F5_PTR_CELL(void) forces[3];
    u16 attachLink; Vec3f attachOffset, vel; f32 velInherit; u8 dead; } SprayVars;
typedef struct { Vec3f pos, accel; f32 radiusSq, strength; u8 isPoint; } Force;
typedef struct Sprite { F5_PTR_CELL(struct Sprite) next, prev; s16 pos[3]; u16 pad0E, flags, material; s16 dir[3]; u16 pad1A;
    f32 angle, width, height; s16 pivotX, pivotY; Color4 rgba; } Sprite;
u16 g_particleFreeHead, g_PlayerTargetObjId[1];
F5_PTR_CELL(void) particle_pool;
F5_PTR_CELL(u8) particle_colors;
F5_PTR_CELL(void) g_ParticleSprites;
static u8 spray_file[0x300];
void *tex_load_pack(void *a, s32 b, s32 c, s32 d, s32 e) { return spray_file; }
void *asset_load_file(void *name) { return spray_file; }
void heap_free(void *p) { }
void List_Free(u16 list) { }
static ObjFrame hung_on;
static int is_there;
u16 Ref_GetId(u16 ref) { return is_there ? 1 : 0xFFFF; }
ObjFrame *Obj_GetFrame(u16 id) { return &hung_on; }
u16 Obj_MakeRef(s32 a, u16 b) { return 1; }
u8 k_str_part_spr[1], k_str_part_pal[1];
s32 next_free_obj;
u16 g_ObjListMisc[4];
extern void particles_init(void), Rand_Seed(u32);
extern s32 actor_particle_emitter_handler(GameObj *, u16, void *);
static u16 (*creating)(void *, void *);
u16 actor_create(void *a, void *b, s32 c, s32 d) { return creating(a, b); }
s32 actor_send_msg(u16, u32, void *);

static void draw_lens(HalView *v, f32 at) {
    f32 place[3], turn[3];
    memset(v, 0, sizeof *v);
    draw_point(place, at); draw_point(turn, 256.0f);
    Mtx_FromPosEuler(v->matrix, place, turn);
    v->fovDeg = draw_within(16.0f) + 50.0f;
    v->zNear = 0.25f;
    v->zFar = 32.0f + draw_within(16.0f);
    v->width = 320; v->height = 240; v->centerX = 160; v->centerY = 120;
    coldtbl_ptr.width = 320; coldtbl_ptr.height = 240; coldtbl_ptr.modeHeight = 240;
    coldtbl_ptr.aspect = 1.0f + draw_within(0.25f);
}

static void sprays(void) {
    static u16 pictures[256];
    static Color4 inks[256];
    static Force forces[2];
    SprayOrder o;
    SprayVars *v;
    GameObj obj;
    HalView view;
    DrawMsgArgs args;
    f32 p[3], e[3];
    u32 kind = draw(), how = draw();
    int i, k, round, count;
    memset(heap, 0, heap_used);
    heap_used = 0;
    memset(&o, 0, sizeof o); memset(&obj, 0, sizeof obj); memset(&args, 0, sizeof args);
    particles_init();
    Rand_Seed(draw() | 1);
    for (i = 0; i < 256; i++) { u32 c = draw(); pictures[i] = i; inks[i].r = c; inks[i].g = c >> 8; inks[i].b = c >> 16; inks[i].a = c >> 24; }
    o.radius = fabsf(draw_within(8.0f));
    draw_point(&o.pos.x, 8.0f); draw_point(&o.vel.x, 4.0f);
    o.speedVar = kind & 1 ? fabsf(draw_within(2.0f)) : 0.0f;
    draw_point(e, 256.0f); Mtx_FromPosEuler((f32 *)&view.matrix, p, e);
    for (i = 0; i < 3; i++) { (&o.dir.x)[i] = view.matrix[i * 3 + 2]; (&o.side.x)[i] = view.matrix[i * 3]; }
    o.spawnRadius = kind & 2 ? fabsf(draw_within(2.0f)) : 0.0f;
    o.spreadDir = kind & 4 ? 1 + (how & 255) : 0;
    o.spreadSide = kind & 8 ? 1 + ((how >> 8) & 255) : 0;
    o.rate = fabsf(draw_within(64.0f));
    o.rateVar = kind & 0x10 ? fabsf(draw_within(16.0f)) : 0.0f;
    o.rateDecay = kind & 0x20 ? draw_within(8.0f) : 0.0f;
    o.life = fabsf(draw_within(4.0f));
    o.lifeVar = kind & 0x40 ? fabsf(draw_within(2.0f)) : 0.0f;
    o.drag = kind & 0x80 ? fabsf(draw_within(0.5f)) : 0.0f;
    F5_PTR_SET(o.frames, u16, pictures);
    F5_PTR_SET(o.colors, Color4, inks);
    o.numFrames = (kind >> 8) & 15;
    o.numColors = (kind >> 12) & 15;
    o.fixedFrameSpeed = (how >> 16) & 0xFFF;
    o.sizeStart = 1 + ((kind >> 16) & 255);
    o.sizeEnd = kind & 0x1000000 ? (kind >> 17) & 127 : 0;
    o.maxParticles = kind & 0x6000000 ? 0 : 1 + ((how >> 28) & 15);
    o.flags = (kind >> 27) & 0x1B;
    if (kind & 0x100) o.flags |= 0x20;
    F5_PTR_SET(args.view, HalView, &view);
    actor_particle_emitter_handler(&obj, MSG_CREATE, &o);
    v = F5_PTR_GET(obj.data, SprayVars);
    count = (how >> 24) % 3;
    for (i = 0; i < count; i++) {
        u32 what = draw();
        draw_point(&forces[i].pos.x, 8.0f); draw_point(&forces[i].accel.x, 4.0f);
        forces[i].radiusSq = fabsf(draw_within(256.0f));
        forces[i].strength = draw_within(16.0f);
        forces[i].isPoint = what & 1;
        F5_PTR_SET(v->forces[i], Force, &forces[i]);
        F5_PTR_SET(v->forces[i + 1], Force, NULL);
    }
    is_there = 1;
    if (kind & 0x200) { v->attachLink = 1; draw_point(&v->attachOffset.x, 2.0f); v->velInherit = draw_within(1.0f); }
    draw_point(e, 256.0f);
    pose_set_euler(&hung_on, e[0], e[1], e[2]);
    hung_on.pos = o.pos;
    for (round = 0; round < 8; round++) {
        f32 time = fabsf(draw_within(0.5f));
        Sprite *s;
        u32 what = draw();
        draw_lens(&view, 8.0f);
        F5_PTR_SET(view.root, void, NULL);
        draw_point(e, 2.0f);
        hung_on.pos.x += e[0]; hung_on.pos.y += e[1]; hung_on.pos.z += e[2];
        if ((what & 0x1F00) == 0) is_there = 0;
        is_over = 0;
        actor_particle_emitter_handler(&obj, MSG_UPDATE, &time);
        fold(is_over);
        if (is_over || (what & 0xF) == 0) break;
        if ((what & 0x30) == 0) actor_particle_emitter_handler(&obj, MSG_UPDATE, &time);
        actor_particle_emitter_handler(&obj, MSG_DRAW, &args);
        fold_all(&v->order.pos.x, 3); fold_float(v->order.rate); fold_float(v->owed);
        fold(v->dead | (F5_PTR_GET(view.root, void) != NULL) << 1 | (u32)g_particleFreeHead << 16);
        /* The list of what is drawn is that of the grains the other way round. */
        s = F5_PTR_GET(v->obj.prims, Sprite);
        while (s != NULL && F5_PTR_GET(s->next, Sprite) != NULL) s = F5_PTR_GET(s->next, Sprite);
        for (; s != NULL; s = F5_PTR_GET(s->prev, Sprite)) {
            fold((u16)s->pos[0] | (u32)(u16)s->pos[1] << 16); fold((u16)s->pos[2] | (u32)s->flags << 16);
            fold(s->material); fold_float(s->width);
            if (s->flags & 0x200) fold(s->rgba.r | s->rgba.g << 8 | s->rgba.b << 16 | (u32)s->rgba.a << 24);
        }
    }
    actor_particle_emitter_handler(&obj, MSG_DESTROY, NULL);
    fold(g_particleFreeHead);
}

/* ---- The renderer with what it needs around it. Tables that only the cartridge has hold their own index here, so what
 * the original looks up shows in its commands. */
typedef struct { u32 w0, w1; } Pair;
typedef struct Chunk { F5_PTR_CELL(struct Chunk) next, prev; Pair pairs[32]; } Chunk;
typedef struct { u16 flags; u8 mipCount, alphaShift; Color4 colorKey; u16 w, h, size, pal; F5_PTR_CELL(u8) ptr; char name[16]; } TextureRecord;
typedef struct { F5_PTR_CELL(Pair) dl; F5_PTR_CELL(void) buf; u8 count; } PairBatch;
typedef struct { F5_PTR_CELL(u32) list; u8 count; } PatchQueue;
typedef struct { u16 idx, stamp; } CacheSlot;
typedef struct { u16 solidStart, solidEnd, hook2Start, hook2End, hook1Start, hook1End; } ViewRange;
typedef struct { F5_PTR_CELL(void) next, dl, mat, obj; u8 onlyTrans; } SeeThroughEntry;
#define CHUNKS 8192
#define TEXTURES 24
#define PICTURE_ROOM (1 << 17)
static Chunk chunks[CHUNKS];
Pair pair_table[512], rsp_othermode_template_words_a[64], rsp_othermode_template_words_b[64];
u8 tex_subdl_cmd_writer_table[128];
u32 render_state_operand_sel_tbl_a[7], render_state_operand_sel_tbl_b[7];
struct { f32 amb, diff, spec; u8 shine, pad[3]; } k_dl_default_mat_color = { 0.5f, 1.0f, 0.0f, 8 };
s32 g_dl_parity_chunk_tails[2], stamp_tag_cursor_a, stamp_tag_cursor_b, g_dl_stamp_sort_pool[1 << 14], child_link_frame_count, dl_segment_count, frame_seg_counter;
s32 g_vi_frame_start_timestamp, g_dl_frame_cpu_ticks;
u16 g_dl_uncache_slot_count, vtx_cache_gen_w = 1, g_dl_fb_patch_cmd_count, g_dl_segment_stack_count, g_dl_cached_obj_patch_count, g_dl_renderer_table_cursor_lo, inst_rec_count, palette_entry_count_h, rec_edge_hi_a, rec_span_hi_b;
s16 rec_edge_lo_a, rec_span_lo_b;
u8 g_coldtbl_clear_pass_en, g_vi_frame_record_count, tex_state_id_edc, dl_tex_blend_mode, g_dl_view_inv_mtx[48], k_dl_identity_rsp_mtx[64], g_dl_stamp_gen_tag = 1, g_dl_vtx_slot_hash_tbl[0x1000];
f32 g_dl_prim_depth_word, g_dl_cam_near_z, g_dl_persp_z_coef, g_dl_persp_z_bias, g_dl_cam_far_z;
Mat3x4 g_dl_node_inv_mtx;
F5_PTR_CELL(void) g_dl_cur_draw_obj, g_dl_segment_light_list, dl_arena_freelist_pp, dl_capacity_watermark, dl_cursor_snapshot, dl_cursor_snapshot_w, dl_write_cursor_ptr;
F5_PTR_CELL(void) g_dl_fb_patch_cmd_ptrs[16], dl_segment_addr_stack[16], dl_renderer_table[16], g_dl_cached_obj_patch_ptrs[256], g_dl_col_chunk_heads[2], g_dl_vtx_chunk_heads[2], g_dl_parity_chunk_heads[2], g_dl_patch_chunk_heads[2], g_dl_poly_chunk_heads[2];
F5_PTR_CELL(void) g_dl_cur_col_chunk_head_ptr, g_dl_cur_vtx_chunk_head_ptr, g_dl_cur_patch_chunk_head_ptr, g_dl_cur_poly_chunk_head_ptr, g_dl_lane_head_ptr_slots, g_dl_lane_tail_ptr_slots, g_dl_mat_name_table, g_dl_mat_props_table, ring_write_cursor, texmat_table, ushort_tbl_p;
F5_PTR_CELL(void) ci_palette_rewind_cur, texel_rewind_cur, palette_table, inst_entry_ptrs, inst_rec_tbl, inst_node_pool_pp, inst_node_freelist_pp, g_dl_xlu_sprite_draw_nodes[16];
SeeThroughEntry child_link_walk_entries[512];
struct { F5_PTR_CELL(void) dl, mat, obj; } g_dl_seg_records[512];
F5_PTR_CELL(void) g_dl_seg_buckets[4][0x60];
ViewRange dl_seg_record_table[8];
CacheSlot dl_vertex_slot_hash_hash_entries[256];
PairBatch g_dl_col_batch, g_dl_vtx_batch;
PatchQueue g_dl_patch_batch, g_dl_poly_batch;
struct { F5_PTR_CELL(void) heads[0x400]; u8 stamps[0x400]; } g_dl_depth_sort_buckets;
struct { F5_PTR_CELL(void) heads; F5_PTR_CELL(u8) stamps; } g_dl_tex_sort_buckets;
u32 g_dl_light_slot_flags[32], g_dl_renderer_table_cursor, stamp_index;
/* These lie within the first one, as build.sh says. */
extern u32 render_state_cmd_operand_a, render_state_cmd_operand_b, commit_generation_counter;
extern u8 g_coldtbl_tex_state_alt_flag;
u8 g_dl_uncache_slots[0x40 * 32];
Chunk k_dl_frame_init_subdl = { { 0 }, { 0 }, { { 0xB8000000, 0 } } };
F5_PTR_CELL(void) dummy_start;
void vi_mutex_acquire(void) { }
void pc_audit_note_oob_material(const char *site, u32 idx, u32 cap) { fprintf(stderr, "%s: %u of %u\n", site, idx, cap); abort(); }
extern void coldtbl_init(u16, u16);
extern u16 hal_MaterialCreateAuto(HalMaterial *, HalTexInfo *, u8), hal_TexGetPalette(u16);
extern Pair *dl_chunk_new(void), *rsp_render_state_block_build(Pair *, u32, u8 *, u8 *);
extern void bucket_dl_emit(u16, s32, s32, u8 *, u8 *), material_stamp_pair_emit(u16, s32, s32, u8 *);
extern s32 ring_cursor_zeroer(void), hob_tex_downsample_half(HalTexInfo *);
static u8 *picture_room, *palette_room;
/* The light on corners is kept at two fixed places, one of which the rest of the original knows by name. */
#define KEPT_LIGHT 0x80105000l
extern void __real_hal_ShadePolyVertsAsm(void *, void *, void *, void *, u32, void *, void *, void *);
void __wrap_hal_ShadePolyVertsAsm(void *a, void *b, void *c, void *d, u32 e, void *f, void *g, void *h) {
    void *bits = (void *)(KEPT_LIGHT + 0xEF0);
    memcpy(bits, g_dl_light_slot_flags, 128);
    __real_hal_ShadePolyVertsAsm(a, b, c, d, e, f, g, h);
    memcpy(g_dl_light_slot_flags, bits, 128);
}
static s32 rings[2][16 * 256];

static void set_tables(void) {
    int i;
    for (i = 0; i < 512; i++) { pair_table[i].w0 = 0xFC000000u | i; pair_table[i].w1 = 1; }
    for (i = 0; i < 64; i++) {
        rsp_othermode_template_words_a[i].w0 = 0x2000 | i << 16; rsp_othermode_template_words_a[i].w1 = 0x40;
        rsp_othermode_template_words_b[i].w0 = 0x2000 | (i | 0x80) << 16; rsp_othermode_template_words_b[i].w1 = 0x40;
    }
    for (i = 0; i < 7; i++) { render_state_operand_sel_tbl_a[i] = i + 1; render_state_operand_sel_tbl_b[i] = (i + 1) << 4; }
    for (i = 0; i < 128; i++) tex_subdl_cmd_writer_table[i] = 1 + ((i * 7 >> 3) & 1);
    if (picture_room == NULL) {
        mmap((void *)KEPT_LIGHT, 0x18000, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED, -1, 0);
        /* What a palette is made of is told from the number of one by its address. */
        picture_room = mmap((void *)0x80400000l, PICTURE_ROOM * 2, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED, -1, 0);
    }
    palette_room = picture_room + PICTURE_ROOM;
}
static void set_renderer(void) {
    int i;
    memset(heap, 0, heap_used);
    heap_used = 0;
    set_tables();
    for (i = 0; i < CHUNKS; i++) {
        F5_PTR_SET(chunks[i].next, Chunk, i + 1 < CHUNKS ? &chunks[i + 1] : NULL);
        F5_PTR_SET(chunks[i].prev, Chunk, i ? &chunks[i - 1] : NULL);
    }
    F5_PTR_SET(dl_arena_freelist_pp, void, chunks);
    memset(g_dl_parity_chunk_heads, 0, sizeof g_dl_parity_chunk_heads); memset(g_dl_vtx_chunk_heads, 0, sizeof g_dl_vtx_chunk_heads);
    memset(g_dl_col_chunk_heads, 0, sizeof g_dl_col_chunk_heads); memset(g_dl_patch_chunk_heads, 0, sizeof g_dl_patch_chunk_heads);
    memset(g_dl_poly_chunk_heads, 0, sizeof g_dl_poly_chunk_heads);
    memset(&coldtbl_ptr, 0, sizeof coldtbl_ptr);
    coldtbl_ptr.width = 320; coldtbl_ptr.height = 240; coldtbl_ptr.modeHeight = 240; coldtbl_ptr.aspect = 1.0f;
    coldtbl_ptr.bpp = 16;
    coldtbl_ptr.mtxBufBase = (s32)(u32)(picture_room + 0x8000); coldtbl_ptr.mtxBufEnd = (s32)(u32)palette_room;
    coldtbl_ptr.maxMat = 64;
    coldtbl_ptr.texBuckets = (TEXTURES + 1) * 2;
    coldtbl_ptr.sortPoolScale = 16;
    coldtbl_ptr.mtxRingAddrs[0] = (s32)(u32)rings[0]; coldtbl_ptr.mtxRingAddrs[1] = (s32)(u32)rings[1];
    F5_PTR_SET(g_dl_tex_sort_buckets.heads, void, heap_alloc(coldtbl_ptr.texBuckets * 4, 0));
    F5_PTR_SET(g_dl_tex_sort_buckets.stamps, u8, heap_alloc(coldtbl_ptr.texBuckets, 0));
    F5_PTR_SET(texmat_table, void, heap_alloc(64 * 4, 0));
    F5_PTR_SET(g_dl_mat_props_table, void, heap_alloc(64 * 16, 0));
    coldtbl_init(TEXTURES, 32);
    memset(&g_dl_depth_sort_buckets, 0, sizeof g_dl_depth_sort_buckets);
    stamp_tag_cursor_a = stamp_tag_cursor_b = 0;
    render_state_cmd_operand_a = 8; render_state_cmd_operand_b = 0x80;
    commit_generation_counter = 1;
    ring_cursor_zeroer();
}

/* What holds for the next triangle. */
typedef struct { u32 low, high, vertices; int is_set; } Tile8;
static struct Now {
    u32 geometry, high, blend, cycle, alpha, source, lod, reads, mix, mix_low, texture, scale[4], ink, depth, fog[3], tint, frame, stream;
    u32 image, tile_from[8], tile[8][2], tile_size[8][2], palette;
    s16 (*places)[4]; Color4 *colours;
    int has_ink, has_depth;
} now;
static void take_triangle(const Pair *p, int is_square);
static void take_sprite(const Pair *p);
static int walked;

static void walk(u32 at, int depth) {
    Chunk *c = (Chunk *)(uintptr_t)at;
    Pair *p;
    if (depth > 8) abort();
    /* A list for a texture that is called again is called 8 bytes before its beginning, where the console reads what is
     * no command first. */
    if ((at - (u32)(uintptr_t)chunks) % sizeof(Chunk) == sizeof(Chunk) - 8) c = (Chunk *)(uintptr_t)(at + 8);
    p = c->pairs;
    for (;;) {
        u32 w0, w1;
        if (p == c->pairs + 32) { c = F5_PTR_GET(c->next, Chunk); p = c->pairs; }
        w0 = p->w0; w1 = p->w1;
        if (++walked > 1000000) abort();
        switch (w0 >> 24) {
        case 0x00: case 0xE6: case 0xE7: case 0xE8: case 0xED: case 0xFE: case 0xFF: break;
        case 0x01: if (w0 == 0x01020040) now.frame = w1; else if (w0 != 0x01030040) abort(); break;
        case 0x02: now.colours = (Color4 *)(uintptr_t)w1; break;
        case 0x03: if (w0 == 0x03820000) memcpy(now.scale, p + 1, 16); p += 2; break;
        case 0x04: now.places = (void *)(uintptr_t)w1; break;
        case 0x06: walk(w1, depth + 1); break;
        case 0xB4: case 0xBF: take_triangle(p, w0 >> 24 == 0xB4); p += w0 & 2 ? 3 : 1; break;
        case 0xB5: c = F5_PTR_GET(c->next, Chunk); p = c->pairs - 1; break;
        case 0xB6: now.geometry &= ~w1; break;
        case 0xB7: now.geometry |= w1; break;
        case 0xB8: return;
        case 0xB9:
            if (w0 == 0xB9000002) now.alpha = w1;
            else if (w0 == 0xB9000201) now.source = w1;
            else if (w0 == 0xB900031D) now.blend = w1;
            else abort();
            break;
        case 0xBA:
            if (w0 == 0xBA001402) now.cycle = w1;
            else if (w0 == 0xBA001001) now.lod = w1;
            else if (w0 == 0xBA000E02) now.reads = w1;
            else abort();
            break;
        case 0xBB: now.texture = w0; break;
        case 0xBC:
            if (w0 == 0xBC000008) now.fog[0] = w1;
            else if (w0 == 0xBC00000A) now.fog[1] = w1;
            break;
        case 0xBD: take_sprite(p); p += 2; break;
        case 0xBE: now.high = w1; p += 1; break;
        case 0xEE: now.depth = w1; now.has_depth = 1; break;
        case 0xF0: now.palette = now.image; break;
        case 0xF2: { int t = w1 >> 24 & 7; now.tile_size[t][0] = w0; now.tile_size[t][1] = w1; break; }
        case 0xF3: break;
        case 0xF5: { int t = w1 >> 24 & 7; now.tile[t][0] = w0; now.tile[t][1] = w1; if (t != 7) now.tile_from[t] = now.image; break; }
        case 0xF8: now.tint = w1; break;
        case 0xFA: now.ink = w1; now.has_ink = 1; break;
        case 0xFC: now.mix = w0 & 0xFFFFFF; now.mix_low = w1; break;
        case 0xFD: now.image = w1; break;
        default: fprintf(stderr, "command %08x %08x\n", w0, w1); abort();
        }
        p++;
    }
}
/* All that holds, without what only a texture needs where there is none. */
static void fold_now(int fully) {
    int has_texture = now.mix_low == 1, k, i;
    fold(now.geometry & 0x13201);
    fold(now.high); fold(now.blend); fold(now.cycle | now.alpha | now.source << 1);
    fold(has_texture ? now.mix : now.mix_low == 0xFFFE793C ? 0x1000 : now.mix_low == 0xFFFE7638 ? 0x1001 : 0x1002);
    if (!has_texture) return;
    fold(now.lod | now.reads | (now.texture & 0xFFFF));
    fold(now.scale[0]); fold(now.scale[2]);
    if (now.scale[0] != now.scale[1] || now.scale[2] != now.scale[3]) abort();
    if (!fully) {
        TextureRecord *r = F5_PTR_GET(inst_rec_tbl, TextureRecord);
        for (k = 0; k < TEXTURES; k++) if (r[k].flags && F5_PTR_ADDR(F5_PTR_GET(r[k].ptr, u8)) == now.tile_from[0]) break;
        fold(k);
    }
}
static u32 frame_of(u32 at) {
    if (at == (u32)(uintptr_t)k_dl_identity_rsp_mtx) return 0xFFFF;
    return (at - (u32)(uintptr_t)rings[0]) / 64;
}
static void fold_place(const s16 *v) { fold((u16)v[0] | (u32)(u16)v[1] << 16); fold((u16)v[2]); }
static void take_triangle(const Pair *p, int is_square) {
    u32 at[4] = { p->w1 >> 16 & 255, p->w1 >> 8 & 255, p->w1 & 255, p->w1 >> 24 }, inks = p[1].w0;
    const u8 *which = (const u8 *)&inks;
    int i, n = is_square ? 4 : 3, is_sprite = now.mix_low == 1 && (now.mix & 0x100);
    if (!is_square && at[0] != at[3]) abort();
    fold(is_square ? 4 : 3); fold_now(0); fold(frame_of(now.frame));
    fold(now.has_ink); if (now.has_ink) fold(now.ink);
    now.has_ink = 0;
    if (now.source) fold(now.depth);
    for (i = 0; i < n; i++) {
        fold_place(now.places[at[i] / 5]);
        if (!is_sprite) { Color4 c = now.colours[which[(i + 1) & 3] / 4]; fold(c.r | c.g << 8 | c.b << 16 | (u32)c.a << 24); }
        if (p->w0 & 2) fold(i & 1 ? p[2 + i / 2].w1 : p[2 + i / 2].w0);
    }
}
static void take_sprite(const Pair *p) {
    fold(1); fold_now(0); fold(frame_of(now.frame));
    fold_place(now.places[(p->w0 >> 8 & 255) / 5]);
    fold(p->w0 & 7); fold(p->w1); fold(p[1].w0); fold(p[1].w1); fold(p[2].w0);
}

/* ---- Textures: what the console reads of one at a place, through the tile that a command sets. */
static u32 wide16(u32 c) {
    u32 r = c >> 11 & 31, g = c >> 6 & 31, b = c >> 1 & 31;
    return (r << 3 | r >> 2) | (g << 3 | g >> 2) << 8 | (b << 3 | b >> 2) << 16 | (c & 1 ? 0xFF000000u : 0);
}
/* Where a side doesn't repeat, the smaller levels get a mask of -1, so the console reads on behind the border there. That
 * can't be asked here, and the port stays at the border as in the first level. */
static u32 at_side(s32 x, u32 mask, u32 mirrors, u32 last) {
    if (mask == 0 || mask > 10) return x < 0 ? 0 : x > (s32)last ? last : x;
    if (mirrors && (x >> mask) & 1) x = ~x;
    return x & ((1 << mask) - 1);
}
static u32 texel_at(int t, s32 s, s32 r) {
    u32 a = now.tile[t][0], b = now.tile[t][1], form = a >> 21 & 7, size = a >> 19 & 3, line = (a >> 9 & 511) * 8;
    const u8 *from = (const u8 *)(uintptr_t)now.tile_from[t], *p;
    u32 x = at_side(s, b >> 4 & 15, b >> 8 & 1, (now.tile_size[t][1] >> 12 & 0xFFF) / 4);
    u32 y = at_side(r, b >> 14 & 15, b >> 18 & 1, (now.tile_size[t][1] & 0xFFF) / 4), n;
    const u16 *palette = (const u16 *)(uintptr_t)now.palette;
    if (size == 3) {
        p = from + y * line * 2 + ((x ^ (y & 1) * 2) * 4);
        return p[0] | p[1] << 8 | p[2] << 16 | (u32)p[3] << 24;
    }
    p = from + y * line;
    if (size == 2) {
        p += (x ^ (y & 1) * 2) * 2;
        if (form == 3) return p[0] * 0x10101u | (u32)p[1] << 24;
        return wide16(p[0] << 8 | p[1]);
    }
    if (size == 1) n = p[x ^ (y & 1) * 4]; else { n = p[(x >> 1) ^ (y & 1) * 4]; n = x & 1 ? n & 15 : n >> 4; }
    if (form == 2) { n = palette[n]; return wide16((n >> 8 | n << 8) & 0xFFFF); }
    if (form == 3) return (n >> 4) * 0x111111u | (u32)((n & 15) * 17) << 24;
    return size == 0 ? n * 0x11111111u : n * 0x01010101u;
}
static u8 *picture_at;
/* A texture of any kind that the game uses, where its own reading and writing of one agree: with the colour that is seen through, or an alpha of its own, or none. */
static u16 draw_texture(u32 number, HalTexInfo *t, u16 *material) {
    static char names[64][16];
    u32 kind = draw(), how = draw();
    HalMaterial m;
    int i, k, bytes, w = 4 << (kind & 3), h = 4 << ((kind >> 2) & 3), form = (kind >> 4) % 6, levels = 1;
    u16 flags = form;
    memset(t, 0, sizeof *t);
    if ((kind >> 8) % 3 == 1) flags |= 0x8000;
    if ((kind >> 8) % 3 == 2) flags |= 0x4000;
    if ((form == 4 || form == 5) && (kind & 0x10000)) flags = form | 0x2000;
    if (kind & 0x20000) flags |= 0x200;
    if (kind & 0x40000) flags |= 0x100;
    if (kind & 0x80000) flags |= 0x80;
    if (kind & 0x100000) flags |= 0x40;
    /* The second level of a picture with 32 bits is read from the middle of its first one, so there is none. */
    if (form != 3 && !(kind & 0x600000)) { levels = 1 + (how & 3); while ((w >> (levels - 1)) < 2 || (h >> (levels - 1)) < 2) levels--; }
    if (levels == 1 && form != 3 && !(flags & 0xC000) && (kind & 0x1800000) == 0) { flags |= kind & 0x2000000 ? 0x800 : 0x400; t->alphaPlaneShift = (how >> 2) & 1; }
    if (levels == 1 && (kind & 0xC000000) == 0) {
        if (form != 3 || (flags & 0xC000)) w -= (how >> 4) & 3;
        h -= (how >> 6) & 3;
        flags &= ~0xFC0;
    }
    bytes = form == 3 ? 4 : 2;
    for (k = 0; k < levels || (k == 1 && (flags & 0xC00)); k++) {
        F5_PTR_SET(t->mip[k], void, picture_at);
        for (i = 0; i < (w * h + 32) * bytes; i += 4) { u32 c = draw(); if ((how >> 8 & 3) == 0) c &= 0x07070707; memcpy(picture_at + i, &c, 4); }
        picture_at += i;
    }
    F5_PTR_SET(t->palette, void, palette_room + number * 0x400);
    if (form < 2) for (i = 0; i < (form ? 0x400 : 0x40); i += 4) { u32 c = draw(); memcpy(palette_room + number * 0x400 + i, &c, 4); }
    sprintf(names[number], "t%u", number);
    F5_PTR_SET(t->name, char, names[number]);
    t->width = w; t->height = h; t->mipCount = levels; t->flags = flags;
    t->colourKey = (how >> 10 & 3) == 0 ? 0 : draw() & 0x07070707;
    memset(&m, 0, sizeof m);
    m.flags = 1;
    *material = hal_MaterialCreateAuto(&m, t, 0);
    return flags;
}
extern u16 TexAnim_Add(const char *, s8, s8, f32, u16);
extern void TexAnim_Update(f32), TexAnim_ClearSlots(void);
struct { u16 word[5]; } g_texAnims[8];
s32 g_texAnimCount;
F5_PTR_CELL(void) tanim_tab;

static void fold_texture(void) {
    int t, s, r, last = (now.texture >> 11) & 7;
    fold_now(1);
    for (t = 0; t <= last || (t == 1 && now.tile[1][0]); t++) {
        int w = (now.tile_size[t][1] >> 12 & 0xFFF) / 4 + 1, h = (now.tile_size[t][1] & 0xFFF) / 4 + 1;
        fold(w | h << 8 | (now.tile[t][1] & 15) << 16 | (now.tile[t][1] >> 10 & 15) << 20);
        for (r = -3; r < h + 3; r++) for (s = -3; s < w + 3; s++) fold(texel_at(t, s, r));
    }
}
static void textures(void) {
    HalTexInfo t, small;
    u16 flags, material;
    u8 state = 0x7F, blend = 0xFF;
    u32 kind;
    int i, round;
    set_renderer();
    picture_at = picture_room;
    memset(&now, 0, sizeof now);
    flags = draw_texture(0, &t, &material);
    kind = draw();
    g_coldtbl_tex_state_alt_flag = kind & 1;
    TexAnim_ClearSlots();
    if ((flags & 15) < 2) TexAnim_Add("t0", kind >> 8 & 7, 2 + (kind >> 11 & 7), fabsf(draw_within(8.0f)), 1 + (kind >> 14 & 1));
    for (round = 0; round < 2; round++) {
        Pair *dl;
        u32 object = kind & 0x2F0000 & ~(round << 16), mode = kind >> 1 & 7;
        F5_PTR_SET(dl_write_cursor_ptr, Pair, dl_chunk_new());
        i = F5_PTR_ADDR(F5_PTR_GET(dl_write_cursor_ptr, Pair)) - 8;
        F5_PTR_SET(dl_write_cursor_ptr, Pair, rsp_render_state_block_build(F5_PTR_GET(dl_write_cursor_ptr, Pair), object, &blend, &state));
        if (round) material_stamp_pair_emit(material, object, mode & 4, &state);
        else bucket_dl_emit(material, object, mode & 4, &state, &blend);
        dl = F5_PTR_GET(dl_write_cursor_ptr, Pair);
        dl->w0 = 0xB8000000;
        memset(now.tile, 0, sizeof now.tile);
        walk(i, 0);
        fold_texture();
        TexAnim_Update(fabsf(draw_within(1.0f)));
    }
    /* Half the size, which the game makes of a picture with 24 bits where it is short of room. */
    memset(&small, 0, sizeof small);
    small.width = 4 << (kind >> 20 & 3); small.height = 4 << (kind >> 22 & 3); small.flags = 3;
    F5_PTR_SET(small.mip[0], void, picture_at);
    for (i = 0; i < small.width * small.height * 3 + 4; i += 4) { u32 c = draw(); memcpy(picture_at + i, &c, 4); }
    hob_tex_downsample_half(&small);
    fold(small.width | small.height << 16);
    for (i = 0; i < small.width * small.height; i++) fold(picture_at[i * 3] | picture_at[i * 3 + 1] << 8 | picture_at[i * 3 + 2] << 16);
}

/* ---- A scene: nodes that hang on each other, with models and sprites on them, in the light of lamps. */
typedef struct { F5_PTR_CELL(void) next, prev; u8 type; f32 pos[3], dir[3], r, g, b, radius, angle, here[9]; } ModelLamp;
extern u8 dl_segment_begin(HalView *);
extern s32 dl_frame_consume(void);
static void draw_model_lamp(ModelLamp *l) {
    u32 kind = draw();
    memset(l, 0, sizeof *l);
    l->type = kind % 3;
    draw_point(l->pos, 8.0f); draw_point(l->dir, 1.0f);
    l->r = fabsf(draw_within(1.0f)); l->g = fabsf(draw_within(1.0f)); l->b = fabsf(draw_within(1.0f));
    l->radius = kind & 0x300 ? fabsf(draw_within(8.0f)) + 1.0f : 0.0f;
}
static void draw_vectors(void *to, int count, f32 most, int is_exact) {
    int i, k;
    for (i = 0; i < count; i++) {
        f32 v[3];
        draw_point(v, most);
        if (is_exact) memcpy((f32 *)to + i * 3, v, 12);
        else for (k = 0; k < 3; k++) ((s16 *)to)[i * 4 + k] = (s16)(s32)(v[k] * 256.0f);
    }
}
static u32 draw_rules(void) {
    u32 r = draw() & 0x31FF8003 & ~0x800000;
    u32 more = draw();
    r = (r & ~0x01C00000) | ((more & 7) > 4 ? 0 : more & 7) << 22 | ((more >> 3 & 7) > 4 ? 0 : more >> 3 & 7) << 25;
    if (more & 0x100) r &= ~0x100000;
    return r;
}
static u32 *draw_faces(u32 *at, int count, const u16 *materials) {
    int i, k;
    for (i = 0; i < count; i++) {
        u32 how = draw(), marks = draw() & 0xFE, n = 3, points = draw(), normals = draw(), inks, places, size;
        if ((how & 0xF000) == 0) marks |= 0x100;
        inks = 7;
        places = 11;
        size = places + (how & 1 ? 8 : 4);
        at[0] = marks;
        at[1] = size << 24 | n << 18 | inks << 12 | 5 << 6 | places;
        at[2] = (u32)materials[how >> 4 & 7] << 16 | (how & 1);
        for (k = 0; k < 4; k++) {
            ((u16 *)(at + 3))[k] = (points >> (k * 8) & 255) % 12;
            ((u16 *)(at + 5))[k] = (normals >> (k * 8) & 255) % 8;
            at[7 + k] = draw();
        }
        for (k = 0; k < 8; k++) {
            if (how & 1) { f32 x = draw_within(4.0f); memcpy(at + 11 + k, &x, 4); }
            else ((s16 *)(at + 11))[k] = (s16)draw();
        }
        at += size;
    }
    return at;
}
#define NODES 5
#define MESHES 4
#define FLOCKS 2
static void scenes(void) {
    static HalTexInfo infos[4];
    static char names[4][4];
    static ModelLamp lamps[3], own[MESHES];
    static ModelNode nodes[NODES];
    static HalObject meshes[MESHES], flocks[FLOCKS], shared[NODES * 2];
    static HalMesh groups[MESHES][2];
    static f32 points[MESHES][12 * 3], normals[MESHES][8 * 3];
    static u32 faces[MESHES * 24 * 20];
    static Sprite sprites[FLOCKS][12];
    static struct { u32 words[4 * 2]; } dummy;
    HalView view;
    u16 materials[8];
    u32 kind, c, *at = faces;
    int i, k, used = 0;
    F5_PTR_CELL(ModelNode) root = { 0 };
    set_renderer();
    memset(&now, 0, sizeof now);
    memset(picture_room, 0, 0x8000);
    memset(nodes, 0, sizeof nodes); memset(meshes, 0, sizeof meshes); memset(flocks, 0, sizeof flocks);
    memset(shared, 0, sizeof shared); memset(sprites, 0, sizeof sprites);
    draw_lens(&view, 8.0f);
    kind = draw();
    g_coldtbl_tex_state_alt_flag = kind & 1;
    coldtbl_ptr.aaMode = (kind >> 1 & 255) % 3;
    c = draw();
    coldtbl_ptr.fogR = c; coldtbl_ptr.fogG = c >> 8; coldtbl_ptr.fogB = c >> 16;
    coldtbl_ptr.fogNear = fabsf(draw_within(16.0f)); coldtbl_ptr.fogFar = fabsf(draw_within(64.0f));
    for (i = 0; i < 4; i++) {
        u32 how = draw();
        int form = (how & 255) % 6;
        HalTexInfo *t = &infos[i];
        memset(t, 0, sizeof *t);
        for (k = 0; k < 4; k++) F5_PTR_SET(t->mip[k], void, picture_room);
        F5_PTR_SET(t->palette, void, palette_room);
        names[i][0] = 't'; names[i][1] = '0' + i;
        F5_PTR_SET(t->name, char, names[i]);
        t->width = 4 << (how >> 8 & 3); t->height = 4 << (how >> 10 & 3);
        t->mipCount = form != 3 && how & 0x1000 ? 2 : 1;
        t->flags = form | ((how >> 16) % 3 == 1 ? 0x8000 : (how >> 16) % 3 == 2 ? 0x4000 : 0);
        if (form >= 4 && how & 0x2000) t->flags = form | 0x2000;
        if (t->mipCount == 1 && form != 3 && !(t->flags & 0xC000) && how & 0x4000) t->flags |= 0x400;
    }
    for (i = 0; i < 8; i++) {
        u32 how = draw();
        HalMaterial m;
        memset(&m, 0, sizeof m);
        m.scaleU = fabsf(draw_within(1.0f)); m.scaleV = fabsf(draw_within(1.0f));
        { f32 shine = how & 0x300 ? 0.0f : fabsf(draw_within(1.0f)); memcpy(&m.blend, &shine, 4); }
        *(u8 *)&m.reserved10 = 1 + (how >> 16 & 63);
        m.flags = 3;
        if (i != 0 && (how & 7) < 2) { m.flags = 2; materials[i] = hal_MaterialCreateAuto(&m, NULL, 0); }
        else materials[i] = hal_MaterialCreateAuto(&m, &infos[how >> 4 & 3], 0);
    }
    for (i = 0; i < 3; i++) { draw_model_lamp(&lamps[i]); F5_PTR_SET(lamps[i].next, void, i < 2 ? &lamps[i + 1] : NULL); }
    F5_PTR_SET(view.lights, void, lamps);
    for (i = 0; i < MESHES; i++) {
        HalObject *m = &meshes[i];
        u32 how = draw();
        m->flags = draw_rules();
        m->fogDist = draw_within(16.0f);
        draw_vectors(points[i], 12, 4.0f, m->flags & 1);
        draw_vectors(normals[i], 8, 1.0f, m->flags & 2);
        F5_PTR_SET(m->verts, void, points[i]); F5_PTR_SET(m->normals, void, normals[i]);
        /* Two lists of faces, one after the other. */
        F5_PTR_SET(m->prims, void, &groups[i][0]);
        F5_PTR_SET(groups[i][0].next, HalMesh, &groups[i][1]); F5_PTR_SET(groups[i][1].next, HalMesh, NULL);
        for (k = 0; k < 2; k++) {
            groups[i][k].numPolys = how >> (k * 4) & 15;
            F5_PTR_SET(groups[i][k].polys, void, at);
            at = draw_faces(at, groups[i][k].numPolys, materials);
        }
        draw_model_lamp(&own[i]);
        if (how & 0x300) F5_PTR_SET(m->lights, void, NULL); else F5_PTR_SET(m->lights, void, &own[i]);
    }
    for (i = 0; i < FLOCKS; i++) {
        HalObject *f = &flocks[i];
        int count = 1 + (draw() & 255) % 12;
        f->flags = (draw_rules() & ~0x280003) | 0x40000000;
        for (k = 0; k < count; k++) {
            Sprite *s = &sprites[i][k];
            u32 how = draw(), more = draw();
            f32 v[3];
            draw_vectors(s->pos, 1, 8.0f, 0); draw_vectors(s->dir, 1, 1.0f, 0);
            s->flags = how & 0x1F03;
            if (how & 0x30000) s->flags &= ~3;
            if ((how & 0xC0000) == 0) s->dir[0] = s->dir[1] = s->dir[2] = 0;
            draw_point(v, 2.0f);
            s->angle = v[0] * 64.0f; s->width = fabsf(v[1]); s->height = fabsf(v[2]);
            s->pivotX = more >> 8 & 255; s->pivotY = more >> 16 & 255;
            { u16 m = materials[how >> 24 & 7]; if (!(F5_PTR_GET(texmat_table, u16)[m * 2] & 1)) m = materials[0]; s->material = m; }
            c = draw();
            s->rgba.r = c; s->rgba.g = c >> 8; s->rgba.b = c >> 16; s->rgba.a = c >> 24;
            F5_PTR_SET(s->next, Sprite, k + 1 < count ? s + 1 : NULL);
        }
        F5_PTR_SET(f->prims, void, sprites[i]);
    }
    for (i = 0; i < NODES; i++) {
        u32 how = draw();
        f32 turn[3], place[3], scale[3];
        int parent = (how & 255) % (i + 1);
        draw_point(place, 4.0f); draw_point(turn, 256.0f); draw_point(scale, 2.0f);
        Mtx_FromPosEuler(nodes[i].local, place, turn);
        if ((how & 0x300) == 0) matrix_scale_mul(nodes[i].local, scale[0], scale[1], scale[2]);
        /* On the node before it, or on none when it names itself. */
        if (parent == i) { F5_PTR_SET(nodes[i].next, ModelNode, F5_PTR_GET(root, ModelNode)); F5_PTR_SET(root, ModelNode, &nodes[i]); }
        else { F5_PTR_SET(nodes[i].next, ModelNode, F5_PTR_GET(nodes[parent].child, ModelNode)); F5_PTR_SET(nodes[parent].child, ModelNode, &nodes[i]); }
        for (k = 0; k < 2; k++) if (how >> (12 + k) & 1) {
            HalObject *o = &shared[used++];
            o->flags = 4;
            F5_PTR_SET(o->source, HalObject, &meshes[(how >> (16 + k * 4) & 15) % (MESHES - 1)]);
            F5_PTR_SET(o->next, HalObject, F5_PTR_GET(nodes[i].objects, HalObject));
            F5_PTR_SET(nodes[i].objects, HalObject, o);
        }
    }
    for (i = 0; i <= FLOCKS; i++) {
        HalObject *o = i == FLOCKS ? &meshes[MESHES - 1] : &flocks[i];
        k = draw() % NODES;
        F5_PTR_SET(o->next, HalObject, F5_PTR_GET(nodes[k].objects, HalObject));
        F5_PTR_SET(nodes[k].objects, HalObject, o);
    }
    F5_PTR_SET(view.root, void, F5_PTR_GET(root, ModelNode));
    if (!dl_segment_begin(&view)) abort();
    dl_frame_consume();
    F5_PTR_GET(dl_cursor_snapshot, Pair)->w0 = 0xB8000000;
    walked = 0;
    walk(F5_PTR_ADDR(F5_PTR_GET(dl_cursor_snapshot_w, Pair)) - 8, 0);
    fold(now.fog[0]); fold(now.fog[1]); fold(now.tint);
    /* The first of the frames is how the picture is projected. */
    for (i = 0; i < (F5_PTR_ADDR(F5_PTR_GET(ring_write_cursor, void)) - (u32)(uintptr_t)rings[0]) / 4; i++) fold(rings[0][i]);
}
