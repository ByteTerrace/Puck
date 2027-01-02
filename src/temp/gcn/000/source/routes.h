/* Made-up maps of stops and ways, asked of the original's search: ramblings.puck makes and asks the same. */
#include "Game/pathfinder.h"
#include "Game/routeMgr.h"
#include "Game/MapMgr.h"
#include "Game/PlatInstance.h"
#include "Plane.h"
JKRDisposer::JKRDisposer() : mLink(this) { }
JKRDisposer::~JKRDisposer() { }
JSUPtrLink::JSUPtrLink(void* object) { }
JSUPtrLink::~JSUPtrLink() { }
namespace Game {
MapMgr* mapMgr;
PlatMgr* platMgr;
}

/* On an even map many ways are as long as others. */
static bool is_even;
static Vector3f spot(int column, int row)
{
	Vector3f at;
	if (is_even) { at.x = (f32)column * 40.0f; at.y = 0.0f; at.z = (f32)row * 40.0f; return at; }
	at.x = (f32)column * 40.0f; at.x += (f32)draw_from(0, 60) * 0.5f;
	at.y = (f32)draw_from(0, 40) * 0.5f;
	at.z = (f32)row * 40.0f; at.z += (f32)draw_from(0, 60) * 0.5f;
	return at;
}
/* What the original keeps in a heap for a search stays from one question to the next. */
static void make_ways(Game::GameRouteMgr& m)
{
	is_even = draw_from(0, 2) == 0;
	int wide = draw_from(1, 14), count = draw_from(2, 140);
	m.mCount = count;
	m.mWayPoints = new Game::WayPoint[count];
	int odds = draw_from(1, 12);
	for (int i = 0; i < count; i++) {
		Game::WayPoint& w = m.mWayPoints[i];
		w.mIndex    = i;
		w.mPosition = spot(i % wide, i / wide);
		w.mRadius   = (f32)draw_from(0, 60);
		int ways    = draw_from(0, 5);
		for (int k = 0; k < ways; k++) {
			int kind = draw_from(0, 9);
			int to   = kind == 0 ? draw_from(0, 139) : kind < 4 ? i + 1 : kind < 6 ? i - 1 : kind < 8 ? i + wide : i - wide;
			if (to < 0 || to >= count || to == i || w.mNumFromLinks >= 8) continue;
			w.mFromLinks[w.mNumFromLinks++] = to;
		}
		w.mRoomList.add(new Game::WayPoint::RoomList(draw_from(0, 5)));
		if (draw_from(0, 3) == 0) w.mRoomList.add(new Game::WayPoint::RoomList(draw_from(0, 5)));
		if (draw_from(0, odds) == 1) w.setFlag(Game::WPF_Closed);
		if (draw_from(0, odds) == 1) w.setFlag(Game::WPF_Water);
		if (draw_from(0, odds) == 1) w.setFlag(Game::WPF_Bridge);
		if (draw_from(0, odds * 2) == 1) w.setFlag(Game::WPF_VersusBlue);
		if (draw_from(0, odds * 2) == 1) w.setFlag(Game::WPF_VersusRed);
		if (draw_from(0, odds * 2) == 1) w.setFlag(Game::WPF_Unvisited);
	}
}
static void ways()
{
	Game::GameRouteMgr& m = *new Game::GameRouteMgr;
	make_ways(m);
	m.makeInvertLinks();
	for (int i = 0; i < m.mCount; i++) for (int k = 0; k < 8; k++) fold(m.mWayPoints[i].mToLinks[k]);
	int last = m.mCount - 1;
	Game::AStarContext& s = *new Game::AStarContext;
	Game::AStarPathfinder finder;
	s.init(&m, 0);
	for (int n = 0; n < 6; n++) {
		s.mStartWPID = draw_from(0, last);
		s.mEndWPID   = draw_from(0, last);
		u32 flags    = draw();
		bool keeps   = draw_from(0, 2) != 0;
		s.mRequestFlag = ((keeps && (flags & 1)) ? Game::PATHFLAG_RequireOpen : 0) | ((keeps || (flags & 2)) ? Game::PATHFLAG_PathThroughWater : 0)
		               | (flags & 4) | ((flags & 48) != 48 ? flags & 48 : 0) | ((keeps || (flags & 64)) ? Game::PATHFLAG_AllowUnvisited : 0) | (flags & 128);
		finder.initsearch(&s);
		int each = draw_from(1, 9), steps = 0, answer;
		Game::PathNode* node = nullptr;
		do { answer = finder.search(&s, each, &node); steps++; } while (answer == 2);
		fold(steps); fold(answer);
		if (answer == 0) {
			f32 from_start = node->mDistanceFromStart;
			Game::PathNode* first;
			node->mNext = nullptr;
			int count = s.makepath(node, &first);
			fold(count);
			for (int i = 0; i < count; i++) { fold(first->mWpIndex); first = first->mNext; }
			fold_plain(from_start);
		}
	}
	for (int n = 0; n < 4; n++) {
		int column = draw_from(0, 14), row = draw_from(0, 14);
		Vector3f at = spot(column, row);
		WPFindCond dry;
		Game::WPSearchArg look(at, draw_from(0, 1) != 0 ? &dry : nullptr, false, 10.0f);
		Game::WayPoint* near = m.getNearestWayPoint(look);
		fold(near ? near->mIndex : 0xFFFF);
	}
	for (int n = 0; n < 4; n++) {
		int column = draw_from(0, 14), row = draw_from(0, 14);
		Vector3f at = spot(column, row);
		Game::WPEdgeSearchArg look(at);
		look.mInWater = draw_from(0, 1);
		if (draw_from(0, 2) == 0) look.mRoomID = draw_from(0, 5);
		WayPointLinks links;
		int count = draw_from(0, 4);
		for (int i = 0; i < count; i++) links.addLink(draw_from(0, last));
		look.mLinks = &links;
		if (m.getNearestEdge(look)) { fold(look.mWp1->mIndex); fold(look.mWp2->mIndex); } else fold(0xFFFF);
	}
}
