#include "tracing_views.h"
extern Vec3f *Player_GetFrame(s32); static HalView *viewed_through;
static void view_draw(TileNode *list, Vec3f *centre, DrawPatch *near, f32 fov) {
    static int count; TileNode *n; int i, k, tiles = 0, at, first = 0xFFFF, models = viewed_count; HalView *seen = viewed_through;
    viewed_count = 0;
    if (view_begin(3)) {
        view_put(g_RenderFrameCount); view_floats(seen->matrix, 12); view_float(seen->fovDeg); view_float(seen->zNear); view_float(seen->zFar);
        view_float(viewed_wide); view_floats(&Player_GetFrame(0)->x, 3); view_end();
    }
    if (count++ % 5 != 0 || !view_begin(2)) return;
    view_floats(F5_PTR_GET(g_ViewCamera, Camera)->view.m, 12); view_float(fov); view_float(g_ViewScale); view_float(g_WorldDistNear);
    view_floats(g_WorldDetailDefault, 5); view_float(g_world_patch_min_split_dist_sq);
    view_floats(&centre->x, 3);
    at = view_used; view_put(0); view_put(0);
    for (n = list; n != NULL; n = F5_PTR_GET(n->next, TileNode), tiles++) {
        TerrainTile *t = F5_PTR_GET(n->tile, TerrainTile); DrawPatch *p = &t->patch;
        int by = 1 << p->lod[0], next = F5_PTR_GET(map_nodes_pool, NodeC)[t->mapNode].next;
        if (p == near) first = tiles;
        view_put((u16)t->x | (u32)(u16)t->z << 16); view_put((u16)p->x | (u32)(u16)p->z << 16);
        view_put(p->lod[0] | p->lod[1] << 4 | p->lod[2] << 8 | p->lod[3] << 12 | p->lod[4] << 16 | (next != 0xFFFF && *(u16 *)&F5_PTR_GET(map_nodes_pool, NodeC)[next].kindCell == 1) << 24 | (t->material == 0) << 25);
        view_put(p->morph[0] | (u32)p->morph[1] << 16); view_put(p->morph[2] | (u32)p->morph[3] << 16); view_put(p->morph[4]);
        stock_digest = 2166136261u;
        for (k = 0; k < 25; k++) if (((k % 5) & (by - 1)) == 0 && ((k / 5) & (by - 1)) == 0) {
            stock_byte(F5_PTR_GET(t->heights, s8)[k]);
        }
        view_put(stock_digest);
        stock_digest = 2166136261u;
        for (k = 0; k < 25; k++) if (((k % 5) & (by - 1)) == 0 && ((k / 5) & (by - 1)) == 0) {
            Color4 *c = &F5_PTR_GET(t->colorsPtr, Color4)[k]; stock_byte(c->r); stock_byte(c->g); stock_byte(c->b);
        }
        view_put(stock_digest);
    }
    for (n = list; n != NULL; n = F5_PTR_GET(n->next, TileNode)) {
        u16 anim = F5_PTR_GET(n->tile, TerrainTile)->anim, code = 0xFFFF;
        if (anim != 0xFFFF) { code = F5_PTR_GET(world_hmap.texTable, u16)[anim * 2]; if (code & 0x8000) code = F5_PTR_GET(world_hmap.texTable, u16)[(code & 0x3FFF) * 2]; }
        view_put(anim | (u32)code << 16);
    }
    view_put(models);
    for (i = 0; i < models; i++) {
        struct ViewedModel *m = &viewed_models[i]; view_put(m->name); view_put(m->how); view_put(m->digest);
        view_floats(m->frame, 12); view_floats(m->at, 3); view_float(m->radius);
    }
    view_words[at] = tiles; view_words[at + 1] = first;
    view_end();
}
