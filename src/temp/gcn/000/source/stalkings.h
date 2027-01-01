/* Made-up Dwarf Bulborbs that hunt made-up Pikmin and a captain over made-up ground, with the original's own states,
 * senses, steps and layers of squares: stalkings.puck does the same with the port's. What an enemy is like is drawn, and
 * so is how far its movements have come, since both come from the disc. */
#include "Game/Entities/KochappyBase.h"
#include "Game/EnemyFunc.h"
#include "Game/generalEnemyMgr.h"
#include "Game/EnemyAnimKeyEvent.h"
#include "Game/Interaction.h"
#include "LifeGaugeMgr.h"

static int touched;
/* The largest number, which the console has in its library. */
int __float_max[] = { 0x7F7FFFFF };
LifeGaugeMgr* lifeGaugeMgr;
namespace PSSystem { struct DirectorBase; }
namespace Game {
int GeneralEnemyMgr::mTotalCount;
int GeneralEnemyMgr::mCullCount;
void EnemyBase::setPSEnemyBaseAnime() { }
void EnemyBase::setEmotionCaution() { }
void EnemyBase::setEmotionExcitement() { }
EnemyPelletInfo::EnemyPelletInfo() { }
WalkSmokeEffect::Mgr::Mgr() { }
f32 EnemyBase::getFirstKeyFrame() { return 10.0f; }
bool Navi::stimulate(Interaction&) { touched++; return true; }
bool Piki::stimulate(Interaction&) { touched++; return true; }
}

/* What goes through all Pikmin or all captains goes through these. */
template <typename T> struct Flock : Container<T> {
	T** all; int count;
	virtual void* getEnd() { return (void*)count; }
	virtual void* getStart() { return (void*)0; }
	virtual void* getNext(void* i) { return (void*)((int)i + 1); }
	virtual T* get(void* i) { return all[(int)i]; }
};
template <typename M, typename T> static M* made_of(Flock<T>& flock)
{
	/* The manager is blank but for the table of functions of its container, whose first members the flock's follow. */
	static Flock<T>* now;
	now = &flock;
	struct Through : Container<T> {
		virtual void* getEnd() { return now->getEnd(); }
		virtual void* getStart() { return now->getStart(); }
		virtual void* getNext(void* i) { return now->getNext(i); }
		virtual T* get(void* i) { return now->get(i); }
	};
	M* m = blank<M>();
	Through through;
	*(void**)(Container<T>*)m = *(void**)(Container<T>*)&through;
	return m;
}

struct Stalker : Game::KochappyBase::Obj {
	Vector3f jaw;
	virtual void changeMaterial() { }
	virtual Game::EnemyTypeID::EEnemyTypeID getEnemyTypeID() { return Game::EnemyTypeID::EnemyID_Kochappy; }
	virtual Vector3f getOffsetForMapCollision() { return jaw; }
};

static void aim(Game::FakePiki& w)
{
	w.mTargetVelocity = Vector3f(0.0f);
	if (draw_from(0, 2) == 0) return;
	w.mTargetVelocity.x = (f32)(draw_from(0, 320) - 160);
	w.mTargetVelocity.z = (f32)(draw_from(0, 320) - 160);
}
static void stalkings()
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
	GameStat::formationPikis.clear();
	Stickers::initialise();

	KochappyBase::Parms& parms = *new KochappyBase::Parms;
	EnemyParmsBase::Parms& p = parms.mGeneral;
	p.mLifeBeforeAlert.mValue       = (f32)draw_from(0, 100);
	p.mHeightOffsetFromFloor.mValue = (f32)draw_from(5, 40);
	p.mMoveSpeed.mValue             = (f32)draw_from(20, 200);
	p.mTurnSpeed.mValue             = (f32)draw_from(1, 10) * 0.1f;
	p.mMaxTurnAngle.mValue          = (f32)draw_from(2, 60);
	parms.mProperParms.mRotationEndAngle.mValue = (f32)draw_from(5, 180);
	p.mTerritoryRadius.mValue       = (f32)draw_from(50, 500);
	p.mHomeRadius.mValue            = (f32)draw_from(5, 60);
	p.mPrivateRadius.mValue         = (f32)draw_from(20, 150);
	p.mSightRadius.mValue           = (f32)draw_from(50, 400);
	p.mFov.mValue                   = (f32)draw_from(5, 100);
	p.mViewAngle.mValue             = (f32)draw_from(20, 180);
	p.mSearchDistance.mValue        = (f32)draw_from(50, 400);
	p.mSearchAngle.mValue           = (f32)draw_from(30, 180);
	p.mShakeRange.mValue            = (f32)draw_from(30, 150);
	p.mMaxAttackRange.mValue        = (f32)draw_from(20, 120);
	p.mMaxAttackAngle.mValue        = (f32)draw_from(5, 90);
	p.mAttackRadius.mValue          = (f32)draw_from(20, 150);
	p.mAttackHitAngle.mValue        = (f32)draw_from(5, 90);
	p.mAlertDuration.mValue         = (f32)draw_from(0, 3);
	parms.mCreatureProps.mProps.mWallReflection.mValue = halves(2);
	p.mCellRadius.mValue = (f32)draw_from(10, 60);
	f32 radius = (f32)draw_from(5, 30), mass = (f32)(draw_from(0, 2) * 50);
	Vector3f jaw;
	jaw.x = halves(20) - 5.0f; jaw.y = 0.0f; jaw.z = halves(20) - 5.0f;

	int count = draw_from(1, 30);
	FakePiki** all = new FakePiki*[count];
	Navi* captain  = new Navi;
	Flock<Navi> captains; captains.all = &captain; captains.count = 1;
	Flock<Piki> crowd; crowd.all = (Piki**)all + 1; crowd.count = count - 1;
	naviMgr = made_of<NaviMgr>(captains);
	naviMgr->mNaviParms = new NaviParms;
	pikiMgr = made_of<PikiMgr>(crowd);
	pikiMgr->mParms = new PikiParms;
	captain->mObjectTypeID = OBJTYPE_Navi;
	captain->mParms        = naviMgr->mNaviParms;
	captain->mCurrentState = new Leads;
	Walks* walks = new Walks;
	for (int i = 0; i < count; i++) {
		Piki* piki = i ? new Piki : nullptr;
		FakePiki& w = *(all[i] = i ? (FakePiki*)piki : captain);
		stand(w);
		w.mPosition.x = g.wide * ((f32)draw_from(0, 100) * 0.01f);
		w.mPosition.z = g.deep * ((f32)draw_from(0, 100) * 0.01f);
		w.mPosition.y = halves(140);
		w.mPreviousPosition         = w.mPosition;
		w.mBoundingSphere.mPosition = w.mPosition;
		w.mFaceDir                  = TAU * ((f32)draw_from(0, 99) * 0.01f);
		if (i == 0) w.mMass = (f32)draw_from(0, 1);
		aim(w);
		if (i == 0) continue;
		piki->mObjectTypeID = OBJTYPE_Piki;
		piki->mIsDoped      = -1;
		piki->mParms        = pikiMgr->mParms;
		piki->mCurrentState = walks;
		piki->mBrain        = blank<PikiAI::Brain>();
		piki->mBrain->mActionId = -1;
	}
	int enemies = draw_from(1, 3);
	Stalker** foes = new Stalker*[enemies];
	void** table = new void*[256];
	for (int i = 0; i < 256; i++) table[i] = (void*)nothing;
	for (int k = 0; k < enemies; k++) {
		Stalker& e = *(foes[k] = new Stalker);
		e.jaw    = jaw;
		e.mParms = &parms;
		e.mFlags.clear();
		e.mFlags.set(CF_IsAtari | CF_IsAlive | CF_IsCollisionFlick);
		e.clearStick();
		e.mModel    = new Shape(&e.mBaseTrMatrix);
		e.mCollTree = new CollTree;
		Sys::Sphere ball; ball.mPosition = Vector3f(0.0f); ball.mRadius = radius;
		e.mCollTree->createSingleSphere(e.mModel, 0, ball, nullptr);
		void** sounds = new void*[sizeof(PSM::EnemyBase) / 4];
		for (unsigned i = 0; i < sizeof(PSM::EnemyBase) / 4; i++) sounds[i] = table;
		e.mSoundObj = (PSM::EnemyBase*)sounds;
		e.mScale    = Vector3f(1.0f);
		e.mFriction = e.mMass = mass;
		e.mHealth   = e.mMaxHealth = p.mHealth.mValue;
		e.enableEvent(0, EB_Alive | EB_FlickEnabled | EB_Animating);
		e.mPosition.x = g.wide * ((f32)draw_from(0, 100) * 0.01f);
		e.mPosition.z = g.deep * ((f32)draw_from(0, 100) * 0.01f);
		e.mPosition.y = halves(140);
		e.mHomePosition = e.mPosition;
		e.updateFaceDir(TAU * ((f32)draw_from(0, 99) * 0.01f));
		e.updateTrMatrix();
		e.mCollTree->update();
		e.updateSpheres();
		e.mAlertTime = 0.0f;
		e.mFsm->start(&e, KochappyBase::KOCHAPPY_Wait, (StateArg*)'rand');
		e.mLifecycleFSM->start(&e, EnemyBaseFSM::EBS_Living, nullptr);
	}
	int ticks = draw_from(60, 400), shifts = draw_from(1, 4);
	for (int n = 0; n < ticks; n++) {
		for (int i = 0; i < count; i++) {
			if (draw_from(0, 24) == 0) aim(*all[i]);
			all[i]->mUpdateContext.mDoForceActive = i == 0 || (i + n) % shifts == 0;
			all[i]->FakePiki::doAnimation();
		}
		for (int k = 0; k < enemies; k++) {
			Stalker& e = *foes[k];
			if (draw_from(0, 19) == 0) { f32 by = (f32)draw_from(0, 10); e.addDamage(by, halves(8)); }
			if (draw_from(0, 29) == 0) e.mStuckPikminCount = draw_from(0, 12);
			int what = draw_from(0, 11), state = e.mCurrentLifecycleState->mStateID;
			bool is_once = state == KochappyBase::KOCHAPPY_Attack || state == KochappyBase::KOCHAPPY_Flick;
			e.mCurAnim->mType      = what == 0 ? KEYEVENT_2 : what == 1 ? KEYEVENT_3 : KEYEVENT_END;
			e.mCurAnim->mIsPlaying = what < 2 ? is_once : what < 5 && (is_once || e.isFinishMotion());
			touched = 0;
			e.mUpdateContext.mDoForceActive = (k + n) % shifts == 0;
			e.update();
			e.mExistTimer = (f32)touched;
			e.doAnimation();
		}
		CellPyramid::sSpeedUpResolveColl = n != 0;
		cellMgr->resolveCollision();
		for (int i = 0; i < count; i++) {
			FakePiki& w = *all[i];
			w.FakePiki::doSimulation(sys->mDeltaTime);
			if (w.mPosition.y < -200.0f) { w.mPosition.y = 100.0f; w.mBoundingSphere.mPosition.y = 100.0f; w.mVelocity.y = 0.0f; }
			fold_spot(w.mPosition); fold_spot(w.mVelocity);
		}
		for (int k = 0; k < enemies; k++) {
			Stalker& e = *foes[k];
			e.doSimulation(sys->mDeltaTime);
			if (e.mPosition.y < -200.0f) { e.mPosition.y = 100.0f; e.mCurrentVelocity.y = 0.0f; }
			fold_spot(e.mPosition); fold_spot(e.mCurrentVelocity); fold_spot(e.mTargetVelocity); fold_plain(e.mFaceDir);
			fold(e.mCurrentLifecycleState->mStateID);
			int prey = 0xFFFF;
			for (int i = 0; i < count; i++) if (e.mTargetCreature == all[i]) prey = i;
			fold(prey); fold_plain(e.mAlertTime); fold_plain(e.mHealth); fold_plain(e.mFlickTimer); fold_plain(e.mAnimator->mSpeed);
			fold((e.isFinishMotion() ? 1 : 0) | (e.isEvent(0, EB_Constrained) ? 2 : 0) | (e.isEvent(0, EB_CollisionActive) ? 4 : 0) | (e.isEvent(0, EB_FlickEnabled) ? 8 : 0));
			fold((int)e.mExistTimer);
		}
	}
	fold(rand());
}
