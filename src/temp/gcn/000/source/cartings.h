/* Made-up loads that made-up Pikmin carry over made-up ground and between made-up stops, with the original's own load,
 * places, actions and search: cartings.puck does the same with the port's. The load is one that never rolls ("never" in
 * its file, or any one far from the camera). How far the movement of arms has come is drawn, since movements come from the
 * disc, and the test itself sends Pikmin to the load and calls them off. */
#include "Game/pelletMgr.h"
#include "Game/PelletCarry.h"
#include "Game/Entities/ItemOnyon.h"
#include "Game/pathfinder.h"
#include "Game/Stickers.h"
#include "CarryInfo.h"

static bool has_arrived;
static Game::MapRoom* any_room;
CarryInfoMgr* carryInfoMgr;
CarryInfoList* CarryInfoMgr::appear(CarryInfoOwner*) { return nullptr; }
namespace Game {
void PelletFSM::init(Pellet*) { }
bool Pellet::stimulate(Interaction&) { has_arrived = true; setAlive(false); return true; }
BaseItem::BaseItem(int) { }
Onyon::Onyon() : BaseItem(0) { }
void Piki::startSound(Creature*, u32, bool) { }
/* Where its table of functions stands. */
void Onyon::onInit(CreatureInitArg*) { }
Vector3f Onyon::getGoalPos() { return mPosition; }
bool PlayData::hasBootContainer(int) { return true; }
s16 RoomMapMgr::findRoomIndex(Sys::Sphere&) { return -1; }
MapRoom* RoomMapMgr::getMapRoom(s16) { return any_room; }
namespace ItemOnyon {
Mgr* mgr;
Onyon* Mgr::getOnyon(int kind) { return mOnyons[kind]; }
}
}
namespace SysShape {
void Animator::setCurrFrame(f32) { }
void Animator::startAnim(int, MotionListener*) { mFlags = 0; }
}
u32 System::heapStatusStart(char*, JKRHeap*) { return 0; }
void System::heapStatusEnd(char*) { }

/* The original writes the way down for somebody to read. */
extern "C" int sprintf(char* s, const char*, ...) { *s = 0; return 0; }

struct Thing : Game::Pellet {
	u8 kind;
	Thing() { }
	virtual u8 getKind() { return kind; }
};

static void make_stops(Game::GameRouteMgr& m, Ground& g)
{
	int wide = draw_from(2, 8), deep = draw_from(1, 6), odds = draw_from(3, 40);
	m.mCount     = wide * deep;
	m.mWayPoints = new Game::WayPoint[m.mCount];
	for (int i = 0; i < m.mCount; i++) {
		Game::WayPoint& w = m.mWayPoints[i];
		int column = i % wide, row = i / wide;
		f32 x = (f32)(column * 100 + draw_from(0, 99)); x = x / (f32)(wide * 100);
		f32 z = (f32)(row * 100 + draw_from(0, 99)); z = z / (f32)(deep * 100);
		w.mIndex      = i;
		w.mPosition.y = halves(80);
		w.mPosition.x = g.wide * x;
		w.mPosition.z = g.deep * z;
		w.mRadius     = (f32)draw_from(10, 60);
		for (int k = 0; k < 4; k++) {
			bool is_there = draw_from(0, 9) != 0;
			if (i == 0 && k == 0) is_there = true;
			if (!is_there) continue;
			int to = k == 0 && column + 1 < wide ? i + 1 : k == 1 && column > 0 ? i - 1 : k == 2 && row + 1 < deep ? i + wide : k == 3 && row > 0 ? i - wide : -1;
			if (to >= 0) w.mFromLinks[w.mNumFromLinks++] = to;
		}
		bool closed = draw_from(0, odds) == 1;
		if (closed && i > 1) w.setFlag(Game::WPF_Closed);
		if (draw_from(0, odds) == 1) w.setFlag(Game::WPF_Water);
		if (draw_from(0, odds) == 1) w.setFlag(Game::WPF_Bridge);
		if (draw_from(0, odds) == 1) w.setFlag(Game::WPF_Unvisited);
	}
}
static Game::Onyon* make_goal(Game::GameRouteMgr& m, bool is_there)
{
	int stop = draw_from(0, m.mCount - 1);
	Vector3f off;
	off.x = halves(80) - 20.0f; off.y = 0.0f; off.z = halves(80) - 20.0f;
	if (!is_there) return nullptr;
	Game::Onyon* o   = new Game::Onyon;
	o->mGoalWayPoint = &m.mWayPoints[stop];
	o->mPosition     = o->mGoalWayPoint->mPosition + off;
	return o;
}

static void cartings()
{
	using namespace Game;
	Ground& g = make_ground();
	bool has_floor = draw_from(0, 4) != 0;
	RoomMapMgr& m = hold(g, has_floor);
	m.mBoundbox.mMin = Vector3f(0.0f); m.mBoundbox.mMax = Vector3f(g.wide, 0.0f, g.deep);
	m.mTriangle.mTrianglePlane.mNormal = Vector3f(0.0f, 1.0f, 0.0f);
	/* One room that is all of the ground, for the one question that the original asks of each room. */
	MapRoom& room = *(any_room = new MapRoom);
	room.mIsVisited = true;
	room._190.mPosition = Vector3f(0.0f); room._190.mRadius = 1000000.0f;
	PSMTXIdentity(room.mInvRoomSpaceMtx.mMatrix.mtxView);
	room.mUnit = blank<MapUnit>();
	room.mUnit->mCollision.mDivider = &g.grid;
	m.mRoomMgr.mArray = &room; m.mRoomMgr.mMax = 1; m.mRoomMgr.mOpenIds = new u8[1]; m.mRoomMgr.mOpenIds[0] = 0;
	mapMgr = &m;
	BoundBox2d box;
	box.mMin.x = 0.0f; box.mMin.y = 0.0f; box.mMax.x = g.wide; box.mMax.y = g.deep;
	cellMgr = new CellPyramid;
	cellMgr->create(box, 64.0f);
	cellMgr->clear();
	CellMgrParms::mInstance = new CellMgrParms;
	srand(draw());
	sys             = blank<System>();
	sys->mTimers    = blank<SysTimers>();
	sys->mDeltaTime = 1.0f / 30.0f;
	_aiConstants    = blank<AIConstants>();
	_aiConstants->mGravity.mData = (f32)draw_from(200, 900);
	gameSystem             = blank<GameSystem>();
	gameSystem->mIsInCave  = true;
	gameSystem->mIsFrozen  = true;
	gameSystem->setFlag(GAMESYS_IsGameWorldActive);
	moviePlayer     = blank<MoviePlayer>();
	playData        = blank<PlayData>();
	pikiMgr         = blank<PikiMgr>();
	pikiMgr->mParms = new PikiParms;
	pelletMgr       = blank<PelletMgr>();
	GameStat::formationPikis.clear();
	GameStat::workPikis.clear();
	Stickers::initialise();

	GameRouteMgr& stops = *new GameRouteMgr;
	make_stops(stops, g);
	m.mRouteMgr = &stops;
	testPathfinder = new Pathfinder;
	testPathfinder->create(41, &stops);
	ItemOnyon::mgr = blank<ItemOnyon::Mgr>();
	for (int k = 0; k < 3; k++) { bool is_there = draw_from(0, 3) != 0; ItemOnyon::mgr->mOnyons[k] = make_goal(stops, is_there); }
	ItemOnyon::mgr->mPod = make_goal(stops, true);

	int least = draw_from(1, draw_from(1, 20));
	Thing& load = *new Thing;
	load.kind    = draw_from(0, 1) == 0 ? PelletType::Treasure : PelletType::Number;
	load.mConfig = blank<PelletConfig>();
	PelletConfig::TParms& parms = load.mConfig->mParams;
	parms.mMin.mData            = least;
	parms.mMax.mData            = least + draw_from(0, 20);
	parms.mHeight.mData         = (f32)draw_from(4, 60);
	int widest                  = draw_from(0, 7) == 0 ? 200 : 50;
	parms.mRadius.mData         = (f32)draw_from(4, widest);
	parms.mPRadius.mData        = parms.mRadius.mData + (f32)draw_from(0, 12);
	parms.mInertiaScaling.mData = 1.0f;
	load.mSlotCount             = parms.mMax.mData;
	load.mDynamicType           = 2;
	load.mPelletFlag            = Pellet::FLAG_NONE;
	load.mIsBounced             = true;
	load.mScale                 = Vector3f(1.0f);
	load.mFlags.clear();
	load.mFlags.set(CF_IsAtari | CF_IsAlive | CF_IsCollisionFlick);
	load.clearStick();
	load.mModel = new Shape(&load.mBaseTrMatrix);
	Sys::Sphere ball; ball.mPosition = Vector3f(0.0f); ball.mRadius = (f32)draw_from(4, 40);
	load.mCollTree->createSingleSphere(load.mModel, 0, ball, nullptr);
	Vector3f at;
	at.x = g.wide * ((f32)draw_from(0, 100) * 0.01f); at.z = g.deep * ((f32)draw_from(0, 100) * 0.01f);
	at.y = halves(140) + parms.mHeight.mData;
	load.setPosition(at, false);
	load.mCollTree->getBoundingSphere(load.mLodSphere);

	bool few  = draw_from(0, 3) == 0;
	int count = few ? draw_from(1, 40) : least + draw_from(0, 12);
	Piki** all = new Piki*[count];
	PikiAI::ActTransport** ways = new PikiAI::ActTransport*[count];
	Walks* walks = new Walks;
	for (int i = 0; i < count; i++) {
		Piki& w = *(all[i] = new Piki);
		stand(w);
		w.mPosition.x = at.x + (halves(400) - 100.0f); w.mPosition.z = at.z + (halves(400) - 100.0f);
		w.mPosition.y = halves(140);
		w.mPreviousPosition         = w.mPosition;
		w.mBoundingSphere.mPosition = w.mPosition;
		w.mFaceDir                  = TAU * ((f32)draw_from(0, 99) * 0.01f);
		w.mObjectTypeID = OBJTYPE_Piki;
		w.mPikiKind     = draw_from(0, 5);
		w.mHappaKind    = draw_from(0, 2);
		w.mIsDoped      = -1;
		w.mParms        = pikiMgr->mParms;
		w.mFsm          = new PikiFSM;
		w.mCurrentState = walks;
		w.mBrain        = blank<PikiAI::Brain>();
		w.mBrain->mActionId = -1;
		w.mBrain->mActions  = new PikiAI::Action*[5];
		w.mBrain->mActions[PikiAI::ACT_Transport] = ways[i] = new PikiAI::ActTransport(&w);
		w.updateTrMatrix();
		w.mCollTree->update();
	}
	PikiAI::ActTransportArg arg;
	arg.mPellet = &load; arg.mGoal = nullptr; arg.mUnusedSlotVal = 0; arg.mUnusedPos = Vector3f(0.0f);
	has_arrived = false;
	int ticks = draw_from(60, 400), shifts = draw_from(1, 4), left = 8;
	for (int n = 0; n < ticks; n++) {
		puffs = 0;
		if (draw_from(0, 59) == 0) {
			int who = draw_from(0, count - 1);
			if (all[who]->mBrain->mActionId >= 0) { ways[who]->cleanup(); all[who]->mBrain->mActionId = -1; all[who]->mTargetVelocity = Vector3f(0.0f); }
		}
		if (draw_from(0, 49) == 0) {
			int stop = draw_from(0, stops.mCount - 1);
			if (stop > 1) stops.mWayPoints[stop].mFlags ^= WPF_Closed;
		}
		for (int i = 0; i < count; i++) {
			if (all[i]->mBrain->mActionId >= 0 || has_arrived) continue;
			if (draw_from(0, 19) == 0 || n == 0) { ways[i]->init(&arg); all[i]->mBrain->mActionId = PikiAI::ACT_Transport; }
		}
		for (int i = 0; i < count; i++) {
			if (all[i]->mBrain->mActionId < 0) continue;
			if (ways[i]->exec() != PikiAI::ACTEXEC_Continue) { ways[i]->cleanup(); all[i]->mBrain->mActionId = -1; all[i]->mTargetVelocity = Vector3f(0.0f); }
		}
		for (int i = 0; i < count; i++) {
			if (all[i]->mBrain->mActionId < 0 || ways[i]->mState != PikiAI::ActTransport::TRANSPORT_Lift) continue;
			int what = draw_from(0, 11);
			SysShape::KeyEvent key;
			key.mType = what < 2 ? KEYEVENT_2 : what < 5 ? KEYEVENT_LOOP_END : KEYEVENT_END;
			if (what < 5 || (what == 5 && all[i]->mAnimator.mSelfAnimator.isFlag(SysShape::Animator::AnimFinishMotion))) ways[i]->onKeyEvent(key);
		}
		for (int i = 0; i < count; i++) all[i]->mUpdateContext.mDoForceActive = (i + n) % shifts == 0;
		load.mUpdateContext.mDoForceActive = (count + n) % shifts == 0;
		testPathfinder->update();
		for (int i = 0; i < count; i++) all[i]->FakePiki::doAnimation();
		load.doAnimation();
		CellPyramid::sSpeedUpResolveColl = n != 0;
		cellMgr->resolveCollision();
		for (int i = 0; i < count; i++) all[i]->FakePiki::doSimulation(sys->mDeltaTime);
		for (int i = 0; i < count; i++) {
			if (all[i]->mPosition.y < -200.0f && !all[i]->isStickTo()) { all[i]->mPosition.y = 100.0f; all[i]->mBoundingSphere.mPosition.y = 100.0f; all[i]->mVelocity.y = 0.0f; }
		}
		if (load.getPosition().y < -200.0f) { Vector3f up = load.getPosition(); up.y = 100.0f; load.setPosition(up, false); }

		fold_spot(load.getPosition()); fold_spot(load.getVelocity()); fold(load.mPickFlags & 1); fold_plain(load.mCarryPower);
		fold_plain(load.mAngleOffset); fold(load.mWallTimer); fold(load.mClaim); fold(load.mPelletCarry->mState == PCS_Carry);
		for (int i = 0; i < count; i++) {
			Piki& w = *all[i];
			fold_spot(w.mPosition); fold_spot(w.mVelocity); fold_spot(w.mTargetVelocity);
			fold(w.mBrain->mActionId >= 0);
			if (w.mBrain->mActionId < 0) continue;
			PikiAI::ActTransport& t = *ways[i];
			fold(t.mState); fold(t.mGotoSlot->mSlotId); fold(w.isStickTo() ? w.mStickSlot : -1); fold(t.mGotoSlot->mRetryCounter); fold(t.mIsMoving);
			if (!t.mIsMoving) continue;
			PikiAI::ActPathMove& e = *t.mPathMove;
			fold(e.mState); fold(e.mStartWPIndex);
			if (e.mState == PikiAI::ActPathMove::PATHMOVE_Pathfinding) continue;
			fold(e.mWayPointCount); fold(e.mCurrGraphIdx); fold_spot(e.mNewVelocity);
		}
		fold(puffs);
		if (has_arrived && left-- == 0) break;
	}
	fold(rand());
}
