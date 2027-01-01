/* A player for the original that looks into its memory: it walks the captain to the nearest creature or treasure on the
 * original's own paths, throws, calls back and waits, and now and then does something else. What it presses is recorded,
 * and that is all that the port gets. Its own dice are not the original's. */
struct Pilot {
	u32 dice;
	Vector3f was;
	f32 turn;
	int steps, aside;
	int leaves_from, wait, goal_time, phase, quirk;
	u32 roll(u32 n) { dice = dice * 1664525u + 1013904223u; return (dice >> 8) % n; }
	static f32 flat(const Vector3f& a, const Vector3f& b) { f32 x = a.x - b.x, z = a.z - b.z; return x * x + z * z; }

	// The next place on the way from one spot to another: the other one itself, or a path's point.
	Vector3f way(const Vector3f& from, const Vector3f& to)
	{
		if (is_course) return to;    // Nothing but hills lies between.
		RouteMgr* r = mapMgr->mRouteMgr;
		static int dist[512], order[512];
		int n = r->mCount, a = 0, b = 0;
		if (n > 512) return to;
		for (int i = 0; i < n; i++) {
			dist[i] = -1;
			if (flat(r->getWayPoint(i)->mPosition, from) < flat(r->getWayPoint(a)->mPosition, from)) a = i;
			if (flat(r->getWayPoint(i)->mPosition, to) < flat(r->getWayPoint(b)->mPosition, to)) b = i;
		}
		if (a == b || flat(from, to) < 150.0f * 150.0f) return to;
		int head = 0, tail = 0;
		order[tail++] = b; dist[b] = 0;
		while (head < tail) {
			WayPoint* w = r->getWayPoint(order[head++]);
			for (int k = 0; k < 8; k++) for (int side = 0; side < 2; side++) {
				int o = side ? w->mFromLinks[k] : w->mToLinks[k];
				if (o < 0 || o >= n || dist[o] >= 0) continue;
				dist[o] = dist[w->mIndex] + 1; order[tail++] = o;
			}
		}
		if (dist[a] < 0) return to;
		WayPoint* w = r->getWayPoint(a);
		int best    = a;
		for (int k = 0; k < 8; k++) for (int side = 0; side < 2; side++) {
			int o = side ? w->mFromLinks[k] : w->mToLinks[k];
			if (o >= 0 && o < n && dist[o] >= 0 && dist[o] < dist[best]) best = o;
		}
		return r->getWayPoint(flat(from, w->mPosition) < 110.0f * 110.0f ? best : a)->mPosition;
	}
	void steer(Press& p, Navi* n, const Vector3f& to, int push)
	{
		Vector3f side = n->mCamera->getSideVector(), view = n->mCamera->getViewVector(), at = n->getPosition();
		f32 x = to.x - at.x, z = to.z - at.z, l = x * x + z * z;
		if (l < 1.0f) return;
		l      = (f32)push / __builtin_sqrtf(l);
		f32 vl = __builtin_sqrtf(view.x * view.x + view.z * view.z);
		if (vl < 0.001f) return;
		// Something stands in the way: it goes past that.
		if (++steps % 60 == 0) { if (flat(at, was) < 30.0f * 30.0f && push > 50) aside = 30 + roll(30); was = at; turn = roll(2) ? 1.0f : -1.0f; }
		if (aside > 0) { aside--; f32 k = x; x = -z * turn; z = k * turn; }
		p.x = (s8)(-(x * side.x + z * side.z) * l);
		p.y = (s8)((x * view.x + z * view.z) / vl * l);
	}
	Press think(int tick)
	{
		Press p;
		memset(&p, 0, sizeof p);
		Navi* n = naviMgr->getActiveNavi();
		if (!n || !gameSystem->isFlag(GAMESYS_IsGameWorldActive) || tick < 20) return p;
		Vector3f at = n->getPosition(), to;
		if (quirk > 0) {
			quirk--;
			return odd;
		}
		// On a level above it calls on the ship and the Onyons now and then, and lets some out or in.
		if (is_course) {
			if (n->getStateID() == NSID_Container) {
				p.y = menu_way; p.cy = menu_way_too;
				if (roll(12) == 0) p.down = roll(6) ? 0x100 : 0x200;
				return p;
			}
			menu_way = roll(2) ? 80 : -80; menu_way_too = (s8)(80 * ((int)roll(3) - 1));
			if (roll(2) == 0) menu_way = (s8)(roll(3) ? menu_way : 0);
			if (tick / 250 % 2 == 0 && gameSystem->mTimeMgr->mDayCount) {
				int k = (tick / 500 + dice_first) % 4, i = 0;
				Iterator<Onyon> homes(&ItemOnyon::mgr->mNodeObjectMgr);
				CI_LOOP(homes) {
					if (i++ != k) continue;
					to = (*homes)->getGoalPos();
					if (flat(to, at) > 22.0f * 22.0f) { steer(p, n, flat(to, at) > 150.0f * 150.0f ? way(at, to) : to, flat(to, at) > 35.0f * 35.0f ? 90 : 60); return p; }
					if (roll(10) == 0) p.down = 0x100;
					return p;
				}
			}
		}
		if (roll(150) == 0) {
			quirk = 4 + roll(40);
			memset(&odd, 0, sizeof odd);
			static const u16 keys[8] = {0, 0x200, 0x400, 0x100, 0x40, 0x10, 0x8, 0x4};
			odd.down = keys[roll(8)];
			if (odd.down == 0x40) odd.left = 150;
			odd.x = (s8)(roll(160) - 80); odd.y = (s8)(roll(160) - 80);
			if (roll(3) == 0) { odd.cx = (s8)(roll(160) - 80); odd.cy = (s8)(roll(160) - 80); }
			return odd;
		}
		// whom to go to
		f32 best        = 1e12f;
		Creature* goal  = nullptr;
		bool is_foe     = false;
		if (generalEnemyMgr) {
			GeneralMgrIterator<EnemyBase> it(generalEnemyMgr);
			for (it.first(); !it.isDone(); it.next()) {
				EnemyBase* e = it.getObject();
				bool is_bud = e->getEnemyTypeID() >= 3 && e->getEnemyTypeID() <= 8;
				if (!e->isAlive() || !(e->isLivingThing() || is_bud) || e->mHealth <= 0.0f) continue;
				f32 d = flat(e->getPosition(), at) * (is_bud && tick / 400 % 4 ? 0.05f : 1.0f);
				if (d < best) { best = d; goal = e; is_foe = true; }
			}
		}
		PelletIterator pellets;
		for (pellets.first(); !pellets.isDone(); pellets.next()) {
			Pellet* q = *pellets;
			if (!q->isAlive() || q->getStateID() != 0 || q->getTotalCarryPikmins() >= q->getPelletConfigMin()) continue;
			f32 d = flat(q->getPosition(), at) * 2.0f;
			if (d < best) { best = d; goal = q; is_foe = false; }
		}
		// Sprouts that can be plucked.
		bool is_sprout = false;
		if (ItemPikihead::mgr) {
			Iterator<ItemPikihead::Item> heads(ItemPikihead::mgr);
			CI_LOOP(heads) {
				ItemPikihead::Item* h = *heads;
				f32 d = flat(h->getPosition(), at) * (tick / 300 % 4 ? 0.01f : 0.5f);
				if (h->isAlive() && h->canPullout() && d < best) { best = d; goal = h; is_foe = false; is_sprout = true; }
			}
		}
		// Gates that stand, and other things that something can be done with.
		bool is_gate = false;
		for (int kind = 0; kind < 2; kind++) {
			if (kind ? !ItemDengekiGate::mgr : !itemGateMgr) continue;
			Iterator<ItemGate> gates(kind ? &ItemDengekiGate::mgr->mNodeObjectMgr : &itemGateMgr->mNodeObjectMgr);
			CI_LOOP(gates) {
				f32 d = flat((*gates)->getPosition(), at);
				if ((*gates)->isAlive() && d < best) { best = d; goal = *gates; is_foe = false; is_gate = true; is_sprout = false; }
			}
		}
		bool is_barrel = false;
		// In some plays it breaks the barrel before all else.
		static int breaks_first = -1;
		if (breaks_first < 0) breaks_first = roll(3) != 0;
		if (ItemBarrel::mgr) {
			Iterator<BaseItem> barrels(ItemBarrel::mgr);
			CI_LOOP(barrels) {
				f32 d = flat((*barrels)->getPosition(), at) * (breaks_first ? 0.0001f : 0.5f);
				if ((*barrels)->isAlive() && d < best) { best = d; goal = *barrels; is_foe = false; is_gate = is_barrel = true; is_sprout = false; }
			}
		}
		// In a whole play it looks for the way out when nothing is left to do, or when it is late.
		Creature* out = nullptr;
		if (leaves_from >= 0) out = find_way_out();
		if (gameSystem->paused_soft()) { int k = roll(12); p.down = k == 0 ? 0x200 : k < 4 ? 0x100 : 0; return p; }
		if (out && (tick > leaves_from || !goal)) {
			to = out->getPosition();
			if (flat(to, at) > 50.0f * 50.0f) { steer(p, n, way(at, to), 90); if (roll(30) == 0) p.down = 0x200; return p; }
			p.down = tick % 16 < 3 ? 0x100 : 0;
			return p;
		}
		int squad = n->mCPlateMgr ? n->mCPlateMgr->mActiveGroupSize : 0;
		if (++goal_time > 900) { phase = 1; goal_time = 0; wait = 90; }
		if (wait > 0) {
			wait--;
			if (phase == 1) { p.down = wait % 45 > 8 ? 0x200 : 0; if (wait % 30 < 12) { p.x = (s8)(roll(100) - 50); p.y = (s8)(roll(100) - 50); } }
			return p;
		}
		phase = 0;
		if (!goal) { if (roll(40) == 0) { phase = 1; wait = 45; } return p; }
		to = goal->getPosition();
		if (is_sprout) {
			if (flat(to, at) > 20.0f * 20.0f && n->getStateID() == 0) steer(p, n, way(at, to), 90); else p.down = tick % 8 < 4 ? 0x100 : 0;
			return p;
		}
		if (squad < 3) {
			if (roll(20) == 0) { phase = 1; wait = 45; }
			steer(p, n, way(at, to), 60);
			return p;
		}
		f32 d = flat(to, at), reach = is_foe ? 110.0f : is_barrel ? 75.0f : is_gate ? 100.0f : 70.0f;
		if (is_foe && !static_cast<EnemyBase*>(goal)->isLivingThing()) reach = 75.0f;
		if (d > reach * reach) { steer(p, n, way(at, to), 90); return p; }
		// Now and then the whole squad is sent there.
		if (is_gate && tick / 40 % 3 == 0) { steer(p, n, to, 90); p.cx = p.x; p.cy = p.y; p.x = p.y = 0; return p; }
		steer(p, n, to, d < 45.0f * 45.0f ? 10 : 30);
		p.down = tick % 8 < 4 ? 0x100 : 0;
		if (is_foe && tick % 150 < 24) p.down = tick % 150 > 20 ? 0x8 : 0;
		if (is_foe && roll(200) == 0) { phase = 1; wait = 60; }
		return p;
	}
	Press odd;
	s8 menu_way, menu_way_too;
	u32 dice_first;
};
