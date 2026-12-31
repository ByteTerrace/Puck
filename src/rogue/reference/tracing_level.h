/* What a level says once the original has read it. Included by world_load.c, behind its own types. */
#include "tracing_digest.h"
extern u8 g_WaterOn;
extern s32 g_WaterSampleLevel;
extern f32 g_WaterAmp, g_WaterAmpY, g_WaterRateX, g_WaterRateZ;
static void stock_line(const char *what, int n) { fprintf(stock_out(), "%s %d %08x\n", what, n, stock_digest); stock_digest = 2166136261u; }
static void stock_level(void) {
    HmpHeader *h = F5_PTR_GET(world_map, HmpHeader);
    WorldLightTable *t = F5_PTR_GET(h->lightTable, WorldLightTable);
    int i, k, n = world_hmap.width * world_hmap.height, l = g_CurrentLevelId;
    int before[1024], lamps = 0;
    if (stock_out() == NULL) return;
    stock_digest = 2166136261u;
    stock_float(world_hmap.heightScale); stock_floats(&world_hmap.origin.x, 3);
    stock_float(world_hmap.minX); stock_float(world_hmap.maxX); stock_float(world_hmap.minZ); stock_float(world_hmap.maxZ);
    stock_fold(world_hmap.width); stock_fold(world_hmap.height);
    stock_line("map", l);
    for (i = 0; i < n; i++) stock_fold(F5_PTR_GET(world_hmap.tileGrid, u16)[i]);
    stock_line("cells", l);
    for (i = 0; i < h->numTiles; i++) {
        HmpTileInfo *o = &F5_PTR_GET(world_hmap.tiles, HmpTileInfo)[i];
        stock_fold(o->anim); stock_byte(o->flags); stock_byte(o->minH); stock_byte(o->maxH); stock_bytes(o->h, 25);
    }
    stock_line("tiles", l);
    stock_floats(&world_hmap.ambColor.x, 3); stock_floats(&g_WorldLightObj.x, 3);
    for (i = 0; i < t->count; i++) { before[i] = lamps; if (t->lights[i].type == 1) lamps++; }
    if (F5_PTR_GET(world_hmap.dirLights[0], WorldLight) != NULL) {
        WorldLight *d = F5_PTR_GET(world_hmap.dirLights[0], WorldLight);
        stock_floats(&d->color.x, 3); stock_floats(&d->dir.x, 3); stock_floats(&g_WorldLights[0].color.x, 3);
    }
    stock_line("light", l);
    for (i = 0; i < t->count; i++) if (t->lights[i].type == 1) {
        stock_floats(&t->lights[i].color.x, 3); stock_floats(&t->lights[i].dir.x, 3); stock_float(t->lights[i].radius); stock_fold(t->lights[i].pad0E != 0);
    }
    { for (i = 0; i < t->count && i < 3; i++) fprintf(stock_out(), "load_dbg %d: %g %g %g  %g %g %g r %g\n", i, t->lights[i].color.x, t->lights[i].color.y, t->lights[i].color.z, t->lights[i].dir.x, t->lights[i].dir.y, t->lights[i].dir.z, t->lights[i].radius); }
    stock_line("lamps", l);
    for (i = 0; i < n; i++) {
        k = F5_PTR_GET(world_hmap.cellHeads, u16)[i];
        while (k != 0xFFFF) {
            NodeC *o = &F5_PTR_GET(map_nodes_pool, NodeC)[k & 0x7FFF];
            stock_fold(before[F5_PTR_GET(*(F5_PTR_CELL(WorldLight) *)&o->data, WorldLight) - t->lights]);
            k = o->next;
        }
        stock_fold(0xFFFFFFFF);
    }
    stock_line("lit", l);
    stock_fold(g_WaterOn);
    if (g_WaterOn) { stock_fold(g_WaterSampleLevel); stock_float(g_WaterAmp); stock_float(g_WaterAmpY); stock_float(g_WaterRateX); stock_float(g_WaterRateZ); }
    stock_line("water", l);
}
