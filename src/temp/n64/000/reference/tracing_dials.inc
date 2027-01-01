/* Writes what the instruments show in a picture: the small pictures over it, the radar and the screens of the cockpit. */
#include <stdio.h>
extern int things_dials_wanted(void); extern void things_words(int, int, const u32 *);
extern int things_mark_of(void *tiles, void *sprite);
static u32 dial_words[4096]; static int dial_used;
static void dial(u32 w) { if (dial_used < 4096) dial_words[dial_used++] = w; }
static void dialf(f32 x) { u32 w; memcpy(&w, &x, 4); dial(w); }
static int dial_font(Hud *h, u16 tex) { int i; for (i = 0; i < 16; i++) if (h->font[i] == tex) return 16 + i; return 99; }
static u32 dial_code(Hud *h, u16 *p, int k) {
    if (p >= h->wipeTex && p < h->wipeTex + 2) return 1 + (p - h->wipeTex);
    if (p == h->radarTex) return 3 + k; if (p == &h->playerIdTex) return 7; if (p == &h->craftTex) return 8;
    if (p == &h->secTex) return 9; if (p == &h->secLevelTex) return 10;
    if (p >= h->font && p < h->font + 16) return 16 + (p - h->font);
    if (p >= h->ammoTex && p < h->ammoTex + 2) return dial_font(h, p[k]);
    return 99;
}
void things_dials(void *v) {
    Hud *h; HudSprite *s; DrawMsgArgs *args = v; HalView *view = F5_PTR_GET(args->view, HalView); RadarState *r; ModelNode *n; int i, k, at, list = 0; u32 *p; RadarTri *t;
    if (!things_dials_wanted()) return;
    { static int said; if (!said) { said = 1; for (i = 0; i < 40; i++) fprintf(stderr, "%d:%d ", i, g_ObjListIds[i]); fprintf(stderr, "lists of the radar\n"); } }
    h = F5_PTR_GET(Obj_Get(g_HudObj)->data, Hud); r = F5_PTR_GET(h->radar, RadarState); dial_used = 0;
    dial(view->width | view->height << 16); dialf(view->fovDeg); dial(F5_PTR_GET(g_ViewCamera, CamMode)->mode); dial(g_LoopFlags); dialf(g_HudAlpha); dial(g_PlayerStatusFlags);
    { for (k = 2; k < 4; k++) for (n = F5_PTR_LOAD(F5_PTR_GET(args->drawList[k], F5Ptr32), ModelNode); n != NULL; n = F5_PTR_GET(n->next, ModelNode)) if (n == F5_PTR_GET(h->radarNode, ModelNode)) list = k; }
    dial(list); at = dial_used; dial(0);
    for (s = F5_PTR_GET(view->bitmaps, HudSprite); s != NULL; s = F5_PTR_GET(s->next, struct HudSprite)) {
        int id = s >= h->spr && s < h->spr + 9 ? (int)(s - h->spr) : things_mark_of(NULL, s);
        if (id < 0) continue;
        dial_words[at]++; dial(id | s->cols << 8 | s->rows << 16); dialf(s->x); dialf(s->y); dialf(s->scaleX); dialf(s->scaleY);
        dial(s->rgba.c[0] | s->rgba.c[1] << 8 | s->rgba.c[2] << 16 | (u32)s->rgba.c[3] << 24);
        { u32 w = 0; for (k = 0; k < s->cols * s->rows && k < 4; k++) w |= (id >= 16 ? (u32)id + 32 : dial_code(h, F5_PTR_GET(s->tiles, u16), k)) << k * 8; dial(w); }
    }
    for (i = 0; i < 12; i++) dialf(((f32 *)r->node.local)[i]);
    for (i = 0; i < 0x800; i += 4) dial(r->image[i] | r->image[i + 1] << 8 | r->image[i + 2] << 16 | (u32)r->image[i + 3] << 24);
    dial((u16)r->cellX | (u32)(u16)r->cellZ << 16); dial(r->numBlips); dial(r->marker); dialf(r->markerAngle); dialf(r->markerSpread); dialf(r->markerAlpha); dialf(r->markerFade);
    { Vtx3s *q = F5_PTR_GET(r->obj.verts, Vtx3s); dial(q == r->ckpVerts); for (i = 0; i < 11; i++) { dial((u16)q[i].x | (u32)(u16)q[i].y << 16); dial((u16)q[i].z); } }
    t = F5_PTR_GET(r->mesh.polys, RadarTri); dial(r->mesh.numPolys);
    for (i = 0; i < r->mesh.numPolys; i++, t++) { dial((t->mat >> 16) == r->material); dial(t->v0 | t->v1 << 8 | t->v2 << 16); dial((u16)t->uv0_u | (u32)(u16)t->uv0_v << 16); dial((u16)t->uv1_u | (u32)(u16)t->uv1_v << 16); dial((u16)t->uv2_u | (u32)(u16)t->uv2_v << 16); dial(t->rgba.r | t->rgba.g << 8 | t->rgba.b << 16 | (u32)t->rgba.a << 24); }
    dial(h->hasCockpit | r->hasCockpitRim << 8);
    if (h->hasCockpit) for (i = 0; i < 7; i++) { CockpitFace *f = &h->faces[i]; u16 tex = f->texShift >> 16; int c = dial_font(h, tex); if (tex == h->craftTex) c = 8; if (tex == h->secTex) c = 9; if (tex == h->secLevelTex) c = 10;
        dial(f->flags & 0x100 ? 0 : c); dial(f->flags & 0x100 ? 0 : f->rgba.c[0] | f->rgba.c[1] << 8 | f->rgba.c[2] << 16 | (u32)f->rgba.c[3] << 24); }
    dial(h->colour[2].c[3]); dialf(h->wipe); dial(h->introTime);
    { extern int things_lamps(u32 *); u32 to[32]; k = things_lamps(to); dial(k); for (i = 0; i < k; i++) dial(to[i]); }
    things_words(25, dial_used, dial_words);
}

/* What is written over the picture: what somebody says, and the menu of a paused level. */
extern int things_subtitle(u32 *); extern int things_subtitle_is_up(void); extern int things_letter(int, u32);
void things_menu(void) {
    Hud *h; int n; u32 to[32], i;
    if (!things_dials_wanted()) return;
    h = F5_PTR_GET(Obj_Get(g_HudObj)->data, Hud); dial_used = 0;
    n = things_subtitle(to); dial(n); for (i = 0; i < n; i++) dial(to[i]);
    dial(things_asked_talk); things_asked_talk = 0;
    dial(h->menuState); dial((u16)h->sel); dial(h->menuId); dial(h->btnLock); dial(h->saveTimer); dial(h->hintIdx); dial(h->activeHint);
    dialf(h->hintT); dialf(h->menuFade); dialf(h->logoSpin); dialf(h->blinkT); dialf(h->repeatT); dialf(h->animT);
    dial(g_GameInfo.info.volume[0] | g_GameInfo.info.volume[1] << 8 | g_GameInfo.info.volume[2] << 16); dial(g_GameInfo.info.flags); dial(g_GameInfo.ctrl.ctrlFlags[0]); dial(g_LoopFlags); dial(g_LoopMode); dial(g_LoopEvents);
    dial(g_GameState.goalsDone); dial(g_GameState.goalsHidden); dial(g_PauseKeepMenu);
    things_words(26, dial_used, dial_words);
}
static void dial_layer(HudSprite *s) {
    int k; dialf(s->x); dialf(s->y); dialf(s->scaleX); dialf(s->scaleY); dial(s->rgba.c[0] | s->rgba.c[1] << 8 | s->rgba.c[2] << 16 | (u32)s->rgba.c[3] << 24); dial(s->flags); dial(s->cols);
    for (k = 0; k < s->cols; k++) { dial(things_letter(g_subtitleWindow, F5_PTR_GET(s->tiles, u16)[k])); dial((u16)F5_PTR_GET(s->positions, Pos2s)[k][0] | (u32)(u16)F5_PTR_GET(s->positions, Pos2s)[k][1] << 16); }
}
void things_texts(void *v) {
    HalView *view = v; Hud *h; HudSprite *s; int at, n = 0, i;
    if (!things_dials_wanted()) return;
    h = F5_PTR_GET(Obj_Get(g_HudObj)->data, Hud); dial_used = 0;
    i = things_subtitle_is_up(); dial(i); if (i) dial_layer(F5_PTR_GET(view->bitmaps, HudSprite));
    at = dial_used; dial(0);
    for (s = F5_PTR_GET(view->bitmaps, HudSprite); s != NULL; s = F5_PTR_GET(s->next, struct HudSprite)) if (s >= h->menuSpr && s < h->menuSpr + 16) { n++; dial(s - h->menuSpr); dial_layer(s); }
    dial_words[at] = n;
    dial(h->menuState); if (h->menuState != 0) { dial(h->menuPoly.rgba[3]); for (i = 0; i < 12; i++) dialf(((f32 *)MODEL_INST_NODE(F5_PTR_GET(h->logo, ModelInst))->local)[i]); dialf(g_LogoLights.dir.x); dialf(g_LogoLights.dir.y); dialf(g_LogoLights.dir.z); }
    things_words(27, dial_used, dial_words);
}
/* Whether the next key could leave the level. */
int things_menu_quits(void) { Hud *h = F5_PTR_GET(Obj_Get(g_HudObj)->data, Hud); return h->menuId == 3 && h->sel == 0; }
