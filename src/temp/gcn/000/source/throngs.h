/* Made-up throngs of bodies that move and meet, asked of the original's layers of squares: throngs.puck moves the
 * port's the same way. */
#include "Game/cellPyramid.h"
#include "CellMgrParms.h"
#include "JSystem/JKernel/JKRHeap.h"
JKRHeap* JKRHeap::sCurrentHeap;
u32 JKRHeap::getFreeSize() { return 0; }
extern "C" { int errno; f64 pow(f64, f64) { return 0.0; } }
CellMgrParms* CellMgrParms::mInstance;
CellMgrParms::CellMgrParms() : Parameters(nullptr, "CellMgrParms"), mCellParms(this) { }
CellMgrParms::~CellMgrParms() { }

struct Walker;
static Walker** walkers;
static int throng_size;
static bool is_first_tick;
struct Walker : Game::CellObject {
	Vector3f at;
	f32 size;
	int kind, number;
	bool is_due;
	virtual Vector3f getPosition() { return at; }
	virtual void getBoundingSphere(Sys::Sphere& s) { s.mPosition = at; s.mRadius = size; }
	virtual bool collisionUpdatable() { return is_due; }
	virtual bool isPiki() { return kind < 7; }
	virtual bool isNavi() { return kind == 7; }
	virtual bool deferPikiCollision() { return kind < 7 || kind == 9; }
	virtual char* getTypeName() { return nullptr; }
	virtual u16 getObjType() { return 0; }
	virtual void checkCollision(Game::CellObject* other)
	{
		fold((u32)number << 8 | static_cast<Walker*>(other)->number);
		at.x += 0.25f;
	}
};
static f32 quarters(int least, int most) { return (f32)draw_from(least, most) * 0.25f; }

static void throngs()
{
	f32 left = -quarters(0, 4000), near = -quarters(0, 4000);
	int wide = draw_from(200, 6000), deep = draw_from(200, 6000);
	BoundBox2d box;
	box.mMin.x = left; box.mMin.y = near;
	box.mMax.y = near + (f32)deep * 0.25f; box.mMax.x = left + (f32)wide * 0.25f;
	bool is_even = draw_from(0, 2) == 0;
	f32 scale    = is_even ? (f32)(1 << draw_from(4, 6)) : quarters(40, 400);
	Game::CellPyramid& p = *new Game::CellPyramid;
	p.create(box, scale);
	p.clear();
	int cells = 0;
	for (int i = 0; i < p.mLayerCount; i++) cells += p.mLayers[i].mSizeX * p.mLayers[i].mSizeY;
	bool has_room = p.mLayerCount <= 9 && cells <= 32768;
	fold(has_room ? p.mLayerCount : 99);
	if (!has_room) return;
	for (int i = 0; is_even && i < 8; i++) {
		Sys::Sphere s; s.mPosition = Vector3f(0.0f);
		s.mRadius = float_of(bits_of((f32)(1 << draw_from(0, 8)) * scale * 0.5f) + draw_from(0, 12) - 6);
		int layer; Recti r;
		p.calcExtent(s, layer, r);
		fold(layer); fold(r.p2.x);
	}
	Game::cellMgr = &p;
	if (!CellMgrParms::mInstance) { }
	CellMgrParms::mInstance = new CellMgrParms;
	int count = draw_from(2, 120), crowd = draw_from(1, 4), shifts = draw_from(1, 4);
	Walker** all = new Walker*[count];
	for (int i = 0; i < count; i++) {
		all[i] = new Walker;
		all[i]->kind = draw_from(0, 9); all[i]->number = i;
		all[i]->mCollisionBuffer.alloc(all[i], 8);
	}
	for (int tick = 0; tick < 6; tick++) {
		for (int i = 0; i < count; i++) {
			Walker& w = *all[i];
			int what = draw_from(0, 19);
			if (tick == 0 || what < 14) {
				w.at.x = left + quarters(0, wide / crowd); w.at.y = quarters(0, 40); w.at.z = near + quarters(0, deep / crowd);
				w.size = quarters(4, what == 0 ? 600 : what < 4 ? 160 : 40);
			}
			if (what == 19) w.exitCell(); else {
				Sys::Sphere s; s.mPosition = w.at; s.mRadius = w.size;
				int layer; Recti r;
				p.entry(&w, s, layer, r);
				fold(layer); fold(r.p1.x); fold(r.p1.y); fold(r.p2.x); fold(r.p2.y);
				fold(p.getPikiCount(layer, r));
			}
			w.is_due = (i + tick) % shifts == 0;
			if (w.is_due && draw_from(0, 1) == 0) w.mCollisionBuffer.clear();
		}
		/* The port tells first whether its list of meetings was long enough. */
		fold(0);
		Game::CellPyramid::sSpeedUpResolveColl = tick != 0;
		p.resolveCollision();
		for (int i = 0; i < count; i++) {
			fold(all[i]->mCollisionBuffer.mUsedNodeCount);
			for (int k = 0; k < all[i]->mCollisionBuffer.mUsedNodeCount; k++) {
				fold(static_cast<Walker*>(all[i]->mCollisionBuffer.mCollNodes[k].mCellObject)->number);
				fold_plain(all[i]->mCollisionBuffer.mCollNodes[k].mObjDistance);
			}
		}
		for (int k = 0; k < 4; k++) {
			Sys::Sphere s;
			s.mPosition.x = left + quarters(0, wide); s.mPosition.y = 0.0f; s.mPosition.z = near + quarters(0, deep);
			s.mRadius     = quarters(0, 800);
			Game::CellIteratorArg arg(s);
			arg.mOptimise = draw_from(0, 3) == 0;
			Game::CellIterator search(arg);
			CI_LOOP(search) fold(static_cast<Walker*>(*search)->number);
			fold(0xFFFF);
		}
	}
}
