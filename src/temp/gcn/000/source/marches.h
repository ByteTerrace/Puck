/* Made-up squads that walk behind a captain over made-up ground, with the original's own Pikmin, captain, plate, ground
 * and layers of squares: marches.puck does the same with the port's. What has no part in how they walk stands still:
 * models, their movements, sounds and lights. The ball that others bump into stands where the Pikmin does, and not where
 * the first joint of its model is, since that comes from the disc. */
#include "Game/PikiMgr.h"
#include "Game/PikiState.h"
#include "Game/NaviState.h"
#include "Game/NaviParms.h"
#include "Game/AIConstants.h"
#include "Game/Footmark.h"
#include "Game/gamePlayData.h"
#include "Game/gameStat.h"
#include "Game/MoviePlayer.h"
#include "PikiAI.h"
#include "System.h"
#include "SysTimers.h"
#include "CollInfo.h"

static int starts, trips, puffs;
static Matrixf unmoved;

System* sys;
void SysTimers::_start(char*, bool) { }
void SysTimers::_stop(char*) { }
namespace Game {
void Creature::updateLOD(AILODParm&) { }
bool PlayData::isDemoFlag(int) { return true; }
void FakePiki::updateWalkAnimation() { }
static char all_motions[2][sizeof(SysShape::AnimInfo)];
void Piki::startMotion(int id, int, SysShape::MotionListener*, SysShape::MotionListener*)
{
	/* The one movement that somebody asks for again is that of the arms. */
	SysShape::AnimInfo* a = (SysShape::AnimInfo*)all_motions[id == IPikiAnims::PICKLOOP];
	a->mId = id;
	mAnimator.mSelfAnimator.mAnimInfo = a;
	mAnimator.mSelfAnimator.mFlags = 0;
	starts++;
}
void Piki::setPastel(bool) { }
void Piki::setFreeLightEffect(bool) { }
bool Piki::invokeAI(CollEvent*, bool) { return false; }
void PikiFSM::init(Piki*) { }
void PikiFSM::transit(Piki*, int, StateArg*) { trips++; }
MoviePlayer* moviePlayer;
AIConstants* _aiConstants;
NaviMgr* naviMgr;
PikiMgr* pikiMgr;
ShadowMgr* shadowMgr;
bool BaseHIOParms::sTekiChappyFlag;
AILODParm::AILODParm() { }
WaterBox* MapMgr::findWater(Sys::Sphere&) { return nullptr; }
bool OlimarData::hasItem(int) { return false; }
PlayData* playData;
Piki::Piki() { }
Navi::Navi() { }
}
namespace efx {
void createSimpleWalkwater(Vector3f&) { puffs++; }
void createSimpleWalksmoke(Vector3f&) { puffs++; }
}
namespace SysShape {
bool Animator::verbose;
void Animator::animate(f32) { }
Model::Model(J3DModelData*, u32, u32) { }
}
namespace PikiAI {
void Action::getInfo(char*) { }
Action::Action(Game::Piki* p) : mParent(p) { }
Action* Brain::getCurrAction() { return mActionId < 0 ? nullptr : mActions[mActionId]; }
}
PikiAnimator::PikiAnimator() { }
Mtx J3DSys::mCurrentMtx;
extern "C" {
int abs(int x) { return x < 0 ? -x : x; }
}

/* An object that nobody has built, of which all is 0. */
template <typename T> static T* blank(int more = 0) { return (T*)new char[sizeof(T) + more]; }
/* A function of a table for objects of which only a few are asked, and those do nothing. */
static void nothing() { }
struct Shape : SysShape::Model {
	Matrixf* where;
	Shape(Matrixf* m) : Model(nullptr, 0, 0), where(m)
	{
		mJ3dModel     = blank<J3DModel>();
		void** table  = new void*[64];
		for (int i = 0; i < 64; i++) table[i] = (void*)nothing;
		*(void***)mJ3dModel = table;
		J3DModelData* d = mJ3dModel->mModelData = blank<J3DModelData>();
		d->mJointTree.mJoints = new J3DJoint*[5];
		for (int i = 0; i < 5; i++) d->mJointTree.mJoints[i] = blank<J3DJoint>();
	}
	virtual Matrixf* getMatrix(int) { return where; }
};
struct Walks : Game::PikiState {
	Walks() : PikiState(Game::PIKISTATE_Walk, nullptr) { }
	virtual bool aiActive() { return true; }
};
struct Leads : Game::NaviState { Leads() : NaviState(Game::NSID_Walk) { } };

static void stand(Game::FakePiki& w)
{
	w.mCollTree = new CollTree;
	w.mMass     = 100.0f;
	w.mScale    = Vector3f(1.0f);
	w.mFlags.clear();
	w.mFlags.set(Game::CF_IsAtari | Game::CF_IsAlive | Game::CF_IsCollisionFlick);
	w.clearStick();
	w.mModel = new Shape(&w.mBaseTrMatrix);
	w.mBoundingSphere.mRadius = 4.0f;
	w.mCollTree->createSingleSphere(w.mModel, 0, w.mBoundingSphere, nullptr);
	w.mRoomIndex = -1;
}

static void marches()
{
	using namespace Game;
	Ground& g = make_ground();
	bool has_floor = draw_from(0, 4) != 0;
	RoomMapMgr& m = hold(g, has_floor);
	m.mBoundbox.mMin = Vector3f(0.0f); m.mBoundbox.mMax = Vector3f(g.wide, 0.0f, g.deep);
	m.mTriangle.mTrianglePlane.mNormal = Vector3f(0.0f, 1.0f, 0.0f);
	mapMgr = &m;
	BoundBox2d box;
	box.mMin.x = 0.0f; box.mMin.y = 0.0f; box.mMax.x = g.wide; box.mMax.y = g.deep;
	cellMgr = new CellPyramid;
	cellMgr->create(box, 64.0f);
	cellMgr->clear();
	CellMgrParms::mInstance = new CellMgrParms;
	srand(draw());
	sys              = blank<System>();
	sys->mTimers     = blank<SysTimers>();
	sys->mDeltaTime  = 1.0f / 30.0f;
	_aiConstants     = blank<AIConstants>();
	_aiConstants->mGravity.mData = (f32)draw_from(200, 900);
	gameSystem              = blank<GameSystem>();
	gameSystem->mIsInCave   = true;
	gameSystem->mIsFrozen   = true;
	gameSystem->mFrameTimer = 100;
	moviePlayer             = blank<MoviePlayer>();
	playData                = blank<PlayData>();
	pikiMgr                 = blank<PikiMgr>();
	pikiMgr->mParms         = new PikiParms;
	naviMgr                 = blank<NaviMgr>();
	naviMgr->mNaviParms     = new NaviParms;
	GameStat::formationPikis.clear();

	int count = draw_from(1, draw_from(1, 99)) + 1, spread = draw_from(0, 3);
	f32 x = g.wide * ((f32)draw_from(0, 100) * 0.01f), z = g.deep * ((f32)draw_from(0, 100) * 0.01f);
	Navi& captain  = *new Navi;
	FakePiki** all = new FakePiki*[count];
	int* leaves    = new int[count];
	PikiAI::ActFormation** ways = new PikiAI::ActFormation*[count];
	captain.mObjectTypeID = OBJTYPE_Navi;
	captain.mCPlateMgr    = new CPlate(101);
	captain.mCPlateMgr->mMaxRadius = 0.0f;
	captain.mFootmarks    = new Footmarks;
	captain.mFootmarks->alloc(16);
	captain.mParms        = naviMgr->mNaviParms;
	captain.mCurrentState = new Leads;
	Walks* walks = new Walks;
	for (int i = 0; i < count; i++) {
		Piki* p = i ? new Piki : nullptr;
		FakePiki& w = *(all[i] = i ? (FakePiki*)p : &captain);
		stand(w);
		int kind = draw_from(0, 19);
		if (kind < spread) { w.mPosition.x = halves(1600); w.mPosition.z = halves(1600); }
		else { w.mPosition.x = x + (halves(200) - 50.0f); w.mPosition.z = z + (halves(200) - 50.0f); }
		w.mPosition.y = halves(140);
		w.mPreviousPosition         = w.mPosition;
		w.mBoundingSphere.mPosition = w.mPosition;
		w.mFaceDir                  = TAU * ((f32)draw_from(0, 99) * 0.01f);
		if (i == 0) w.mMass = (f32)draw_from(0, 1);
		int color = draw_from(0, 5), leaf = draw_from(0, 2);
		if (i == 0) continue;
		p->mObjectTypeID = OBJTYPE_Piki;
		p->mPikiKind     = color;
		p->mHappaKind    = leaf;
		p->mIsDoped      = -1;
		p->mParms        = pikiMgr->mParms;
		p->mNavi         = &captain;
		p->mFsm          = new PikiFSM;
		p->mCurrentState = walks;
		p->mBrain        = blank<PikiAI::Brain>();
		p->mBrain->mActions    = new PikiAI::Action*[1];
		p->mBrain->mActions[0] = ways[i] = new PikiAI::ActFormation(p);
		PikiAI::ActFormationInitArg arg(&captain, false);
		ways[i]->init(&arg);
	}
	CPlate& plate = *captain.mCPlateMgr;
	int ticks = draw_from(4, 60), shifts = draw_from(1, 4);
	if (count < 10) ticks *= 8;
	for (int n = 0; n < ticks; n++) {
		if (n == 0 || draw_from(0, 7) == 0) {
			int what = draw_from(0, 9);
			captain.mTargetVelocity = Vector3f(0.0f);
			if (what > 2) { captain.mTargetVelocity.x = (f32)(draw_from(0, 320) - 160); captain.mTargetVelocity.z = (f32)(draw_from(0, 320) - 160); }
			captain.mCommandOn2       = draw_from(0, 4) == 0;
			captain.mCommandOn1       = draw_from(0, 2) == 0;
			captain.mCStickPosition.x = draw_from(0, 3) == 0 ? 1.0f : 0.0f;
			captain.mSceneAnimationTimer = what > 2 ? 0.0f : halves(20);
		}
		captain.mSceneAnimationTimer += sys->mDeltaTime;
		int since = (int)gameSystem->mFrameTimer - captain.mFootmarks->mLastUpdateTime;
		if (since > 10 || since < -10) {
			Footmark mark;
			mark.mPosition = captain.getPosition();
			captain.mFootmarks->add(mark);
		}
		f32 strength = captain.mCStickPosition.x != 0.0f ? (f32)draw_from(0, 100) * 0.01f : 0.0f;
		plate.refresh(plate.mSlotCount, strength);
		Vector3f at = captain.getPosition();
		plate.setPos(at, captain.mFaceDir + PI, captain.mVelocity, 1.0f);
		starts = trips = puffs = 0;
		for (int i = 1; i < count; i++) {
			if (ways[i] && ways[i]->exec() == PikiAI::ACTEXEC_Fail) {
				ways[i]->cleanup();
				ways[i] = nullptr;
				static_cast<Piki*>(all[i])->mBrain->mActionId = -1;
				all[i]->mTargetVelocity = Vector3f(0.0f);
			}
		}
		for (int i = 0; i < count; i++) all[i]->mUpdateContext.mDoForceActive = i == 0 || (i + n) % shifts == 0;
		for (int i = 0; i < count; i++) all[i]->FakePiki::doAnimation();
		CellPyramid::sSpeedUpResolveColl = n != 0;
		cellMgr->resolveCollision();
		for (int i = 0; i < count; i++) all[i]->FakePiki::doSimulation(sys->mDeltaTime);
		gameSystem->mFrameTimer++;
		for (int i = 0; i < count; i++) {
			if (all[i]->mPosition.y < -200.0f) { all[i]->mPosition.y = 100.0f; all[i]->mBoundingSphere.mPosition.y = 100.0f; all[i]->mVelocity.y = 0.0f; }
		}
		for (int i = 0; i < count; i++) {
			FakePiki& w = *all[i];
			fold_spot(w.mPosition); fold_spot(w.mVelocity); fold_spot(w.mTargetVelocity); fold_plain(w.mFaceDir);
			fold(!w.mFloorTriangle ? -1 : w.mFloorTriangle == &m.mTriangle ? -2 : w.mFloorTriangle - g.faces.mObjects);
			if (i == 0) continue;
			fold(ways[i] ? 1 : 0);
			if (!ways[i]) continue;
			PikiAI::ActFormation& f = *ways[i];
			fold(f.mSlotID); fold(f.mDistanceType); fold(f.mSortState * 256 + f.mHasLostNumbness); fold(f.mTouchingWallTimer);
			fold(f.mFootmarkFlags); fold_plain(f.mTripCheckMoveDist);
		}
		fold(starts); fold(trips); fold(puffs);
	}
	fold(rand());
}
