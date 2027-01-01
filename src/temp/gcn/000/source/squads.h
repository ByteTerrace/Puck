/* Made-up squads and what is done to them, asked of the original's plate: parades.puck does the same to the port's. */
#include "Game/CPlate.h"
#include "Game/Piki.h"
#include "Game/Navi.h"

/* A Pikmin of which the plate sees its color, its leaf and its place. */
namespace Game { Creature::Creature() { } AILOD::AILOD() { } }
struct Stand : Game::Creature, Game::SlotChangeListener {
	char room[4096];
	Vector3f at;
	int slot;
	virtual Vector3f getPosition() { return at; }
	virtual void getBoundingSphere(Sys::Sphere&) { }
	virtual f32 getFaceDir() { return 0.0f; }
	virtual void setVelocity(Vector3f&) { }
	virtual Vector3f getVelocity() { return Vector3f(0.0f); }
	virtual void onSetPosition(Vector3f&) { }
	virtual void updateTrMatrix() { }
	virtual void getVelocityAt(Vector3f&, Vector3f&) { }
	virtual bool isPiki() { return true; }
	virtual void inform(int n) { slot = n; }
	Game::Piki* piki() { return static_cast<Game::Piki*>(static_cast<Game::Creature*>(this)); }
};
static f32 spread(int most) { return (f32)(draw_from(0, most * 2) - most) * 0.125f; }
static Vector3f any_spot(int most) { Vector3f p; p.x = spread(most); p.y = spread(most); p.z = spread(most); return p; }
static void fold_spot(const Vector3f& p) { fold_plain(p.x); fold_plain(p.y); fold_plain(p.z); }

static void squads()
{
	Game::CPlate& s = *new Game::CPlate(101);
	s.mMaxRadius         = 0.0f;
	int count = draw_from(1, 100), colors = draw_from(1, 7);
	Stand** all = new Stand*[count];
	for (int i = 0; i < count; i++) {
		all[i] = new Stand;
		all[i]->piki()->mPikiKind  = draw_from(0, colors - 1);
		all[i]->piki()->mHappaKind = draw_from(0, 2);
		all[i]->at                 = any_spot(2000);
		all[i]->slot               = -1;
	}
	#define IS_IN(m) ((m)->slot >= 0 && (m)->slot < s.mSlotCount && s.mSlots[(m)->slot].mCreature == (m))
	for (int n = 0; n < 10; n++) {
		int what = draw_from(0, 9), who = draw_from(0, count - 1);
		Stand* m = all[who];
		if (what < 3) {
			int more = draw_from(1, 30);
			for (int k = 0; k < more; k++) {
				Stand* one = all[(who + k) % count];
				if (!IS_IN(one) && s.mSlotCount < 100) one->slot = s.getSlot(one, one, true);
			}
		} else if (what == 3) {
			if (IS_IN(m)) s.releaseSlot(m, m->slot);
		} else if (what == 4) {
			if (IS_IN(m)) { m->piki()->mHappaKind = (m->piki()->mHappaKind + 1) % 3; s.changeFlower(m); }
		} else if (what == 5) {
			s.sortByColor(m, draw_from(0, 3) - 1);
		} else if (what == 6) {
			Vector3f to = any_spot(2000), none(0.0f);
			s.rearrangeSlot(to, 0.0f, none);
		} else if (what == 7) {
			s.shrink();
		} else if (what == 8) {
			for (int i = 0; i < count; i++) all[i]->at = any_spot(2000);
		} else for (int k = 0; k < 4; k++) s.update();
		Vector3f at = any_spot(2000);
		f32 angle = spread(50);
		Vector3f velocity = any_spot(40);
		f32 scale = (f32)draw_from(0, 100) * 0.01f;
		if (draw_from(0, 4) == 0) s.setPosGray(at, angle, velocity, scale); else s.setPos(at, angle, velocity, scale);
		bool is_whole = draw_from(0, 3) != 0;
		int whole = s.mSlotCount < 0 ? 0 : s.mSlotCount;
		f32 strength = (f32)(draw_from(0, 130) - 10) * 0.01f;
		s.refresh(is_whole ? whole : draw_from(0, whole), strength);

		fold(s.mSlotCount); fold(s.mActiveGroupSize);
		for (int i = 0; i < 3; i++) fold(s.mHappaStageCounts[i]);
		fold_plain(s.mBaseRadius); fold_plain(s.mMoveStickRadius); fold_plain(s.mMaxRadius);
		fold_spot(s.mMaxPositionOffset);
		for (int i = 0; i < count; i++) fold(all[i]->slot);
		for (int i = 0; i < s.mSlotCount && i < 100; i++) {
			int which = 0;
			while (which < count && all[which] != s.mSlots[i].mCreature) which++;
			fold(which);
			fold_spot(s.mSlots[i].mRelativePosition);
			Vector3f place;
			s.getSlotPosition(i, place);
			fold_spot(place);
		}
	}
}
