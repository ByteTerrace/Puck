/* What the port is held against: a line for each thing, with a name, a number and its words in hexadecimal. */
static void tell_floor()
{
	RoomMapMgr* m = static_cast<RoomMapMgr*>(mapMgr);
	BoundBox box;
	if (is_course) { BoundBox2d b(12800000.0f, 12800000.0f, -12800000.0f, -12800000.0f); mapMgr->getBoundBox2d(b); box.mMin = Vector3f(b.mMin.x, 0.0f, b.mMin.y); box.mMax = Vector3f(b.mMax.x, 0.0f, b.mMax.y); } else box = m->mBoundbox;
	if (!is_course) {
	Iterator<MapRoom> r(&m->mRoomMgr);
	CI_LOOP(r) {
		line("room ", (*r)->mIndex);
		word((*r)->mRoomSpaceMtx); word((*r)->mInvRoomSpaceMtx); word((*r)->_190.mPosition); word((*r)->_190.mRadius);
	}
	}
	for (int i = 0; i < m->mRouteMgr->mCount; i++) {
		WayPoint* w = m->mRouteMgr->getWayPoint(i);
		line("stop ", i);
		word(w->mPosition); word(w->mRadius); word((u32)w->mNumFromLinks); word((u32)w->mNumToLinks);
		for (int k = 0; k < 8; k++) word((u32)(s32)w->mFromLinks[k]);
		for (int k = 0; k < 8; k++) word((u32)(s32)w->mToLinks[k]);
		word((u32)w->mFlags);
	}
	line("box ", 0); word(box.mMin); word(box.mMax);
	for (int i = 0; i < 400; i++) {
		CurrTriInfo c;
		f32 x = (i % 20) * 0.05f, z = (i / 20) * 0.05f;
		c.mPosition.x = box.mMin.x + (box.mMax.x - box.mMin.x) * x;
		c.mPosition.y = 0.0f;
		c.mPosition.z = box.mMin.z + (box.mMax.z - box.mMin.z) * z;
		c.mUpdateOnNewMaxY = false;
		mapMgr->getCurrTri(c);
		line("look ", i); word(c.mMinY); word(c.mMaxY); word(c.mNormalVec);
	}
}
static void tell_clock(SysShape::Animator& a) { word((u32)a.mAnimInfo->mId); word(a.mTimer); word((u32)a.mFlags); word((u32)(s32)(a.mCurAnimKey ? a.mCurAnimKey->mFrame : -1)); }
static void tell_balls(CollPart* p) { for (; p; p = p->getNext()) { word(p->mPosition); tell_balls(p->getChild()); } }
/* Plants are creatures too, and have lines of their own. */
static const int plant_kinds[] = { 46, 81, 47, 48, 49, 91, 50, 92, 51, 52, 80, 85, 86, 87, 88, 89, 90 };
static bool is_plant(int id) { for (int p : plant_kinds) if (p == id) return true; return false; }
/* Everybody by one number: the captains, the Pikmin and the enemies. */
static EnemyBase* foe_at(int i)
{
	for (int k = 0; k < gEnemyInfoNum; k++) {
		if (!(gEnemyInfo[k].mFlags & EFlag_UseOwnID) || is_plant(gEnemyInfo[k].mId)) continue;
		EnemyMgrBase* m = generalEnemyMgr->getEnemyMgr(gEnemyInfo[k].mId);
		if (m && i < m->mObjLimit) return m->getEnemy(i);
		if (m) i -= m->mObjLimit;
	}
	return nullptr;
}
/* The loads: pellets with a number, from 48 on what is left of the enemies, from 112 on fruits, then treasures and tools. */
template <class M> static Pellet* load_of(M* m, int i) { return i >= m->mMonoObjectMgr.mMax || m->mMonoObjectMgr.mOpenIds[i] ? nullptr : &m->mMonoObjectMgr.mArray[i]; }
static Pellet* load_at(int i)
{
	return i < 48 ? load_of(PelletNumber::mgr, i) : i < 112 ? load_of(PelletCarcass::mgr, i - 48) : i < 176 ? load_of(PelletFruit::mgr, i - 112) : i < 208 ? load_of(PelletOtakara::mgr, i - 176) : load_of(PelletItem::mgr, i - 208);
}
static u32 number_of(CellObject* o)
{
	if (!o) return 65535;
	for (int i = 0; i < 2; i++) if (static_cast<CellObject*>(naviMgr->getAt(i)) == o) return i;
	for (int i = 0; i < 100; i++) if (static_cast<CellObject*>(&pikiMgr->mArray[i]) == o) return 2 + i;
	for (int i = 0; i < 160 && foe_at(i); i++) if (static_cast<CellObject*>(foe_at(i)) == o) return 102 + i;
	for (int i = 0; i < 219; i++) if (static_cast<CellObject*>(load_at(i)) == o) return 262 + i;
	if (is_course) {
		int n = 486;
		Iterator<Onyon> it(&ItemOnyon::mgr->mNodeObjectMgr);
		CI_LOOP(it) { if (static_cast<CellObject*>(*it) == o) return n; n++; }
	}
	return 999;
}
static void tell_captain(Navi* n)
{
	line("captain ", n->mNaviIndex);
	word(n->mPosition); word(n->mVelocity); word(n->mTargetVelocity); word(n->mFaceDir); word((u32)n->getStateID());
	tell_clock(n->mAnimator.mSelfAnimator); tell_clock(n->mAnimator.mBoundAnimator);
	word(n->mAnimSpeed); word((u32)(n->mFloorTriangle != nullptr)); word(n->mFloorTriangle ? n->mFloorNormal : Vector3f(0.0f)); word((u32)(s32)n->mRoomIndex);
	line("whistle ", n->mNaviIndex);
	NaviWhistle* w = n->mWhistle;
	word((u32)w->mState); word(w->mRadius); word(w->mActiveTime); word(w->mNaviOffsetVec); word(w->mPosition); word(w->mNormal);
	word(n->mSceneAnimationTimer); word((u32)n->mThrowTimer); word((u32)n->mDisbandTimer); word(n->mCStickPosition); word(n->mCStickAngle);
	word((u32)n->mCStickState); word((u32)n->mCStickIncrement); word((u32)n->_2FC); word((u32)n->_2FD); word((u32)n->mCommandOn1);
	word((u32)(n->mController1 != nullptr)); word(n->mHealth); word((u32)n->mInvincibleTimer); word((u32)n->mLod.mFlags);
	line("plate ", n->mNaviIndex);
	CPlate* c = n->mCPlateMgr;
	word(c->mPosition); word(c->mAngle); word(c->mBaseRadius); word((u32)c->mSlotCount); word((u32)c->mActiveGroupSize);
	line("balls ", n->mNaviIndex);
	tell_balls(n->mCollTree->mPart);
}
static void tell_pikmin(Piki* p, int i)
{
	line("pikmin ", i);
	word(p->mPosition); word(p->mVelocity); word(p->mTargetVelocity); word(p->mFaceDir); word((u32)p->getStateID()); word((u32)(s32)p->mBrain->mActionId);
	word((u32)p->getKind()); word((u32)p->getHappa()); word((u32)(s32)(p->mNavi ? p->mNavi->mNaviIndex : -1));
	tell_clock(p->mAnimator.mSelfAnimator); tell_clock(p->mAnimator.mBoundAnimator);
	word(p->mAnimSpeed); word(p->mNeckTheta); word(p->mNeckPhi); word((u32)p->mLod.mFlags); word((u32)(p->mFloorTriangle != nullptr)); word(p->mCollTree->mPart->mPosition);
	line("mind ", i); word((u32)(s32)p->mUpdateContext.mClientIndex); word((u32)(s32)p->mPikiUpdateContext.mClientIndex); word((u32)p->mCollisionBuffer.mUsedNodeCount);
	if (p->mBrain->mActionId == PikiAI::ACT_Formation) {
		PikiAI::ActFormation* a = static_cast<PikiAI::ActFormation*>(p->mBrain->getCurrAction());
		word((u32)(s32)a->mSlotID); word((u32)a->mSortState); word((u32)a->mDistanceType); word((u32)a->mTouchingWallTimer); word(a->mTripCheckMoveDist); word((u32)a->mHasLostNumbness);
	} else if (p->mBrain->mActionId == PikiAI::ACT_Free) {
		PikiAI::ActFree* a = static_cast<PikiAI::ActFree*>(p->mBrain->getCurrAction());
		word((u32)a->mState); word((u32)a->mDelayTimer);
	} else if (p->mBrain->mActionId == PikiAI::ACT_Attack) {
		PikiAI::ActAttack* a = static_cast<PikiAI::ActAttack*>(p->mBrain->getCurrAction());
		word((u32)a->mAttackID); word(number_of(a->mCreature));
	} else if (p->mBrain->mActionId == PikiAI::ACT_Transport) {
		PikiAI::ActTransport* a = static_cast<PikiAI::ActTransport*>(p->mBrain->getCurrAction());
		word((u32)a->mState); word(number_of(a->mPellet)); word((u32)(s32)a->mGotoSlot->mSlotId); word((u32)a->mGotoSlot->mRetryCounter); word((u32)a->mIsLiftAnimReady); word((u32)a->mIsMoving);
		if (a->mIsMoving) word(a->mPathMove->mNewVelocity);
	}
	if (p->mSticker) {
		word(number_of(p->mSticker)); word((u32)p->isStickToMouth());
		if (!p->mStuckCollPart) word((u32)(s32)p->mStickSlot);
		else if (!p->isStickToMouth()) { word(p->mStuckCollPart->mCurrentID.getID()); word(p->mStuckCollPart->mPartType == COLLTYPE_SPHERE ? p->mClimbingPosition : Vector3f(0.0f, p->mClimbingPosition.y, 0.0f)); }
		word(p->mBaseTrMatrix);
	}
}
static void tell_foe(EnemyBase* e, int i)
{
	line("foe ", i); word((u32)e->getEnemyTypeID());
	word(e->mPosition); word(e->mCurrentVelocity); word(e->mTargetVelocity); word(e->mFaceDir); word((u32)e->getStateID()); word((u32)e->mLifecycleFSM->getCurrID(e));
	tell_clock(e->mAnimator->getAnimator()); word(e->mAnimator->mSpeed); word(e->mHealth); word(e->mInstantDamage); word(e->mFlickTimer); word(e->mDamageAnimTimer); word(e->mStunAnimTimer);
	word(e->mStunAnimRotation); word(e->mScale); word((u32)(s32)e->mStuckPikminCount); word((u32)(e->mEvents.mFlags[0].typeView & 0x607FDFFF)); word((u32)e->mEvents.mFlags[1].typeView); word((u32)e->mLod.mFlags);
	word((u32)(e->mFloorTriangle != nullptr)); word(e->mBoundingSphere.mPosition); tell_balls(e->mCollTree->mPart);
	line("fight ", i); word((u32)(s32)e->mUpdateContext.mClientIndex); word((u32)(s32)(e->mCurAnim->mIsPlaying ? e->mCurAnim->mType : -1)); word(number_of(e->mTargetCreature)); word(e->mHomePosition); word(e->mMass);
	if (MouthSlots* m = e->getMouthSlots()) for (int k = 0; k < m->mMax; k++) word(number_of(m->getSlot(k)->mStuckCreature));
}
static void tell_plants()
{
	int n = 0;
	for (int id : plant_kinds) {
		EnemyMgrBase* m = generalEnemyMgr->getEnemyMgr(id);
		for (int i = 0; m && i < m->mObjLimit; i++) {
			EnemyBase* e = m->getEnemy(i);
			if (!e->isEvent(0, EB_Alive)) continue;
			line("plant ", n++);
			word(e->mPosition); word(e->mFaceDir); word((u32)((Plants::Obj*)e)->mIsAnimActive);
			tell_clock(e->mAnimator->getAnimator()); word((u32)e->mLod.mFlags); word((u32)(s32)e->mUpdateContext.mClientIndex);
			word(e->mBoundingSphere.mPosition); tell_balls(e->mCollTree->mPart);
		}
	}
}
/* What holds a treasure in the ground. */
static void tell_mounds()
{
	int n = 0;
	Iterator<BaseItem> it(ItemTreasure::mgr);
	CI_LOOP(it) {
		ItemTreasure::Item* m = static_cast<ItemTreasure::Item*>(*it);
		line("mound ", n++);
		word(m->mPosition); word((u32)m->isAlive()); word(m->mTotalLife); word(m->mPellet ? m->mCurrStageLife : 0.0f); word(m->mBoundingSphere.mRadius); word((u32)(s32)m->mUpdateContext.mClientIndex);
	}
}
static void tell_barrels()
{
	int n = 0;
	Iterator<BaseItem> it(ItemBarrel::mgr);
	CI_LOOP(it) {
		ItemBarrel::Item* b = static_cast<ItemBarrel::Item*>(*it);
		line("barrel ", n++);
		word(b->mPosition); word((u32)b->isAlive()); word(b->mHealth); word(b->mBoundingSphere.mRadius); word((u32)(s32)b->mUpdateContext.mClientIndex); word(b->mCollTree->mPart->mPosition);
	}
}
static void tell_honeys()
{
	for (int i = 0; i < ItemHoney::mgr->mMonoObjectMgr.mMax; i++) {
		if (ItemHoney::mgr->mMonoObjectMgr.mOpenIds[i]) continue;
		ItemHoney::Item* h = &ItemHoney::mgr->mMonoObjectMgr.mArray[i];
		line("honey ", i);
		word(h->mPosition); word(h->mVelocity); word((u32)h->getStateID()); word((u32)h->mHoneyType); word((u32)h->isAlive());
		tell_clock(h->mAnimator); word((u32)h->mLod.mFlags); word((u32)(s32)h->mUpdateContext.mClientIndex); word(h->mCollTree->mPart->mPosition);
	}
}
static void tell_sprouts()
{
	for (int i = 0; i < ItemPikihead::mgr->mMonoObjectMgr.mMax; i++) {
		if (ItemPikihead::mgr->mMonoObjectMgr.mOpenIds[i]) continue;
		ItemPikihead::Item* h = &ItemPikihead::mgr->mMonoObjectMgr.mArray[i];
		line("sprout ", i);
		word(h->mPosition); word(h->mVelocity); word((u32)h->getStateID()); word((u32)h->mColor); word((u32)h->mHeadType); word((u32)h->isAlive());
		tell_clock(h->mAnimator); word((u32)h->mLod.mFlags); word((u32)(s32)h->mUpdateContext.mClientIndex); word(h->mBaseTrMatrix); word(h->mCollTree->mPart->mPosition);
	}
}
template <class M> static void tell_gates_of(M* m, const char* name, const char* middle)
{
	int n = 0;
	if (!m) return;
	Iterator<ItemGate> it(&m->mNodeObjectMgr);
	CI_LOOP(it) {
		ItemGate* g = *it;
		line(name, n++);
		word(g->mPosition); word(g->mFaceDir); word((u32)g->getStateID()); word(g->mCurrentSegmentHealth); word(g->mDamage); word((u32)g->mSegmentsDown); word((u32)g->isAlive());
		tell_clock(g->mAnimator); word((u32)g->mLod.mFlags); word((u32)(s32)g->mUpdateContext.mClientIndex); word((u32)g->mMabiki.mCounter); word((u32)g->mMabiki.mBuffer);
		word(*g->mModel->getJoint((char*)middle)->getWorldMatrix());
	}
}
static void tell_gates() { tell_gates_of(itemGateMgr, "gate ", "move"); tell_gates_of(ItemDengekiGate::mgr, "fence ", "gate"); }
/* The ground levels: the time, what is in the ship and in the Onyons, and how each of these stands. */
static void tell_day()
{
	TimeMgr* d = gameSystem->mTimeMgr;
	line("day ", d->mDayCount); word(d->mCurrentTimeOfDay); word(d->mCurrentRealTime); word((u32)gameSystem->mSection->mMoney); word((u32)gameSystem->isFlag(GAMESYS_IsGameWorldActive));
	for (int i = 0; i < 5; i++) for (int k = 0; k < 3; k++) word((u32)playData->mPikiContainer.getCount(i, k));
	int n = 0;
	Iterator<Onyon> it(&ItemOnyon::mgr->mNodeObjectMgr);
	CI_LOOP(it) {
		Onyon* o = *it;
		line("home ", n++);
		word((u32)o->mOnyonType); word(o->mPosition); word(o->mFaceDir); word((u32)(s32)(o->mGoalWayPoint ? o->mGoalWayPoint->mIndex : -1)); tell_clock(o->mAnimator); word(o->mAnimSpeed);
		word((u32)o->mToBirth); word((u32)o->mPikisToWithdraw); word((u32)o->mIsReleasingPikis); word(o->mReleasePikisTimer); word((u32)o->mPurplesToWithdraw); word((u32)o->mWhitesToWithdraw);
		if (o->mOnyonType < 3) { word((u32)o->mSpotState); word(o->mSpotGrowTimer); } else { word((u32)o->mSuckState); if (o->mSuckState == Onyon::SUCKSTATE_IdleOpen) word(o->mSuckTimer); for (int k = 0; k < 3; k++) { tell_clock(o->getPAnimator(k)); word(o->getPMotionSpeed(k)); } }
		word((u32)o->mLod.mFlags); word((u32)(s32)o->mUpdateContext.mClientIndex); word(o->mBoundingSphere.mPosition); tell_balls(o->mCollTree->mPart);
	}
}
static void tell_load(Pellet* p, int i)
{
	RigidConfig& r = p->mRigid.mConfigs[0];
	line("load ", i);
	word(p->mPelletPosition); word(r.mVelocity); word((u32)p->getStateID()); word(p->mBaseTrMatrix); word((u32)(p->mPickFlags & 1)); word((u32)p->getTotalCarryPikmins()); word(p->mCarryPower); word(p->mAngleOffset);
	word((u32)p->mClaim); word((u32)p->mWallTimer); word((u32)p->isAlive()); word((u32)p->mLod.mFlags); word(p->mCollTree->mPart->mPosition);
	if (i >= 176) word(p->mCarryAnim.mTimer);
	line("roll ", i);
	word((u32)(s32)p->mUpdateContext.mClientIndex); word(r.mPosition); word(r.mPrimaryRotation.w); word(r.mPrimaryRotation.v); word(r.mMomentum); word(r.mRotatedMomentum); word((u32)p->mHasCollided);
	for (DynParticle* d = p->mDynParticle; d; d = d->mNext) { word(d->mPosition); word((u32)d->mIsTouching); }
}
static void tell_camera(int i)
{
	PlayCamera* c = cameraMgr->mCameraObjList[i];
	line("camera ", i);
	word(c->mLookAtPosition); word(c->mCurrTargetDistance); word(c->mGoalTargetDistance); word(c->mCameraAngleCurrent); word(c->mCameraAngleTarget);
	word(c->mCurrVerticalAngle); word(c->mGoalVerticalAngle); word(c->mViewAngle); word(c->mProjectionNear); word(c->mProjectionFar);
	word(c->mGoalPosition); word(c->mSmoothMoveSpeed); word(c->mFollowTime); word(c->mHoldRTimer); word((u32)c->mCameraZoomLevel); word((u32)c->mCameraSelAngle);
	word((u32)c->mChangePlayerState); word((u32)c->mIsCollisionCamActive); word(c->mLookMatrix);
	line("planes ", i);
	word(c->mAspectRatio); word((u32)sys->mGfx->getViewport(i)->viewable());
	for (int k = 0; k < 6; k++) { word(c->mObjects[k].mNormal); word(c->mObjects[k].mOffset); }
	word(c->mFieldOfViewTangent); word(c->mCameraSizeModifier);
}
/* Who stands over each square, for a play that asks for it. */
static bool tells_cells;
static void tell_cells()
{
	for (int i = 0; i < cellMgr->mLayerCount; i++) {
		CellLayer* l = &cellMgr->mLayers[i];
		line("layer ", i);
		for (Cell* c = l->mCurrCell.mNextCell; c; c = c->mNextCell) { word((u32)(c - l->mCells)); word((u32)(0x10000 + c->mTotalObjectCount)); for (CellLeg* g = c->mLeg; g; g = g->mNext) { int n = number_of(g->mObject); word((u32)(n < 486 ? n : 999)); } }
	}
}
/* The sounds that were asked for in this tick: of the captains and the Pikmin, and of those only the ones that the port has. */
struct Sound { int who; u32 what; };
static Sound sounds[400];
static int sound_count;
static void ask_for(int who, u32 what)
{
	static const u32 known[] = { 0x800, 0x801, 0x806, 0x80F, 0x1822, 0x2801, 0x2802, 0x2803, 0x2804, 0x280D, 0x2838 };
	for (u32 k : known) if (k == what && sound_count < 400) { sounds[sound_count].who = who; sounds[sound_count++].what = what; }
}
static void ask_as_pikmin(void* self, u32 what) { for (int i = 0; i < 100; i++) if (!pikiMgr->mOpenIds[i] && (void*)pikiMgr->mArray[i].mSoundObj == self) { ask_for(2 + i, what); return; } }
extern "C" {
int captain_asks(void* self, u32 what, u32) { for (int i = 0; i < 2; i++) if ((void*)naviMgr->getAt(i)->mSoundObj == self) ask_for(i, what); return 0; }
int _ZN3PSM4Piki14startPikiSoundEPN7JAInter6ObjectEmm(void* self, void*, u32 what, u32) { ask_as_pikmin(self, what); return 0; }
int _ZN3PSM4Piki17startPikiSetSoundEPN7JAInter6ObjectEmN6PSGame5SeMgr7SetSeIdEm(void* self, void*, u32 what, int, u32) { ask_as_pikmin(self, what); return 0; }
int _ZN3PSM4Piki18startFreePikiSoundEmmm(void* self, u32 what, u32, u32) { ask_as_pikmin(self, what); return 0; }
int _ZN3PSM4Piki21startFreePikiSetSoundEmN6PSGame5SeMgr7SetSeIdEmm(void* self, u32 what, int, u32, u32) { ask_as_pikmin(self, what); return 0; }
int _ZN8PSSystem5SysIF12playSystemSeEmm(void*, u32 what, u32) { ask_for(0, what); return 0; }
}
/* What the screen over the floor is told. */
static void tell_gauges()
{
	og::Screen::DispMemberCave& d = shown;
	line("gauge ", 0);
	word((u32)d.mDataGame.mMapPikminCount); word((u32)d.mDataGame.mTotalPikminCount); word((u32)d.mDataGame.mFloorNum); word((u32)d.mDataGame.mPokoCount);
	for (int i = 0; i < 2; i++) { og::Screen::DataNavi* n = i ? &d.mLouieData : &d.mOlimarData; word(n->mNaviLifeRatio); word(n->mFollowPikis); word(n->mNextThrowPiki); word(n->mDope1Count); word(n->mDope0Count); word((u32)n->mActiveNaviID); }
	word(d.mTreasureDist); word((u32)d.mRadarState); word((u32)d.mIsFinalFloor); word((u32)d.mRadarEnabled); word((u32)d.mAllTreasureGotten);
	// What the page with the map says of the Pikmin (`setDispMemberSMenu`).
	Navi* leader = naviMgr->getActiveNavi();
	line("map ", leader ? leader->mNaviIndex : 0);
	for (int i = 0; i < 5; i++) word((u32)GameStat::formationPikis.getCount(leader ? leader->mNaviIndex : 0, i));
	word((u32)((int)GameStat::alivePikis - (int)GameStat::formationPikis - (int)GameStat::workPikis)); word((u32)(GameStat::mePikis != 0));
}
static void tell_tick(int tick)
{
	line("tick ", tick + 1); word(dice_now);
	for (int i = 0; i < 160 && foe_at(i); i++) if (foe_at(i)->isEvent(0, EB_Alive)) tell_foe(foe_at(i), i);
	tell_plants();
	tell_barrels();
	if (is_course) tell_day();
	tell_mounds();
	tell_honeys();
	tell_sprouts();
	tell_gates();
	for (int i = 0; i < 100; i++) if (!pikiMgr->mOpenIds[i]) tell_pikmin(&pikiMgr->mArray[i], i);
	for (int i = 0; i < 219; i++) if (load_at(i)) tell_load(load_at(i), i);
	line("money ", 0); word((u32)playData->getCavePokoCount()); word((u32)playData->mSprayCount[0]); word((u32)playData->mSprayCount[1]);
	if (is_shown) tell_gauges();
	for (int i = 0; i < sound_count; i++) { line("sound ", sounds[i].who); word(sounds[i].what); }
	if (tells_cells) tell_cells();
	for (int i = 0; i < 2; i++) { tell_captain(naviMgr->getAt(i)); tell_camera(i); }
}
/* How the floor ended, and who goes on from it. */
static void tell_over()
{
	line("over ", over); word((u32)playData->getCavePokoCount()); word((u32)gameSystem->isFlag(GAMESYS_IsGameWorldActive));
	for (int i = 0; i < 2; i++) { Navi* n = naviMgr->getAt(i); word((u32)n->isAlive()); word(n->mHealth); word((u32)playData->mDeadNaviID.isBitSet(i)); }
	if (over <= 2) for (int i = 0; i < 7; i++) for (int k = 0; k < 3; k++) word((u32)playData->mCaveSaveData.mCavePikis.getCount(i, k));
}
/* What the night brings: who lives in the Onyons and the ship now, who was left behind, and the number of the next day. */
static void tell_night(PikiContainer& left)
{
	line("night ", gameSystem->mTimeMgr->mDayCount);
	for (int i = 0; i < 5; i++) for (int k = 0; k < 3; k++) word((u32)playData->mPikiContainer.getCount(i, k));
	for (int i = 0; i < 5; i++) for (int k = 0; k < 3; k++) word((u32)left.getCount(i, k));
	// The seeds that are remembered, read back as the next visit reads them, and how much is known of what they brought.
	CourseCache* cache = generatorCache->findCache(generatorCache->mRootCache, gameSystem->mSection->getCurrentCourseInfo()->mCourseIndex);
	if (!cache) return;
	RamStream input(generatorCache->mHeapBuffer + cache->mOffset, cache->mSize);
	for (int i = 0; i < cache->mGeneratorCount; i++) {
		Generator* g = new Generator;
		Generator::ramMode = Generator::RM_MemoryCache; g->read(input); Generator::ramMode = Generator::RM_Disc;
		line("seed ", i);
		word((u32)g->mReservedNum); word((u32)g->mDaysTillResurrection); word((u32)(s32)g->mDeathCount); word((u32)(s32)g->mDayNum); word((u32)(s32)g->mDayLimit); word(g->mPosition);
	}
	line("kept ", cache->mCreatureCount); word((u32)cache->mCreatureSize); word((u32)cache->mPikiheadCount);
}
