/* The original's own files, asked by draws.h. See README.md. */
#define _GNU_SOURCE
#include "types.h"
#include "rs_types.h"
#include "rs_math.h"
#include "rs_globals.h"
#include "rs_enums.h"
#include <math.h>
#include <stdlib.h>
#include <pthread.h>
#include <sys/mman.h>
#include "draws.h"

#define NUMBER(name) fold_float(name)

/* What the game has from its data. These values are this test's, but for the first, which has no other. */
u8 matrix_to_quat_nxt[4] = { 1, 2, 0, 0 };
struct { f32 fov, cot; } g_math_camera_fov_cache = { 0.0f, 0.0f };
Vec3f k_math_unit_diagonal = { 0.57735026f, 0.57735026f, 0.57735026f };
WorldMap world_hmap;
s32 g_WaterSampleLevel = -20;
HalCtx coldtbl_ptr;
Vec3 k_bbox_corner_signs[8] = {
    { -1, -1, -1 }, { 1, -1, -1 }, { 1, 1, -1 }, { -1, 1, -1 }, { -1, -1, 1 }, { 1, -1, 1 }, { 1, 1, 1 }, { -1, 1, 1 } };
u8 k_bbox_edge_indices[12][2] = {
    { 0, 1 }, { 1, 2 }, { 2, 3 }, { 3, 0 }, { 4, 5 }, { 5, 6 }, { 6, 7 }, { 7, 4 }, { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 } };
float __libm_qnan_f = __builtin_nanf("");

extern f32 __sinf(f32), __cosf(f32);
extern f32 math_scalar_util(f32), math_scalar_util_1(f32, f32), float_fmod_wrap(f32, f32), math_acos_via_asin_complement(f32);
extern void hal_MtxInverse(f32 *, f32 *), hal_MtxMul(const f32 *, const f32 *, f32 *);
extern void hal_MtxTransformPoint(const f32 *, const f32 *, f32 *), hal_MtxRotateVector(const f32 *, const f32 *, f32 *);
extern void hal_VecCross(f32 *, const f32 *, const f32 *);
extern void quat_rotate_vector(f32 *, f32 *, f32 *), matrix_to_quat(f32 *, f32 *), quat_slerp_step(f32 *, f32 *, f32, f32 *);
extern void vec3_add_inplace(f32 *, f32, f32, f32), matrix_scale_mul(f32 *, f32, f32, f32);
extern void sincos_rotate_buffer_scaled(f32 *, f32), rot_matrix_angle_neg_call(f32 *, f32), rot_matrix_angle_fill(f32 *, f32);
extern void sincos_rotate_buffer_apply(f32 *, f32), rot_matrix_angle_fill_b(f32 *, f32), hal_MtxSetRotZ(f32 *, f32);
extern void drive_trig_pair_step(f32 *, f32 *, f32), hal_QuatMul(f32 *, f32 *, f32 *), quat_to_matrix_convert(f32 *, f32 *);
extern f32 vec3_length(f32 *), hal_VecNormalize(f32 *), three_component_dot_product(f32 *, f32 *), hal_VecCross2D(f32 *, f32 *);
extern void mtx34_to_fixed_rsp(s16 *, f32 *);
extern void mtx43_decompose_pos_euler(f32 *, f32 *, f32 *), Mtx_FromPosEuler(f32 *, f32 *, f32 *), Euler_Lerp(f32 *, f32 *, f32, f32 *);
extern void Vec_SafeNormalize(f32 *), Vec_AddScaled(f32 *, f32 *, f32, f32 *), Vec3_Lerp(f32 *, f32 *, f32 *, f32);
extern void Mtx_SetEulerRot(f32 *, f32, f32, f32), mtx33_from_euler_deg(f32 *, f32, f32, f32);
extern f32 World_GetHeight(f32, f32, void *, WorldHit *), World_GetHeightEx(f32, f32, void *, WorldHit *);
extern s32 World_LineOfSight(Vec3f *, Vec3f *, void *, WorldHit *), World_GetSurfaceType(f32, f32, void *);

static void fold_all(const f32 *v, int n) { int i; for (i = 0; i < n; i++) fold_float(v[i]); }
static void draw_point(f32 *v, f32 most) { v[0] = draw_within(most); v[1] = draw_within(most); v[2] = draw_within(most); }

/* The operations of the processor itself. */
static void numbers(void) {
    float a = float_of(draw_any(0x3F800000u));
    float b = float_of(draw_any(bits_of(a)));
    volatile float x = a, y = b;
    uint32_t n = draw();
    fold(bits_of(a));
    fold(bits_of(b));
    fold_float(x + y); fold_float(x - y); fold_float(x * y); fold_float(x / y); fold_float(sqrtf(x));
    fold((x < y) | (x <= y) << 1 | (x > y) << 2 | (x >= y) << 3 | (x == y) << 4);
    fold_float((float)(int32_t)(n >> (n & 31)));
    fold((uint32_t)(int32_t)x);
    fold((uint32_t)(int32_t)(float)((int32_t)n * (1.0f / 65536.0f)));
}

static void long_numbers(void) {
    double a = double_of(draw_any_double(0x3FF0000000000000ull));
    double b = double_of(draw_any_double(bits_of_double(a)));
    volatile double x = a, y = b;
    volatile float s = float_of(draw_any(a != a ? 0x7FC00000u : bits_of((float)a)));
    fold_double(x + y); fold_double(x - y); fold_double(x * y); fold_double(x / y);
    fold((x < y) | (x > y) << 1);
    fold_float((float)x);
    fold_double((double)s);
    fold((uint32_t)(int32_t)x);
    fold_double((double)(int32_t)draw());
}

static void waves(void) {
    float a = float_of(draw_any(0x3F800000u));
    float b = draw_within(16.0f);
    float c = draw_within(65536.0f);
    fold_float(__sinf(a)); fold_float(__cosf(a));
    fold_float(__sinf(b)); fold_float(__cosf(b));
    fold_float(__sinf(c)); fold_float(__cosf(c));
}

static void frames(void) {
    f32 p[3], q[3], r[3], e[3], g[3], v[3], w[3];
    f32 m[12], n[12], o[12], a[4], b[4], c[4];
    s16 fixed[32];
    f32 t, d;
    int i;
    draw_point(p, 512.0f); draw_point(q, 512.0f); draw_point(r, 1.0f);
    draw_point(e, 256.0f); draw_point(g, 256.0f);
    t = draw_within(1.0f);
    d = draw_within(1024.0f);
    fold_float(math_scalar_util(r[0] * 1.0625f)); fold_float(math_acos_via_asin_complement(r[1]));
    fold_float(math_scalar_util_1(p[0], p[1])); fold_float(math_scalar_util_1(r[0], r[1] * 0.001f));
    fold_float(float_fmod_wrap(p[0], q[0]));
    Mtx_FromPosEuler(m, p, e); fold_all(m, 12);
    Mtx_SetEulerRot(n, e[0], e[1], e[2]); fold_all(n, 9);
    mtx33_from_euler_deg(n, g[0], g[1], g[2]); fold_all(n, 12);
    n[9] = q[0]; n[10] = q[1]; n[11] = q[2];
    hal_MtxMul(m, n, o); fold_all(o, 12);
    hal_MtxTransformPoint(o, r, v); fold_all(v, 3);
    hal_MtxRotateVector(o, q, v); fold_all(v, 3);
    hal_MtxInverse(n, o); fold_all(n, 12);
    mtx43_decompose_pos_euler(m, v, w); fold_all(v, 3); fold_all(w, 3);
    Euler_Lerp(e, g, t, v); fold_all(v, 3);
    sincos_rotate_buffer_apply(n, d); fold_all(n, 12);
    rot_matrix_angle_fill_b(n, d); fold_all(n, 12);
    hal_MtxSetRotZ(n, d); fold_all(n, 12);
    sincos_rotate_buffer_scaled(m, d); rot_matrix_angle_neg_call(m, e[0]); rot_matrix_angle_fill(m, e[1]);
    matrix_scale_mul(m, r[0], r[1], r[2]); fold_all(m, 12);
    drive_trig_pair_step(a, p, d); fold_all(a, 4);
    drive_trig_pair_step(b, r, e[2]); fold_all(b, 4);
    hal_QuatMul(a, b, c); fold_all(c, 4);
    quat_to_matrix_convert(c, n); fold_all(n, 12);
    matrix_to_quat(n, c); fold_all(c, 4);
    quat_rotate_vector(a, q, v); fold_all(v, 3);
    quat_slerp_step(a, b, t * 0.5f + 0.5f, c); fold_all(c, 4);
    quat_slerp_step(a, a, t, c); fold_all(c, 4);
    for (i = 0; i < 4; i++) b[i] = -a[i];
    quat_slerp_step(a, b, t, c); fold_all(c, 4);
    for (i = 0; i < 3; i++) n[9 + i] = r[i] * 100.0f;
    mtx34_to_fixed_rsp(fixed, n);
    for (i = 0; i < 32; i++) fold((u16)fixed[i]);
    fold_float(vec3_length(p)); fold_float(three_component_dot_product(p, q)); fold_float(hal_VecCross2D(p, q));
    hal_VecCross(v, p, q); fold_all(v, 3);
    hal_VecNormalize(v); fold_all(v, 3);
    for (i = 0; i < 3; i++) v[i] = r[i] * r[0] * 0.0001f;
    Vec_SafeNormalize(v); fold_all(v, 3);
    Vec_AddScaled(v, p, t, q); fold_all(v, 3);
    Vec3_Lerp(v, p, q, t); fold_all(v, 3);
}

/* ---- The ground: a landscape of this test's own. */
#define WIDE 48
#define DEEP 40
/* terrain_collision.c has the names of the two bytes the other way round, and world_load.c as here, which fits what
 * both do with them. */
typedef struct { u16 anim; u8 flags; s8 minH, maxH; s8 h[25]; } Tile;
static u16 cells[WIDE * DEEP + 2 * 1024];
static Tile tiles[WIDE * DEEP];

static uint32_t corner(uint32_t x, uint32_t z) {
    uint32_t h = x * 374761393u + z * 668265263u + 12345u;
    h = (h ^ (h >> 13)) * 1274126177u;
    return (h ^ (h >> 16)) & 255;
}
static uint32_t hills(uint32_t x, uint32_t z, uint32_t shift) {
    uint32_t n = 1u << shift, fx = x & (n - 1), fz = z & (n - 1), cx = x >> shift, cz = z >> shift;
    uint32_t sum = corner(cx, cz) * (n - fx) * (n - fz) + corner(cx + 1, cz) * fx * (n - fz)
        + corner(cx, cz + 1) * (n - fx) * fz + corner(cx + 1, cz + 1) * fx * fz;
    return sum >> (2 * shift);
}
static int height_of(uint32_t x, uint32_t z) {
    return (int)((hills(x, z, 5) * 5 + hills(x, z, 4) * 2 + hills(x, z, 2)) / 8) - 128;
}
static void make_ground(int rough) {
    uint32_t x, z;
    int i;
    begin_case(100 + rough, 0);
    for (z = 0; z < DEEP; z++) for (x = 0; x < WIDE; x++) {
        Tile *t = &tiles[z * WIDE + x];
        int most = -128, least = 127;
        t->anim = 0;
        t->flags = draw() & 0x18;
        for (i = 0; i < 25; i++) {
            int h = rough ? (int)(draw() & 255) - 128 : height_of(x * 4 + i % 5, z * 4 + i / 5);
            t->h[i] = h;
            if (h > most) most = h;
            if (h < least) least = h;
        }
        t->maxH = most;
        t->minH = least;
        cells[1024 + z * WIDE + x] = (z * WIDE + x) | (draw() & 0xE000);
    }
    F5_PTR_SET(world_hmap.tileGrid, u16, &cells[1024]);
    F5_PTR_SET(world_hmap.tiles, void, tiles);
    world_hmap.heightScale = 16.0f;
    /* The game compares a place from the corner of the map with maxX, which only goes for a map that begins at 0. */
    world_hmap.origin.x = world_hmap.minX = rough ? 0.0f : -50.0f;
    world_hmap.origin.y = 3.25f;
    world_hmap.origin.z = world_hmap.minZ = rough ? 0.0f : -30.5f;
    world_hmap.width = WIDE;
    world_hmap.height = DEEP;
    world_hmap.sizeX = 2.0f * WIDE;
    world_hmap.sizeZ = 2.0f * DEEP;
    world_hmap.maxX = world_hmap.minX + 2.0f * WIDE;
    world_hmap.maxZ = world_hmap.minZ + 2.0f * DEEP;
}
static void fold_hit(const WorldHit *h, int is_way) {
    fold_all(&h->pos.x, 3); fold_all(&h->normal.x, 3);
    if (is_way) { fold_float(h->frac); fold_float(h->dist); }
}
static void grounds(void) {
    Vec3f from, by;
    WorldHit hit;
    u32 kind = draw();
    from.x = draw_within(64.0f);
    from.z = draw_within(64.0f);
    if (kind & 1) { from.x = (f32)(s32)(from.x * 2.0f) * 0.5f; from.z = (f32)(s32)(from.z * 2.0f) * 0.5f; }
    fold_float(World_GetHeight(from.x, from.z, NULL, &hit)); fold_hit(&hit, 0);
    from.y = hit.pos.y + draw_within(8.0f);
    fold_float(World_GetHeightEx(from.x, from.z, NULL, &hit)); fold_hit(&hit, 0);
    by.x = from.x; by.z = from.z;
    if (from.x < world_hmap.minX || from.x >= world_hmap.maxX) by.x = 0.0f;
    if (from.z < world_hmap.minZ || from.z >= world_hmap.maxZ) by.z = 0.0f;
    fold(World_GetSurfaceType(by.x, by.z, NULL));
    draw_point(&by.x, (kind & 6) == 0 ? 64.0f : 8.0f);
    by.y *= 0.25f;
    if (kind & 8) by.x = 0.0f;
    if (kind & 16) by.z = 0.0f;
    { s32 is = World_LineOfSight(&from, &by, NULL, &hit); fold(is); if (is) fold_hit(&hit, 1); }
}

/* ---- What a camera sees. The tiles come from this stand-in for tile_cache.c, one after another, with the flags and the
 * place that the cache gives them; neither light nor water is worked out. World_InitMapNodes and the like stay out. */
typedef struct { u16 list[10], flags, index; s16 x, z; u16 anim, node; F5_PTR_CELL(void) next, prev; s16 px, py, pz, r; u8 lod[5];
    s8 shift; u16 morph[5]; u8 rest[0x100]; } SeenTile;
typedef struct { F5_PTR_CELL(void) prev, next; f32 dist; s32 gx, gz; F5_PTR_CELL(SeenTile) tile; } SeenNode;
#define SEEN 2048
static SeenTile seen_tiles[SEEN];
static SeenNode seen_nodes[SEEN];
static int seen_used;
static Camera seen_camera;
s16 g_SpanLeft[80], g_SpanRight[80];
s32 g_GridX, g_GridCols, g_GridZ, g_GridRows;
f32 g_HeightScale;
u16 g_WorldMaxTiles = SEEN;
/* The game reads on behind the fifth of them, for a tile that is nearer than it. */
f32 g_WorldDetailDefault[16] = { 0.0f, 196.0f, 144.0f, 64.0f, 36.0f };
f32 g_world_patch_min_split_dist_sq, g_WorldDistNear, g_WorldViewDist, g_ViewScale;
Vec3f g_ViewPyramid[5];
F5_PTR_CELL(void) g_DynColorBuf, tile_dcol_bufs[2];
s32 g_DynColorMax, g_DynColorFree, g_RenderFrameCount, g_CurrentLevelId = 1;
f32 g_WorldDistNear_b2, g_WorldDistFar, g_WorldLodHighY, g_WorldLodLowY, g_WorldFogBase;
s8 g_GridTop[64][64], g_GridBottom[64][64];
F5_PTR_CELL(void) g_GridTiles[64][64];
F5_PTR_CELL(void) sorted_pool;
GameInfo g_GameInfo;
F5_PTR_CELL(Camera) g_ViewCamera;
extern void *World_Draw(Vec3f *, void *, f32);
extern void World_UpdateLod(HalView *);
void TileCache_Age(void) { seen_used = 0; }
void TileCache_Touch(SeenTile *t, f32 use) { }
void Water_DrawTile(SeenTile *t) { }
void Seen_UpdateTile(SeenTile *t) { }
static int held(int x, int most) { return x < 0 ? 0 : x > most ? most : x; }
SeenTile *TileCache_Get(s32 x, s32 z, s32 cached) {
    SeenTile *t = &seen_tiles[seen_used++];
    u16 cell = cells[1024 + held(z, DEEP - 1) * WIDE + held(x, WIDE - 1)];
    t->flags = (cell & 0x8000 ? 4 : 0) | (cell & 0x4000 ? 8 : 0);
    return t;
}
static void sights(void) {
    f32 at[3], turn[3], by[3], degrees;
    HalView view;
    u32 kind;
    int i, k, x, z;
    memset(g_SpanLeft, 0, sizeof g_SpanLeft); memset(g_SpanRight, 0, sizeof g_SpanRight);
    memset(g_GridTop, 0, sizeof g_GridTop); memset(g_GridBottom, 0, sizeof g_GridBottom);
    memset(g_GridTiles, 0, sizeof g_GridTiles);
    F5_PTR_SET(sorted_pool, void, seen_nodes);
    F5_PTR_SET(g_ViewCamera, Camera, &seen_camera);
    kind = draw();
    draw_point(at, 64.0f); at[1] *= 0.25f;
    draw_point(turn, 256.0f);
    if (kind & 3) { turn[0] *= 0.125f; turn[2] *= 0.0625f; }
    degrees = draw_within(16.0f) + 50.0f;
    g_HeightScale = world_hmap.heightScale;
    g_WorldLodHighY = 12.0f; g_WorldLodLowY = -4.0f; g_WorldDistNear_b2 = 16.0f; g_WorldDistFar = kind & 4 ? 24.0f : 19.75f;
    g_ViewScale = kind & 8 ? 1.0f : 1.3176471f;
    g_WorldFogBase = kind & 16 ? 0.5f : 1.0f;
    for (i = 0; i < 3; i++) {
        Vec3f middle;
        F5_PTR_CELL(void) near = { 0 };
        SeenNode *n;
        void *head;
        Mtx_FromPosEuler((f32 *)&seen_camera.view, at, turn);
        World_UpdateLod(&view);
        fold_float(view.zFar);
        head = World_Draw(&middle, &near, degrees);
        for (k = 0; k < 5; k++) fold_all(&g_ViewPyramid[k].x, 3);
        fold_all(&middle.x, 3);
        fold_float(g_WorldViewDist);
        fold(g_GridX); fold(g_GridZ); fold(g_GridCols); fold(g_GridRows);
        for (z = 0; z < g_GridRows && z < 64; z++) for (x = 0; x < g_GridCols && x < 64; x++)
            fold((u8)g_GridTop[z][x] | (u8)g_GridBottom[z][x] << 8);
        n = seen_nodes;
        while (head != NULL && F5_PTR_GET(n->prev, SeenNode) != NULL) n = F5_PTR_GET(n->prev, SeenNode);
        for (; head != NULL && n != NULL; n = F5_PTR_GET(n->next, SeenNode)) {
            SeenTile *t = F5_PTR_GET(n->tile, SeenTile);
            fold(n->gx | n->gz << 8 | (F5_PTR_GET(near, void) == (void *)&t->next) << 7);
            fold_float(n->dist);
            fold((u16)t->px | (u32)(u16)t->pz << 16);
            for (k = 0; k < 5; k++) fold(t->lod[k] | (u32)t->morph[k] << 16);
        }
        draw_point(by, 2.0f); for (k = 0; k < 3; k++) at[k] += by[k];
        draw_point(by, 4.0f); for (k = 0; k < 3; k++) turn[k] += by[k];
    }
}

/* ---- How things stand. */
extern void pose_to_mtx34_scaled(Mat3x4 *, ObjFrame *, f32), pose_to_mtx34_vec_scale(Mat3x4 *, ObjFrame *, Vec3f *);
extern void matrix_scatter_copy_orthonormalize(ObjFrame *, Mat3x4 *), pose_set_euler(ObjFrame *, f32, f32, f32);
extern void Frame_GetEuler(ObjFrame *, Vec3f *), pose_orthonormalize_clamp(ObjFrame *);
extern s32 Box_ContainsPoint(Vec3f *, void *, s32);
extern u32 Frustum_TestBox(HalView *, Mat3x4 *, Vec3 *, Vec3 *, u8, s32);
static void fold_pose(ObjFrame *p) { fold_all(&p->pos.x, 3); fold_all(&p->fwd.x, 3); fold_all(&p->up.x, 3); }
static void poses(void) {
    static ObjFrame p, q;
    struct { LevelActor base; Vec3f size; } box;
    Mat3x4 m, n;
    HalView view;
    Vec3f scale, angles, a, at;
    f32 e[3], place[3];
    u32 kind = draw(), in;
    draw_point(&p.pos.x, 128.0f); draw_point(&p.fwd.x, 1.0f); draw_point(&p.up.x, 1.0f);
    if (kind & 1) p.fwd.x *= 0.0000003f;
    if (kind & 2) p.up.y *= 0.0000003f;
    if (kind & 4) p.fwd.z = 0.0f;
    draw_point(&scale.x, 8.0f); draw_point(&angles.x, 256.0f);
    pose_to_mtx34_vec_scale(&m, &p, &scale); fold_all((f32 *)&m, 12);
    pose_to_mtx34_scaled(&n, &p, scale.y); fold_all((f32 *)&n, 12);
    Frame_GetEuler(&p, &a); fold_all(&a.x, 3);
    matrix_scatter_copy_orthonormalize(&q, &m); fold_pose(&q);
    pose_orthonormalize_clamp(&p); fold_pose(&p);
    Frame_GetEuler(&p, &a); fold_all(&a.x, 3);
    pose_set_euler(&p, angles.x, angles.y, angles.z); fold_pose(&p);
    Frame_GetEuler(&p, &a); fold_all(&a.x, 3);
    draw_point(&box.base.pos.x, 4.0f); draw_point(&box.size.x, 8.0f); draw_point(&at.x, 4.0f);
    in = Box_ContainsPoint(&at, &box, 0);
    fold(in | Box_ContainsPoint(&at, &box, 1) << 1);
    draw_point(place, 16.0f); draw_point(e, 256.0f); Mtx_FromPosEuler((f32 *)view.matrix, place, e);
    draw_point(place, 16.0f); draw_point(e, 256.0f); Mtx_FromPosEuler((f32 *)&n, place, e);
    draw_point(&a.x, 8.0f); draw_point(&at.x, 8.0f);
    view.zNear = 0.25f;
    in = Frustum_TestBox(&view, &n, (Vec3 *)&a, (Vec3 *)&at, 0, 0);
    fold(in | Frustum_TestBox(&view, &n, (Vec3 *)&a, (Vec3 *)&at, 1, 0) << 1);
}

/* ---- Paths. */
extern void Camera_SplineLookAtEx(void *, Vec3f *, Vec3f *, Vec3f *, f32, f32, f32), hal_SplineEval(void *, f32, void *);
extern f32 math_ease_in_out_quad(f32);
static void curves(void) {
    static Vec3f points[64];
    static f32 times[64];
    struct { s32 count; F5_PTR_CELL(Vec3f) points; F5_PTR_CELL(f32) times; } c;
    Vec3f offset, angles, at;
    f32 t, step;
    u32 kind = draw();
    int i, last;
    c.count = 4 + kind % 13;
    F5_PTR_SET(c.points, Vec3f, points);
    F5_PTR_SET(c.times, f32, times);
    last = c.count - 3;
    step = 1.0f / (f32)last;
    for (i = 0; i < c.count; i++) draw_point(&points[i].x, 64.0f);
    for (i = 0; i < c.count; i++) {
        f32 by = draw_within(1.0f), even = (f32)i * step;
        times[i] = (kind & 0x100) && i != 0 && i < last ? even + by * step * 0.45f : even;
    }
    if ((kind & 0xE00) == 0) points[2] = points[1];
    draw_point(&offset.x, 8.0f); draw_point(&angles.x, 128.0f);
    t = draw_within(1.0f);
    for (i = 0; i < 6; i++) {
        f32 part = i == 0 ? t : i == 1 ? times[(kind >> 16) % c.count] : fabsf(t);
        hal_SplineEval(&c, part, &at); fold_all(&at.x, 3);
        Camera_SplineLookAtEx(&c, &offset, &at, &angles, 0.75f, 0.0f, part); fold_all(&at.x, 3); fold_all(&angles.x, 3);
        fold_float(math_ease_in_out_quad(part));
        t = draw_within(1.0f);
    }
    fold_float(math_ease_in_out_quad(draw_within(2.0f)));
}

/* ---- What a way meets of a model. */
extern s32 coll_ray_vs_model_prims(ModelInst *, Vec3f *, Vec3f *, WorldHit *), coll_ray_vs_model(ModelInst *, Vec3f *, Vec3f *, WorldHit *);
extern f32 coll_ray_vs_model_sphere_t(ModelInst *, Vec3f *, Vec3f *);
typedef struct { u8 type, node; Vec3f low, high; } Shape;
static void fold_met(s32 is, WorldHit *h) {
    const u8 *name = F5_PTR_GET(h->partName, const u8);
    fold(is);
    if (!is) return;
    fold_all(&h->pos.x, 3); fold_all(&h->normal.x, 3); fold_float(h->frac); fold_float(h->dist); fold_float(h->impact);
    fold(name == NULL ? 0xFF : name[9]);
}
static void hulls(void) {
    static struct { u32 def, lod; u16 flags; u8 l, slot; ModelNode nodes[8]; } model;
    static ModelDef def;
    static Shape shapes[9];
    static u8 names[8 * 10 + 1];
    ModelInst *inst = (ModelInst *)&model;
    u32 kind = draw();
    int i, k, count;
    draw_point(&def.center.x, 1.0f);
    def.radiusSq = fabsf(draw_within(128.0f));
    F5_PTR_SET(inst->def, ModelDef, &def);
    /* No place in the store of balls is taken, so the ball is worked out each time. */
    model.flags = (kind & 0x40) | (kind & 0x400 ? 0x400 : kind & 0x800);
    model.slot = 0;
    *(s16 *)0x8012B030l = -1;
    for (i = 0; i < 6; i++) {
        f32 turn[3], at[3], scale[3], *m = model.nodes[i].local;
        u32 how;
        draw_point(turn, 256.0f);
        how = draw();
        draw_point(at, 2.0f);
        if ((how & 3) == 0) turn[0] = turn[1] = turn[2] = 0.0f;
        if ((how & 3) == 1) { turn[0] = turn[2] = 0.0f; turn[1] = (f32)(((how >> 8) & 3) * 90); }
        Mtx_FromPosEuler(m, at, turn);
        draw_point(scale, 2.0f);
        if ((how & 0x1C) == 0) matrix_scale_mul(m, scale[0], scale[1], scale[2]);
        F5_PTR_SET(model.nodes[i].parent, ModelNode, i == 0 ? NULL : &model.nodes[(how >> 16) % i]);
        names[i * 10] = 'a';
        names[i * 10 + 9] = i;
    }
    names[60] = 0;
    F5_PTR_SET(def.nodeNames, void, names);
    count = (kind >> 16) & 7;
    F5_PTR_SET(def.shapes, void, count ? shapes : NULL);
    for (i = 0; i < count; i++) {
        u32 what = draw();
        f32 low[3], high[3];
        draw_point(low, 2.0f); draw_point(high, 2.0f);
        for (k = 0; k < 3; k++) high[k] = fabsf(high[k]);
        shapes[i].node = (what & 7) >= 6 ? 0 : what & 7;
        shapes[i].type = (what >> 8) & 1;
        if (shapes[i].type == 0) for (k = 0; k < 3; k++) high[k] = low[k] + high[k];
        memcpy(&shapes[i].low, low, 12);
        memcpy(&shapes[i].high, high, 12);
    }
    shapes[count].node = 0xFF;
    for (i = 0; i < 8; i++) {
        u32 how = draw();
        f32 from[3], by[3];
        WorldHit hit;
        s32 is;
        draw_point(from, 8.0f);
        if (how & 1) for (k = 0; k < 3; k++) from[k] *= 0.25f;
        draw_point(by, 2.0f);
        for (k = 0; k < 3; k++) by[k] -= from[k];
        if ((how & 6) == 0) draw_point(by, 16.0f);
        if (how & 0x10) for (k = 0; k < 3; k++) by[k] *= 2.0f;
        k = (how >> 8) & 7;
        if (k == 0 || k == 1) by[0] = 0.0f;
        if (k == 2 || k == 1) by[1] = 0.0f;
        if (k == 3 || k == 0) by[2] = 0.0f;
        is = count ? coll_ray_vs_model_prims(inst, (Vec3f *)from, (Vec3f *)by, &hit) : 0; fold_met(is, &hit);
        is = coll_ray_vs_model(inst, (Vec3f *)from, (Vec3f *)by, &hit); fold_met(is, &hit);
        fold_float(coll_ray_vs_model_sphere_t(inst, (Vec3f *)from, (Vec3f *)by));
    }
}

/* ---- The light on the ground, with the store of tiles as it is. */
typedef struct { f32 r, g, b; u8 type, negative, isBox; Vec3f pos; f32 radius; } Lamp;
typedef struct { u16 list[10], flags, index; s16 x, z; u16 anim, node; u8 rest[16]; u8 lod[5]; s8 shift; s16 morph[5], sps, size;
    F5_PTR_CELL(s8) heights; F5_PTR_CELL(Color4) colours; u16 material; s16 sort; f32 midY; Color4 own[25]; } LitTile;
typedef struct { Vec3f pos; f32 radius; u16 flags; union { F5_PTR_CELL(Color4) palette; Color4 color; } c; u8 startIdx, endIdx; f32 speed; } LampOrder;
F5_PTR_CELL(void) map_nodes_pool, cached_tiles_pool, cnorm_free, cnorm_pool;
u16 g_MapNodeFree, g_MapNodeUsed, g_ObjListLights;
s32 g_TilePoolCount, g_CnormCount;
u16 g_CnormFreeCount;
/* The store asks for the picture of a tile that has one, which none has here. */
u8 g_TileTexCacheSlots[8], g_TileTexCacheReqBusy[32], g_TileTexCacheReqs[32 * 0x24];
s32 g_TileTexCacheTask, g_space_dust_expired_cnt, g_TileTexCacheCount, g_TileTexFileHandle, g_GameThreadId;
s32 drive_completion_release(s32 a, s32 b, void *c, s32 d) { abort(); }
static u8 heap[1 << 20] __attribute__((aligned(16)));
static u32 heap_used;
void *heap_alloc(u32 size, u16 kind) { void *p = heap + heap_used; heap_used += (size + 15) & ~15u; return p; }
static u16 *aimed_at;
static u16 (*number_of)(void *);
u16 actor_list_add(u16 list, void *obj) { if (list == 4 && aimed_at) *aimed_at = number_of(obj); return 0; }
static int is_over;
static int is_dark;
void actor_destroy(u16 id) { if (id == 0x7777) is_dark = 1; else is_over = 1; }
void *Water_TileLevel(void *t) { return NULL; }
extern void World_InitMapNodes(s32), TileCache_Init(s32), Real_TileCache_Touch(LitTile *, f32), TileLight_UpdateTile(LitTile *);
extern LitTile *Real_TileCache_Get(s32, s32, s32);
extern s32 TileLight_AddToMap(Lamp *, s32), DLight_Handler(GameObj *, u32, void *);
static u16 heads[WIDE * DEEP];
static void draw_lamp(Lamp *l, f32 x, f32 z) {
    f32 by[3], c[3];
    draw_point(by, 8.0f);
    l->pos.x = x * 2.0f + by[0]; l->pos.y = by[1]; l->pos.z = z * 2.0f + by[2];
    draw_point(c, 256.0f); l->r = c[0]; l->g = c[1]; l->b = c[2];
    l->radius = fabsf(draw_within(16.0f));
    l->isBox = (draw() & 7) == 0;
}
static void hold(u32 column, u32 row, u32 kind, LitTile **own) {
    int i;
    for (i = 0; i < 4; i++) {
        u32 x = column + ((kind >> (16 + i * 2)) & 3), z = row + ((kind >> (24 + i * 2)) & 3);
        own[i] = Real_TileCache_Get(x < WIDE ? x : WIDE - 1, z < DEEP ? z : DEEP - 1, 1);
        if (own[i] != NULL) Real_TileCache_Touch(own[i], 1.0f);
    }
}
static void lights(void) {
    static Lamp lamps[12], sun;
    static struct { Lamp lamp; u8 rest[256]; } glows[10];
    static Color4 colours[10][16];
    static LampOrder orders[10];
    GameObj objs[10];
    LitTile *own[4];
    int gone[10] = { 0 };
    f32 sky[3], x, z;
    u32 kind = draw(), column, row;
    int i, j, k, round, count;
    memset(heap, 0, heap_used);
    heap_used = 0;
    memset(heads, 0xFF, sizeof heads);
    F5_PTR_SET(world_hmap.cellHeads, u16, heads);
    World_InitMapNodes((kind & 7) == 0 ? 24 : 1024);
    TileCache_Init(64);
    draw_point(sky, 64.0f);
    world_hmap.ambColor.x = fabsf(sky[0]); world_hmap.ambColor.y = fabsf(sky[1]); world_hmap.ambColor.z = fabsf(sky[2]);
    draw_point(sky, 128.0f); sun.r = sky[0]; sun.g = sky[1]; sun.b = sky[2];
    draw_point(&sun.pos.x, 1.0f); hal_VecNormalize(&sun.pos.x);
    F5_PTR_SET(world_hmap.dirLights[0], void, &sun);
    column = draw() % WIDE; row = draw() % DEEP;
    x = (f32)(s32)column; z = (f32)(s32)row;
    if (kind & 8) hold(column, row, kind, own);
    count = (kind >> 8) % 13;
    for (i = 0; i < 12; i++) {
        draw_lamp(&lamps[i], x, z);
        fold(TileLight_AddToMap(&lamps[i], 0));
        if (i < count) fold(TileLight_AddToMap(&lamps[i], 1));
    }
    if (!(kind & 8)) hold(column, row, kind, own);
    for (i = 0; i < 10; i++) {
        Lamp l;
        LampOrder *o = &orders[i];
        u32 how;
        draw_lamp(&l, x, z);
        how = draw();
        for (k = 0; k < 16; k++) { u32 c = draw(); colours[i][k].r = c; colours[i][k].g = c >> 8; colours[i][k].b = c >> 16; }
        o->flags = 0;
        /* The order is a place of the world, and those of [draw_lamp] are from the corner of the map. */
        o->pos.x = l.pos.x + world_hmap.origin.x; o->pos.y = l.pos.y + world_hmap.origin.y; o->pos.z = l.pos.z + world_hmap.origin.z;
        o->radius = l.radius;
        if (how & 1) { o->flags |= 0x100; F5_PTR_SET(o->c.palette, Color4, colours[i]); }
        else { o->c.color.r = (s32)l.r & 255; o->c.color.g = (s32)l.g & 255; o->c.color.b = (s32)l.b & 255; }
        if ((how & 6) == 0) o->flags |= 0x200;
        o->startIdx = (how >> 8) & 3;
        o->endIdx = 6 + ((how >> 10) & 7);
        o->speed = fabsf(draw_within(4.0f));
        F5_PTR_SET(objs[i].data, void, &glows[i]);
        objs[i].id = i;
        DLight_Handler(&objs[i], MSG_CREATE, o);
    }
    for (round = 0; round < 4; round++) {
        f32 time = fabsf(draw_within(2.0f));
        for (i = 0; i < 10; i++) {
            f32 by[3];
            u32 how;
            draw_point(by, 2.0f);
            how = draw();
            if (gone[i]) continue;
            if (how & 1) {
                LampOrder o;
                o.flags = 1;
                o.pos.x = x + x + by[0] + world_hmap.origin.x; o.pos.y = by[1] + world_hmap.origin.y; o.pos.z = z + z + by[2] + world_hmap.origin.z;
                o.radius = fabsf(by[0]) + 2.0f;
                DLight_Handler(&objs[i], 0x1000, &o);
            }
            is_over = 0;
            DLight_Handler(&objs[i], MSG_UPDATE, &time);
            if (is_over || (how & 0xF00) == 0) { DLight_Handler(&objs[i], MSG_DESTROY, NULL); gone[i] = 1; }
            fold(gone[i]);
        }
        g_DynColorMax = g_DynColorFree = 6;
        F5_PTR_SET(g_DynColorBuf, void, F5_PTR_GET(tile_dcol_bufs[0], void));
        for (i = 0; i < 4; i++) {
            int fine = draw() % 3;
            Color4 *c;
            if (own[i] == NULL) continue;
            own[i]->lod[0] = fine;
            TileLight_UpdateTile(own[i]);
            c = F5_PTR_GET(own[i]->colours, Color4);
            for (k = 0; k < 25; k++) {
                if ((k % 5 | k / 5) & ((1 << fine) - 1)) continue;
                fold(c[k].r | c[k].g << 8 | c[k].b << 16);
            }
        }
    }
}

#include "drawing.h"
#include "crafting.h"
#include "flying.h"
#include "steering.h"
#include "shooting.h"
#include "firing.h"
#include "launching.h"
#include "filming.h"
#include "aiming.h"
#include "following.h"
#include "shaking.h"

typedef struct { const char *name; void (*run)(void); uint32_t cases; } Group;
static const Group groups[] = {
    { "numbers", numbers, 4096 }, { "long numbers", long_numbers, 4096 }, { "waves", waves, 1024 },
    { "frames", frames, 64 }, { "grounds", grounds, 256 }, { "rough grounds", grounds, 256 },
    { "sights", sights, 8 }, { "poses", poses, 256 }, { "curves", curves, 256 }, { "hulls", hulls, 256 },
    { "lights", lights, 16 }, { "sprays", sprays, 64 },
    { "textures", textures, 16 }, { "scenes", scenes, 32 },
    { "crafts", crafts, 64 }, { "shines", shines, 256 }, { "trails", trails, 64 }, { "rings", growing_rings, 64 }, { "shadows", shadows, 32 },
    { "flights", flights, 64 }, { "steering", steering, 64 },
    { "guns", guns, 64 },
    { "shots", shots, 64 },
    { "launchers", launchers, 64 },
    { "cameras", cameras, 32 },
    { "aims", aims, 64 },
    { "paths", paths, 64 },
    { "strolls", strolls, 64 },
    { "chases", chases, 64 },
    { "shakes", shakes, 64 },
};

static void prepare(uint32_t group) {
    int i;
    make_ground(group == 5);
    if (group == 10) for (i = 0; i < WIDE * DEEP; i++) { tiles[i].flags = 0; tiles[i].anim = 0xFFFF; }
    if (group != 6) return;
    begin_case(102, 0);
    for (i = 0; i < WIDE * DEEP; i++) {
        uint32_t r = draw();
        cells[1024 + i] = i | ((r & 31) == 0 ? 0x8000 : 0) | ((r & 0x1F00) == 0 ? 0x4000 : 0);
    }
}

/* reference <blocks>, or reference <group> <case>, which writes each word that is folded, or reference <group> <case>
 * <count>, which writes a digest of each of so many cases. */
static int ask(int argc, char **argv) {
    uint32_t g, k, n;
    /* Where the console keeps what asm.c asks for by its address. */
    mmap((void *)0x8012A000l, 0x2000, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED, -1, 0);
    uint32_t blocks = argc > 1 ? atoi(argv[1]) : 16;
    if (argc > 2) {
        g = atoi(argv[1]);
        prepare(g);
        if (argc > 3) {
            for (n = atoi(argv[2]), k = n + atoi(argv[3]); n < k; n++) {
                digest = 2166136261u;
                begin_case(g, n);
                groups[g].run();
                printf("%u %08x\n", n, digest);
            }
            return 0;
        }
        shows = 1;
        begin_case(g, atoi(argv[2]));
        groups[g].run();
        return 0;
    }
    for (g = 0; g < sizeof groups / sizeof groups[0]; g++) {
        prepare(g);
        for (k = 0; k < blocks; k++) {
            digest = 2166136261u;
            for (n = 0; n < groups[g].cases; n++) { begin_case(g, k * groups[g].cases + n); groups[g].run(); }
            printf("%s %u %08x\n", groups[g].name, k, digest);
        }
    }
    return 0;
}

/* The game keeps addresses in 32 bits, those of what stands on the stack too, so that has to lie low. */
static struct { int argc; char **argv; } said;
static void *ask_low(void *none) { ask(said.argc, said.argv); return NULL; }
int main(int argc, char **argv) {
    pthread_attr_t how;
    pthread_t one;
    said.argc = argc; said.argv = argv;
    pthread_attr_init(&how);
    pthread_attr_setstack(&how, mmap(NULL, 1 << 23, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_32BIT, -1, 0), 1 << 23);
    return pthread_create(&one, &how, ask_low, NULL) || pthread_join(one, NULL);
}
