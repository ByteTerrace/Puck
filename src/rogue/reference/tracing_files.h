/* What a file of models says once the original has read it: a line for its materials and one for each model.
 * Included by hob_model.c, behind its own types. */
#include "tracing_digest.h"
static void stock_texture(HalTexInfo *t) {
    int k, form = t->flags & 15, alpha = t->flags >> 15, w = t->width, h = t->height;
    stock_fold(t->flags & 0xEFCF); stock_fold(w | h << 16); stock_fold(t->mipCount | t->alphaPlaneShift << 8);
    stock_bytes(&t->colourKey, 3);
    stock_name(F5_PTR_GET(t->name, u8), 16);
    for (k = 0; k < t->mipCount && k < 4; k++) {
        int a = w >> k, b = h >> k, long_ = 0;
        switch (form) {
        case 0: long_ = (a + 1) / 2 * b; break;
        case 1: long_ = a * b; break;
        case 2: long_ = a * b * 2; break;
        case 3: long_ = a * b * (alpha ? 4 : 3); break;
        case 4: long_ = alpha ? a * b : (a + 1) / 2 * b; break;
        case 5: long_ = a * b * (alpha ? 2 : 1); break;
        }
        stock_bytes(F5_PTR_GET(t->mip[k], u8), long_);
    }
    if (form < 2) stock_bytes(F5_PTR_GET(t->palette, u8), (form ? 256 : 16) * (alpha ? 4 : 3));
}
static void stock_materials(const u8 *path, HmtFile *m, TexTable *t) {
    Out *out = stock_out(); int i;
    if (out == NULL) return;
    stock_digest = 2166136261u;
    for (i = 0; i < m->numMaterials; i++) {
        stock_float(m->mat[i].scaleU); stock_float(m->mat[i].scaleV); stock_fold(m->mat[i].blend); stock_fold(*(u8 *)&m->mat[i].reserved10);
        stock_fold(m->mat[i].flags & 1);
        if (m->mat[i].flags & 1) stock_texture(&t->tex[m->mat[i].texture]);
    }
    fprintf(out, "%s %08x\n", path, stock_digest);
}
static void stock_vectors(const void *v, int n, int exact) {
    int i, k;
    for (i = 0; i < n; i++) for (k = 0; k < 3; k++)
        stock_float(exact ? ((const f32 *)v)[i * 3 + k] : ((const s16 *)v)[i * 4 + k] * 0.00390625f);
}
static void stock_mesh(HobObj *o, const u16 *mats, ModelNamedObj *names) {
    u32 nv = *(u32 *)&o->pad10[4], nn = *(u32 *)&o->pad10[8]; HobMesh *s; u32 i; int k;
    stock_fold(o->flags & 0x3FFFFFFF); stock_fold(nv); stock_fold(nn);
    stock_vectors(F5_PTR_GET(o->verts, u8), nv, o->flags & 1);
    stock_vectors(F5_PTR_GET(o->normals, u8), nn, (o->flags & 2) != 0);
    for (s = F5_PTR_GET(o->meshes, HobMesh); s != NULL; s = F5_PTR_GET(s->next, HobMesh)) {
        u8 *at = (u8 *)F5_PTR_GET(s->polys, HobPoly);
        for (i = 0; i < s->numPolys; i++) {
            u32 marks = ((u32 *)at)[0], layout = ((u32 *)at)[1], m = ((u32 *)at)[2] >> 16, own = 0;
            u16 *points = (u16 *)(at + ((layout >> 16) & 0xFC)), *normals = (u16 *)(at + ((layout >> 4) & 0xFC));
            u32 *inks = (u32 *)(at + ((layout >> 10) & 0xFC)); s16 *places = (s16 *)(at + ((layout << 2) & 0xFC));
            while (mats[own] != m) own++;
            stock_fold(marks & 0x1FE); stock_fold(own);
            for (k = 0; k < 4; k++) {
                int there = k < 3 || marks & 8, place = there && marks & 4;
                stock_fold(there ? points[k] : 0);
                stock_fold(marks & 0x40 && (k == 0 || (there && marks & 0x20)) ? normals[k] : 0);
                stock_fold(k == 0 || (there && marks & 0x10) ? inks[k] : 0);
                stock_fold(place ? (u16)places[k * 2] | (u32)(u16)places[k * 2 + 1] << 16 : 0);
            }
            at += (layout >> 22) & 0xFC;
        }
    }
    stock_fold(0xFFFFFFFF);
    for (; F5_PTR_GET(names->ptr, void) != NULL; names++) if (F5_PTR_GET(names->ptr, HobObj) == o) stock_name(names->name, 8);
}
static void stock_model(const u8 *path, int n, ModelDef *d, const u16 *mats) {
    Out *out = stock_out(); int i, j, k; ModelSkeleton *skel; u8 *p;
    if (out == NULL) return;
    stock_digest = 2166136261u;
    stock_name(d->name, 16); stock_float(d->boundingRadius); stock_floats(&d->center.x, 3); stock_float(d->radiusSq);
    skel = F5_PTR_GET(d->skeleton, ModelSkeleton);
    stock_fold(skel->numNodes); stock_fold(skel->numObjects);
    for (i = 0; i < skel->numNodes; i++) {
        u32 l = skel->entry[i].links;
        stock_fold((((l >> 24) & 63) - 1) & 255); stock_fold((((l >> 12) & 63) - 1) & 255); stock_fold((((l >> 6) & 63) - 1) & 255);
        stock_floats((f32 *)&F5_PTR_GET(skel->entry[i].node, HobNode)->local, 12);
    }
    for (p = F5_PTR_GET(d->nodeNames, u8); *p != 0; p += 10) { stock_name(p, 9); stock_fold(p[9]); }
    for (i = 0; i < 4; i++) {
        ModelLodList *list = F5_PTR_GET(d->lod[i], ModelLodList);
        if (list == NULL) { stock_fold(0xFFFFFFFE); continue; }
        stock_fold(list->maxDraws);
        for (j = 0, k = 0; j < list->numNodes; j++, k++) {
            for (; F5_PTR_GET(list->obj[k], HobObj) != NULL; k++) stock_mesh(F5_PTR_GET(list->obj[k], HobObj), mats, F5_PTR_GET(d->namedObjs, ModelNamedObj));
            stock_fold(0xFFFFFFFD);
        }
    }
    for (p = F5_PTR_GET(d->locators, u8); *p != 0; ) {
        stock_name(p, 6); stock_fold(p[6]); stock_fold(p[7]); stock_floats((f32 *)(p + 8), p[7] * 9); p += 8 + p[7] * 36;
    }
    for (p = F5_PTR_GET(d->shapes, u8); p[1] != 0xFF; p += 28) { stock_fold(p[0]); stock_fold(p[1]); stock_floats((f32 *)(p + 4), 6); }
    fprintf(out, "%s#%d %08x\n", path, n, stock_digest);
}
