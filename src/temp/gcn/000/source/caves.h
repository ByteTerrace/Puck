/* A cave floor from made-up parts and wishes. samples.puck makes the same ones, line for line, and what of the floor is
 * folded is in the same order there. Each stage of `RandMapMgr::create` is folded by itself. */
using namespace Game;
using namespace Game::Cave;

namespace Game { GameSystem* gameSystem; }
/* The original stops with a message where it asks for more places than a floor has. */
static bool gave_up;
void JUTException::panic_f(const char*, int, const char*, ...) { gave_up = true; }
void* operator new(size_t, void* at, int) { return at; }

static MapUnitInterface* made_parts;
static int made_count;

static MapUnitInterface* add_part(const char* name, int kind, int wide, int deep)
{
	MapUnitInterface* p    = &made_parts[made_count++];
	p->mName               = name;
	p->mUnitKind           = kind;
	p->mMapUnit            = (MapUnit*)operator new(sizeof(MapUnit));
	p->mMapUnit->mCellSize = Vector2<u16>(wide, deep);
	new (&p->mDoor, 0) Game::Door;
	return p;
}
static Game::Door* add_door(MapUnitInterface* p, int way, int offset)
{
	Game::Door* d = new Game::Door;
	d->mDir       = way;
	d->mOffs      = offset;
	p->mDoor.add(d);
	p->mDoorCount++;
	return d;
}
/* How far it is from each door to each other. */
static void link_doors(MapUnitInterface* p)
{
	for (int a = 0; a < p->mDoorCount; a++) {
		Game::Door* d = p->getDoor(a);
		for (int b = 0; b < p->mDoorCount; b++) {
			if (a == b) continue;
			DoorLink* l   = new DoorLink;
			l->mDoorID    = b;
			l->mDistance  = (f32)draw_from(20, 4000) * 0.5f;
			l->mTekiFlags = draw_from(0, 3) != 0;
			d->mRootLink.add(l);
			d->mLinkCount++;
		}
	}
}
static void add_spot(MapUnitInterface* p, int use, int wide, int deep)
{
	BaseGen* s     = new BaseGen;
	s->mSpawnType  = (BaseGen::CaveGenType)use;
	s->mPosition.x = (f32)(draw_from(0, wide * 340) - wide * 170) * 0.5f;
	s->mPosition.y = (f32)draw_from(0, 40);
	s->mPosition.z = (f32)(draw_from(0, deep * 340) - deep * 170) * 0.5f;
	s->mAngle      = (f32)draw_from(0, 23) * 15.0f;
	s->mRadius     = (f32)draw_from(0, 200);
	s->mMinimum    = draw_from(0, 3);
	s->mMaximum    = s->mMinimum + draw_from(0, 4);
	p->mBaseGen->add(s);
}
static void make_room()
{
	int wide = draw_from(2, 7), deep = draw_from(2, 7);
	MapUnitInterface* p = add_part("room", 1, wide, deep);
	int doors = draw_from(1, 7);
	for (int i = 0; i < doors; i++) {
		int way = draw_from(0, 3), offset = draw_from(0, (way & 1 ? deep : wide) - 1);
		bool had = false;
		for (int k = 0; k < p->mDoorCount; k++) had |= p->getDoor(k)->mDir == way && p->getDoor(k)->mOffs == offset;
		if (!had) add_door(p, way, offset);
	}
	link_doors(p);
	p->mBaseGen = new BaseGen;
	add_spot(p, BaseGen::CGT_Start, wide, deep);
	int spots = draw_from(0, 24);
	for (int i = 0; i < spots; i++) {
		int use = draw_from(0, 11);
		add_spot(p, use > 8 ? 0 : use, wide, deep);
	}
}
static void make_parts()
{
	made_parts = (MapUnitInterface*)operator new(sizeof(MapUnitInterface) * 24);
	made_count = 0;
	add_door(add_part("cap_a", 0, 1, 1), 0, 0);
	add_door(add_part("item_cap_a", 0, 1, 1), 0, 0);
	int ways = draw_from(0, 63);
	MapUnitInterface* p = add_part("way2", 2, 1, 1);
	add_door(p, 0, 0); add_door(p, 2, 0); link_doors(p);
	if (ways & 3) { p = add_part("wayl", 2, 1, 1); add_door(p, 0, 0); add_door(p, 1, 0); link_doors(p); }
	if (ways & 12) { p = add_part("way3", 2, 1, 1); add_door(p, 0, 0); add_door(p, 1, 0); add_door(p, 3, 0); link_doors(p); }
	if (ways & 16) { p = add_part("way4", 2, 1, 1); for (int i = 0; i < 4; i++) add_door(p, i, 0); link_doors(p); }
	if (ways & 32) { p = add_part("way2x2", 2, 1, 2); add_door(p, 0, 0); add_door(p, 2, 0); link_doors(p); }
	/* In the game a dead end or a corridor has none, or a few. */
	for (int i = 0; i < made_count; i++) {
		made_parts[i].mBaseGen = new BaseGen;
		if (draw_from(0, 3)) continue;
		for (int k = draw_from(1, 3); k; k--) { int use = draw_from(0, 8); add_spot(&made_parts[i], use, 1, 1); }
	}
	int rooms = draw_from(2, 8);
	for (int i = 0; i < rooms; i++) make_room();
}

static const u8 creature_ids[8] = { 0, 12, 3, 8, 82, 5, 12, 0 };
static const u8 creature_uses[8] = { 0, 1, 5, 8, 6, 0, 0, 1 };
static TekiInfo* make_creature(int uses)
{
	TekiInfo* c  = new TekiInfo;
	int id       = draw_from(0, 90);
	int which    = draw_from(0, 15);
	c->mEnemyID  = (EnemyTypeID::EEnemyTypeID)(which < 8 ? creature_ids[which] : id);
	c->mWeight   = draw_from(0, 3) ? draw_from(0, 35) : draw_from(0, 9);
	c->mType     = (BaseGen::CaveGenType)creature_uses[draw_from(0, 7) & uses];
	c->mDropMode = draw_from(0, 5);
	return c;
}
static FloorInfo* make_wishes()
{
	FloorInfo* w = new FloorInfo;
	w->mParms.mTekiMax.mValue           = draw_from(0, 40);
	w->mParms.mItemMax.mValue           = draw_from(0, 8);
	w->mParms.mGateMax.mValue           = draw_from(0, 6);
	w->mParms.mCapMax.mValue            = draw_from(0, 100);
	w->mParms.mRoomCount.mValue         = draw_from(1, 10);
	w->mParms.mRouteRatio.mValue        = (f32)draw_from(0, 20) / 20.0f;
	w->mParms.mHasEscapeFountain.mValue = draw_from(0, 1);
	for (int i = draw_from(0, 14); i; i--) w->mTekiInfo.add(make_creature(7));
	for (int i = draw_from(0, 6); i; i--) { ItemInfo* t = new ItemInfo; t->mWeight = draw_from(0, 25); w->mItemInfo.add(t); }
	for (int i = draw_from(0, 4); i; i--) {
		GateInfo* g = new GateInfo;
		g->mLife    = (f32)draw_from(0, 80) * 50.0f;
		g->mWeight  = draw_from(0, 20);
		w->mGateInfo.add(g);
	}
	for (int i = draw_from(0, 6); i; i--) {
		CapInfo* c      = new CapInfo;
		c->mIsTekiEmpty = draw_from(0, 7) == 0;
		c->mTekiInfo    = make_creature(1);
		w->mCapInfo.add(c);
	}
	return w;
}

static int place_in(CNode* list, CNode* of)
{
	if (!of) return -1;
	int n = 0;
	for (CNode* c = list->mChild; c; c = c->mNext, n++) if (c == of) return n;
	return -2;
}
static int place_of_spot(MapNode* m, BaseGen* spot) { return m->mUnitInfo->getBaseGen() ? place_in(m->mUnitInfo->getBaseGen(), spot) : -1; }
static void fold_point(Vector3f p) { fold_plain(p.x); fold_plain(p.y); fold_plain(p.z); }
static MapNode* first(MapUnitGenerator* g) { return g->mPlacedMapNodes->getChild(); }

static void fold_tiles(MapUnitGenerator* g)
{
	fold(g->mPlacedMapNodes->getChildCount());
	for (MapNode* m = first(g); m; m = m->getNext()) {
		fold(m->mUnitInfo->getUnitIndex() * 4 + m->mUnitInfo->getUnitRotation());
		fold(m->mXGridOffset);
		fold(m->mYGridOffset);
		for (int i = 0; i < m->getNumDoors(); i++) {
			fold(place_in(g->mPlacedMapNodes, m->mAdjustInfo[i].mMapTile));
			fold(m->mAdjustInfo[i].mBirthDoorIndex);
		}
	}
}
static void fold_scores(MapUnitGenerator* g)
{
	for (MapNode* m = first(g); m; m = m->getNext()) {
		fold(m->mEnemyScore);
		fold(m->mNodeScore);
		fold(m->mVsScore);
		for (int i = 0; i < m->getNumDoors(); i++) fold(m->mAdjustInfo[i].mDoorScore);
	}
	fold(rand());
}
static void fold_marks(MapUnitGenerator* g, RandMapScore* s)
{
	for (int i = 0; i < 5; i++) {
		fold(place_in(g->mPlacedMapNodes, s->mFixObjNodes[i]));
		fold(s->mFixObjNodes[i] ? place_of_spot(s->mFixObjNodes[i], s->mFixObjGens[i]) : -1);
	}
	fold(rand());
}
static void fold_creatures(MapUnitGenerator* g)
{
	for (MapNode* m = first(g); m; m = m->getNext()) {
		if (!m->mEnemyNode) continue;
		FOREACH_NODE(EnemyNode, m->mEnemyNode->mChild, e)
		{
			int what = place_in(&g->mFloorInfo->mTekiInfo, e->getTekiInfo());
			if (what < 0) {
				int n = 0;
				FOREACH_NODE(CapInfo, g->mFloorInfo->mCapInfo.mChild, c)
				{
					if (c->mTekiInfo == e->getTekiInfo()) what = 256 + n;
					n++;
				}
			}
			fold(what);
			fold(place_of_spot(m, e->mSpawn));
			fold(e->mBirthDoorIndex);
			fold_plain(e->mDirection);
			fold_point(e->mBirthPos);
		}
	}
	fold(rand());
}
static void fold_hoards(MapUnitGenerator* g)
{
	for (MapNode* m = first(g); m; m = m->getNext()) {
		if (m->mItemNode) FOREACH_NODE(ItemNode, m->mItemNode->mChild, t)
		{
			fold(place_in(&g->mFloorInfo->mItemInfo, t->mUnit->mInfo));
			fold(place_of_spot(m, t->mSpawn));
			fold_plain(t->mDirection);
			fold_point(t->mPosition);
		}
		if (m->mGateNode) FOREACH_NODE(GateNode, m->mGateNode->mChild, t)
		{
			fold(place_in(&g->mFloorInfo->mGateInfo, t->mUnit->mInfo));
			fold(t->mIndex);
			fold_plain(t->mDirection);
		}
	}
	fold(rand());
}

/* Whether the original has room for a floor as large as that. Its lists have fixed lengths that it never checks, and
 * past them it writes over what lies behind. For two it needs two rooms to start in. */
static bool has_room(MapUnitGenerator* g, bool is_versus)
{
	int rooms = 0, doors = 0, places = 0, spots[9] = {};
	for (MapNode* m = first(g); m; m = m->getNext()) {
		int kind = m->mUnitInfo->getUnitKind();
		if (kind) doors += m->getNumDoors();
		if (kind != 1) { places++; continue; }
		rooms++;
		FOREACH_NODE(BaseGen, m->mUnitInfo->getBaseGen()->mChild, s) spots[s->mSpawnType]++;
	}
	return rooms >= (is_versus ? 2 : 1) && rooms <= 16 && doors <= 256 && spots[0] <= 128 && spots[1] <= 128 && spots[8] <= 128
	    && spots[2] + places <= 128;
}

static void fold_floor(int mode, FloorInfo* w, bool is_last, bool has_lightning)
{
	static u32 room[sizeof(GameSystem) / 4 + 1];
	gameSystem        = (GameSystem*)room;
	gameSystem->mMode = (GameSystemMode)mode;
	srand(draw());

	RandMapMgr* m = new RandMapMgr(has_lightning);
	m->loadResource(made_parts, made_count, w, is_last, nullptr);
	MapUnitGenerator* g = m->mGenerator;
	for (int k = 0; k < 3; k++) {
		for (MapNode* s = g->mMapNodeKinds[k].getChild(); s; s = s->getNext()) fold(s->mUnitInfo->getUnitIndex() * 4 + s->mUnitInfo->getUnitRotation());
	}
	fold(rand()); stage();
	m->mRandMapUnit->setMapUnit();
	fold_tiles(g);
	fold(m->mRandMapUnit->getOpenDoorNum());
	fold(rand()); stage();
	if (m->mRandMapUnit->getOpenDoorNum() || !has_room(g, mode == 1)) return;

	m->mRandMapScore->setStartSlot();
	m->mRandMapScore->setMapUnitScore();
	fold_scores(g); stage();
	m->mRandMapScore->setGoalSlot();
	fold_marks(g, m->mRandMapScore);
	fold(m->mRandMapScore->getVersusHighScore());
	fold(m->mRandMapScore->getVersusLowScore()); stage();
	m->mRandEnemyUnit->setEnemySlot();
	fold_creatures(g); stage();
	m->mRandMapScore->setMapUnitScore();
	fold_scores(g); stage();
	m->mRandPlantUnit->setPlantSlot();
	fold_creatures(g); stage();
	m->mRandItemUnit->setItemSlot();
	fold_hoards(g); stage();
	m->mRandCapEnemyUnit->setCapEnemySlot();
	fold_creatures(g); stage();
	m->mRandMapScore->setMapUnitScore();
	m->mRandGateUnit->setGateDoor();
	fold_scores(g); stage();
	fold_hoards(g); stage();

	Vector3f at[8];
	gave_up = false;
	f32 low = (f32)draw_from(0, 8) / 8.0f, high = (f32)draw_from(0, 8) / 8.0f;
	for (int i = 0; i < 8; i++) at[i] = Vector3f(0.0f, 0.0f, 0.0f);
	if (mode == 1) {
		m->getItemDropPosition(at[0], low, high);
		fold_point(at[0]);
		int count = draw_from(1, 6);
		m->getItemDropPosition(at, count, low, high);
		fold(gave_up);
		if (gave_up) return;
		for (int i = 0; i < count; i++) fold_point(at[i]);
	}
	f32 way = 0.0f;
	at[7]   = Vector3f((f32)draw_from(0, 2000), 0.0f, (f32)draw_from(0, 2000));
	m->getBaseGenData(&at[7], &way);
	fold_point(at[7]);
	fold_plain(way);
	fold(gave_up);
	fold(rand()); stage();
}

static void floors()
{
	int mode = draw_from(0, 2);
	make_parts();
	FloorInfo* w       = make_wishes();
	bool is_last       = draw_from(0, 1);
	bool has_lightning = draw_from(0, 1);
	fold_floor(mode, w, is_last, has_lightning);
}
