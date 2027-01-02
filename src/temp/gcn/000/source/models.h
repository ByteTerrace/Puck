/* What the original's own model library makes of a file of models: where the joints are, and what stands in the materials.
 * The file is one of `models.py` with its numbers the way round that this processor has them: how many models there are,
 * and then for each its size and its bytes. */
#include "JSystem/J3D/J3DFileBlock.h"
#include "JSystem/J3D/J3DJoint.h"
#include "JSystem/J3D/J3DJointFactory.h"
#include "JSystem/J3D/J3DJointTree.h"
#include "JSystem/J3D/J3DMaterialFactory.h"
#include "JSystem/J3D/J3DMtxBuffer.h"
#include "JSystem/J3D/J3DMtxCalc.h"
#include "JSystem/J3D/J3DSys.h"
#include "JSystem/J3D/J3DTexMtx.h"
#include "JSystem/J3D/J3DTransform.h"

/* Where the original keeps the joint above. The rest of its J3DSys.cpp speaks to the graphics chip. */
Vec J3DSys::mCurrentS;
Vec J3DSys::mParentS;

char* load_file(const char* path, u32& size);

static const char* block_of(const char* b, const char* name)
{
	const char* at = b + 32;
	for (u32 i = 0; i < *(const u32*)(b + 12); i++, at += *(const u32*)(at + 4)) {
		if (at[0] == name[3] && at[1] == name[2] && at[2] == name[1] && at[3] == name[0]) return at;
	}
	return 0;
}
static u32 colour(const GXColor& c) { return c.r | c.g << 8 | c.b << 16 | (u32)c.a << 24; }

static void fold_joints(const char* b)
{
	const J3DJointBlock& block = *(const J3DJointBlock*)block_of(b, "JNT1");
	const char* info           = block_of(b, "INF1");
	J3DJointFactory factory(block);
	u32 count        = *(const u16*)((const char*)&block + 8);
	J3DJoint** all   = new J3DJoint*[count];
	u8* flags        = new u8[count];
	Mtx* frames      = new Mtx[count];
	for (u32 i = 0; i < count; i++) all[i] = factory.create(i);
	/* `makeHierarchy`, for the joints alone. */
	J3DJoint* above[64];
	J3DJoint* last = 0;
	J3DJoint* root = 0;
	u32 depth      = 0;
	above[0]       = 0;
	for (const u16* at = (const u16*)(info + *(const u32*)(info + 0x14)); *at; at += 2) {
		if (*at == 1) above[++depth] = last;
		if (*at == 2) last = above[depth--];
		if (*at == 0x10) {
			last = all[at[1]];
			if (above[depth]) above[depth]->appendChild(last); else root = last;
		}
	}
	J3DMtxBuffer* buffer   = (J3DMtxBuffer*)new char[sizeof(J3DMtxBuffer)];
	buffer->mScaleFlags    = flags;
	buffer->mWorldMatrices = frames;
	J3DMtxCalc::setMtxBuffer(buffer);
	J3DMtxCalc* way;
	switch (*(const u16*)(info + 8) & 15) {
	case 0: way = new J3DMtxCalcNoAnm<J3DMtxCalcCalcTransformBasic, J3DMtxCalcJ3DSysInitBasic>; break;
	case 1: way = new J3DMtxCalcNoAnm<J3DMtxCalcCalcTransformSoftimage, J3DMtxCalcJ3DSysInitSoftimage>; break;
	default: way = new J3DMtxCalcNoAnm<J3DMtxCalcCalcTransformMaya, J3DMtxCalcJ3DSysInitMaya>; break;
	}
	Mtx level;
	PSMTXIdentity(level);
	Vec ones = { 1.0f, 1.0f, 1.0f };
	way->init(ones, level);
	root->setCurrentMtxCalc(way);
	root->recursiveCalc();
	for (u32 i = 0; i < count; i++) for (int k = 0; k < 12; k++) fold_plain(frames[i][k / 4][k % 4]);
}

static void fold_material(const J3DMaterialFactory& f, int i)
{
	const J3DMaterialInitData& d = f.mInitData[f.mMatRemapTable[i]];
	u32 stages = f.newTevStageNum(i), places = f.newTexGenNum(i);
	fold(stages); fold(places); fold(f.newColorChanNum(i)); fold(f.newCullMode(i) & 3);
	for (int k = 0; k < 2; k++) fold(colour(f.newMatColor(i, k)));
	for (int k = 0; k < 4; k++) fold(f.newColorChan(i, k).mChanCtrl);
	for (int k = 0; k < 4; k++) fold(colour(f.newTevKColor(i, k)));
	for (int k = 0; k < 4; k++) { J3DGXColorS10 c = f.newTevColor(i, k); fold((u16)c.r | (u32)(u16)c.g << 16); fold((u16)c.b | (u32)(u16)c.a << 16); }
	for (int k = 0; k < 8; k++) fold(f.newTexNo(i, k));
	for (int k = 0; k < 16; k++) {
		J3DTevOrder o = f.newTevOrder(i, k);
		fold(o.mTexCoordID | o.mTexMapID << 8 | o.mChannelID << 16);
		J3DTevStage s = f.newTevStage(i, k);
		/* As `createNormalMaterial` goes on. */
		if (d.mTevSwapModeInfoIndex[k] != 0xFFFF) {
			s.setTexSel(f.mTevSwapModeInfo[d.mTevSwapModeInfoIndex[k]].mTexSel);
			s.setRasSel(f.mTevSwapModeInfo[d.mTevSwapModeInfoIndex[k]].mRasSel);
		}
		fold(s.mTevColorOp << 16 | s.mTevColorAB << 8 | s.mTevColorCD);
		fold(s.mTevAlphaOp << 16 | s.mTevAlphaAB << 8 | s.mTevSwapModeInfo);
		fold((d.mTevKColorSels[k] != 0xff ? d.mTevKColorSels[k] : 0xc) | (d.mTevKAlphaSels[k] != 0xff ? d.mTevKAlphaSels[k] : 0x1C) << 8);
	}
	for (int k = 0; k < 4; k++) fold(f.newTevSwapModeTable(i, k).mTevSwapID);
	J3DAlphaComp a = f.newAlphaComp(i);
	/* Without one the original looks far behind its table. Here every alpha passes. */
	if (a.mAlphaCmpID == 0xFFFF) a.mAlphaCmpID = 0xE7;
	fold(a.mAlphaCmpID | (u32)a.mRef0 << 16 | (u32)a.mRef1 << 24);
	for (int k = 0; k < 8; k++) { J3DTexCoord c = f.newTexCoord(i, k); fold(c.mTexGenType | c.mTexGenSrc << 8 | c.mTexGenMtx << 16); }
	for (int k = 0; k < 8; k++) {
		J3DTexMtx* m = f.newTexMtx(i, k);
		fold(m != 0);
		if (!m) continue;
		Mtx level;
		PSMTXIdentity(level);
		m->calcTexMtx(level);
		for (int n = 0; n < 12; n++) fold_plain(m->mMtx[n / 4][n % 4]);
	}
}

static int ask_models(const char* path)
{
	u32 size;
	char* file = load_file(path, size);
	if (!file) return 1;
	char* at = file + 4;
	for (u32 n = 0; n < *(u32*)file; n++) {
		const char* b = at + 4;
		at += 4 + *(u32*)at;
		say_number(n); digest = 2166136261u;
		if (shows) say("\n");
		fold_joints(b); say(" joints "); say_hexadecimal(digest);
		digest = 2166136261u;
		const J3DMaterialBlock& block = *(const J3DMaterialBlock*)block_of(b, "MAT3");
		J3DMaterialFactory f(block);
		for (int i = 0; i < block.mNumMaterials; i++) { if (shows) say("\n"); fold_material(f, i); }
		say(" materials "); say_hexadecimal(digest); say("\n");
		give_all_back();
	}
	return 0;
}
