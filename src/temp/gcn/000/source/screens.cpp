/* What the original's own flat screens (J2D) make of a file of screens.py with its numbers the way round that this processor
 * has them: of each screen, for each picture of it, what stands in its panes, in its materials, and what it draws. */
#include "JSystem/J2D/J2DAnm.h"
#include "JSystem/J2D/J2DAnmLoader.h"
#include "JSystem/J2D/J2DGrafContext.h"
#include "JSystem/J2D/J2DManage.h"
#include "JSystem/J2D/J2DMaterial.h"
#include "JSystem/J2D/J2DPicture.h"
#include "JSystem/J2D/J2DPrint.h"
#include "JSystem/J2D/J2DScreen.h"
#include "JSystem/J2D/J2DTextBox.h"
#include "JSystem/J2D/J2DWindow.h"
#include "JSystem/JKernel/JKRArchive.h"
#include "JSystem/JKernel/JKRFileLoader.h"
#include "JSystem/JSupport/JSUStream.h"
#include "JSystem/JUtility/JUTTexture.h"
#include "draws.h"
extern "C" int sscanf(const char*, const char*, ...);

char* load_file(const char* path, u32& size);
void give_all_back();
void* operator new(size_t size, int) { return operator new(size); }
void* operator new[](size_t size, int) { return operator new(size); }
void* operator new(size_t size, JKRHeap*, int) { return operator new(size); }
void* operator new[](size_t size, JKRHeap*, int) { return operator new(size); }

/* ---- What the folder of a screen holds */
static const char* places[64];
static const char* things[64];
static u32 thing_count;
static void* thing(const char* name)
{
	for (u32 i = 0; i < thing_count; i++) if (!strcmp(places[i], name)) return (void*)things[i];
	return 0;
}
void* JKRArchive::getGlbResource(u32, const char* name, JKRArchive*) { return thing(name); }
void* JKRFileLoader::getGlbResource(const char* name) { return thing(name); }
void* JKRFileLoader::getGlbResource(const char* name, JKRFileLoader*) { return thing(name); }

/* ---- The graphics chip */
PPCWGPipe chip;
static Mtx frame_now;
static u32 places_now, alpha_now;
void to_chip(unsigned w) { fold(w); }
extern "C" {
void GXLoadPosMtxImm(Mtx m, u32) { memcpy(frame_now, m, 48); }
void GXSetNumTexGens(u8 n) { places_now = n; }
void GXSetChanMatColor(GXChannelID which, GXColor c) { if (which == GX_COLOR0A0 || which == GX_ALPHA0) alpha_now = c.a; }
void GXBegin(GXPrimitive, GXVtxFmt, u16)
{
	if (shows) say("corners\n");
	for (int i = 0; i < 12; i++) fold_plain(frame_now[i / 4][i % 4]);
	fold(places_now); fold(alpha_now);
}
}

/* ---- What stands in things */
static J2DPane* all[1024];
static int pane_count;
static void find_all(J2DPane* p)
{
	all[pane_count++] = p;
	for (J2DPane* q = p->getFirstChildPane(); q; q = q->getNextChildPane()) find_all(q);
}
static void fold_pane(J2DPane* p)
{
	if (shows) { say("pane "); say_number(p->mTag & 0xffff); say("\n"); }
	fold(p->mBloBlockType);
	fold(p->mIsVisible | p->mAlpha << 8 | p->mBasePosition << 16 | p->mIsInfluencedAlpha << 24);
	fold((u32)p->mTag); fold((u32)(p->mTag >> 32));
	const f32 some[] = { p->mBounds.i.x, p->mBounds.i.y, p->mBounds.f.x, p->mBounds.f.y, p->mTranslateX, p->mTranslateY, p->mScaleX, p->mScaleY,
		                 p->mAngleX, p->mAngleY, p->mAngleZ, p->mRotateOffsetX, p->mRotateOffsetY };
	for (f32 x : some) fold_plain(x);
	for (int i = 0; i < 12; i++) fold_plain(p->mPositionMtx[i / 4][i % 4]);
	if (p->mBloBlockType == 'PIC2') {
		J2DPictureEx* q = (J2DPictureEx*)p;
		for (int i = 0; i < 4; i++) { fold((u32)q->mCornerColors[i]); fold((u16)q->mTexCoords[i].x | (u16)q->mTexCoords[i].y << 16); }
	}
	if (p->mBloBlockType == 'WIN2') {
		J2DWindowEx* q = (J2DWindowEx*)p;
		fold((u32)q->mContentsColorA); fold((u32)q->mContentsColorB); fold((u32)q->mContentsColorC); fold((u32)q->mContentsColorD);
	}
}
static void fold_after(J2DPane* p)
{
	fold(p->mColorAlpha);
	const f32 some[] = { p->mGlobalBounds.i.x, p->mGlobalBounds.i.y, p->mGlobalBounds.f.x, p->mGlobalBounds.f.y };
	for (f32 x : some) fold_plain(x);
	for (int i = 0; i < 12; i++) fold_plain(p->mGlobalMtx[i / 4][i % 4]);
	for (int i = 0; i < 4; i++) { JGeometry::TVec3f v = p->getGlbVtx(i); fold_plain(v.x); fold_plain(v.y); fold_plain(v.z); }
}
static u32 number_of_picture(JUTTexture* t)
{
	if (!t || !t->mTexInfo) return 0xffff;
	for (u32 i = 0; i < thing_count; i++) if (things[i] == (const char*)t->mTexInfo) return i;
	return 0xfffe;
}
static void fold_material(J2DMaterial& m, int n)
{
	if (shows) { say("material "); say_number(n); say("\n"); }
	J2DColorBlock& c = *m.getColorBlock();
	fold(m.mMaterialAlphaCalc | c.mCullMode << 8 | c.mChannelCount << 16 | m.mTexGenBlock.mTexGenNum << 24);
	for (int i = 0; i < 2; i++) fold((u32)c.mColors[i]);
	for (int i = 0; i < 4; i++) fold(c.mChannels[i].getMatSrc());
	for (int i = 0; i < 8; i++) { J2DTexCoordInfo& g = m.mTexGenBlock.mTexCoords[i].mTexCoordInfo; fold(g.mTexGenType | g.mTexGenSrc << 8 | g.mTexGenMtx << 16); }
	for (int i = 0; i < 8; i++) {
		J2DTexMtx* f = m.mTexGenBlock.mTexMtxes[i];
		fold(f != 0);
		if (!f) continue;
		fold(f->mInfo.mTexMtxType | f->mInfo.mTexMtxDCC << 8);
		for (int k = 0; k < 12; k++) fold_plain(f->mMtx[k / 4][k % 4]);
	}
	J2DTevBlock& t = *m.getTevBlock();
	u32 most       = t.getMaxStage();
	fold(most | t.getTevStageNum() << 8);
	for (u32 i = 0; i < most && i < 8; i++) { fold(t.getTexNo(i)); fold(number_of_picture(t.getTexture(i))); }
	fold(t.getFontNo());
	for (u32 i = 0; i < most; i++) {
		J2DTevOrderInfo& o = t.getTevOrder(i)->mTevOrderInfo;
		J2DTevStage& s     = *t.getTevStage(i);
		fold(o.mTexCoord | o.mTexMap << 8 | o.mColor << 16);
		fold(s._01 | s._02 << 8 | s._03 << 16); fold(s._05 | s._06 << 8 | s._07 << 16);
		fold(t.getTevKColorSel(i) | t.getTevKAlphaSel(i) << 8);
	}
	for (int i = 0; i < 4; i++) { J2DGXColorS10& r = *t.getTevColor(i); fold((u16)r.r | (u16)r.g << 16); fold((u16)r.b | (u16)r.a << 16); }
	for (int i = 0; i < 4; i++) fold((u32)*t.getTevKColor(i));
	for (int i = 0; i < 4; i++) fold(t.getTevSwapModeTable(i)->_00);
	J2DPEBlock& e = *m.getPEBlock();
	fold(e.mAlphaComp.mAlphaCmp | e.mAlphaComp.mRef0 << 16 | e.mAlphaComp.mRef1 << 24);
	fold(e.mBlendInfo.mType | e.mBlendInfo.mSrcFactor << 8 | e.mBlendInfo.mDestFactor << 16 | e.mBlendInfo.mOp << 24);
	fold(e.mDither);
}
static void act(J2DPane* p, u32 what, const f32* a, const u32* w)
{
	static const J2DRotateAxis axes[] = { J2DROTATE_X, J2DROTATE_Y, J2DROTATE_Z };
	bool is_picture = p->mBloBlockType == 'PIC2', is_text = p->mBloBlockType == 'TBX2';
	switch (what) {
	case 0: p->setAlpha(w[0]); break;
	case 1: if (w[0]) p->show(); else p->hide(); break;
	case 2: p->updateScale(a[0], a[1]); break;
	case 3: p->rotate(a[0], a[1], axes[w[2]], a[3]); break;
	case 4: p->setOffset(a[0], a[1]); break;
	case 5: p->add(a[0], a[1]); break;
	case 6: p->move(a[0], a[1]); break;
	case 7: p->resize(a[0], a[1]); break;
	case 8: p->setBasePosition((J2DBasePosition)w[0]); break;
	case 9: p->setInfluencedAlpha(w[0], w[1]); break;
	case 10: ((J2DPictureEx*)p)->changeTexture((const ResTIMG*)things[w[0]], (u8)0); break;
	case 11:
		if (is_picture) ((J2DPictureEx*)p)->setBlackWhite(w[0], w[1]);
		else if (is_text) ((J2DTextBoxEx*)p)->setBlackWhite(w[0], w[1]);
		else ((J2DWindowEx*)p)->setBlackWhite(w[0], w[1]);
		break;
	case 12: for (int i = 0; i < 4; i++) ((J2DPictureEx*)p)->mCornerColors[i] = JUtility::TColor(w[i]); break;
	case 13: p->setAngle(a[0]); break;
	}
}
static void tell(const char* what) { say(what); say_hexadecimal(digest); digest = 2166136261u; }
static void one_case(const u32* w, u32 n)
{
	const char* body = (const char*)(w + 1 + *w);
	w++;
	u32 flags = *w++;
	const char* blo = body + *w++;
	u32 size = *w++, move_count = *w++;
	const u32* moves = w;
	w += move_count * 3;
	thing_count = *w++;
	for (u32 i = 0; i < thing_count; i++) { places[i] = body + *w++; things[i] = body + *w++; }
	J2DPrint::mStrBuff = 0;
	J2DScreen& s = *new J2DScreen;
	JSUMemoryInputStream stream(blo, size);
	bool is_good = s.private_set(&stream, flags, (JKRArchive*)4);
	pane_count   = 0;
	find_all(&s);
	J2DAnmBase* movement[32];
	for (u32 i = 0; i < move_count; i++) {
		u64 tag     = (u64)moves[i * 3] << 32 | moves[i * 3 + 1];
		movement[i] = J2DAnmLoaderDataBase::load(body + moves[i * 3 + 2]);
		if (tag) s.search(tag)->setAnimation(movement[i]); else s.setAnimation(movement[i]);
	}
	u32 times = *w++;
	for (u32 t = 0; t < times; t++) {
		for (u32 i = 0; i < move_count; i++) movement[i]->setFrame(*(const f32*)w++);
		s.animation();
		for (u32 k = *w++; k; k--, w += 10) act(all[w[1] + 1 < (u32)pane_count ? w[1] + 1 : 0], w[0], (const f32*)(w + 2), w + 6);
		say_number(n); say(" "); say_number(t); say(is_good ? " good" : " bad"); say(" "); say_number(pane_count);
		digest = 2166136261u;
		if (shows) say("\n");
		for (int i = 0; i < pane_count; i++) fold_pane(all[i]);
		tell(" panes ");
		if (shows) say("\n");
		for (u32 i = 0; i < s.mMaterialCount; i++) fold_material(s.mMaterials[i], i);
		tell(" materials ");
		if (shows) say("\n");
		J2DOrthoGraph graf(0.0f, 0.0f, 640.0f, 480.0f, -1.0f, 1.0f);
		graf.setPort();
		places_now = alpha_now = 0;
		s.draw(0.0f, 0.0f, &graf);
		tell(" drawn ");
		if (shows) say("\n");
		for (int i = 0; i < pane_count; i++) { if (shows) say("after\n"); fold_after(all[i]); }
		tell(" after "); say("\n");
	}
}
/* reference <file> [one] */
int ask(int argc, char** argv)
{
	u32 size;
	char* file = argc > 1 ? load_file(argv[1], size) : 0;
	if (!file) return 1;
	int only = -1;
	if (argc > 2) { sscanf(argv[2], "%d", &only); shows = true; }
	char* at = file + 4;
	for (u32 n = 0; n < *(u32*)file; n++) {
		const u32* w = (const u32*)(at + 4);
		at += 4 + *(u32*)at;
		if (only < 0 || only == (int)n) one_case(w, n);
		give_all_back();
	}
	return 0;
}
