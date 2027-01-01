/* Made-up ground with walls, and balls that move over it, asked of the original's grid of triangles: footings.puck
 * makes and moves the same. */
#include "Game/mapParts.h"
#include "Game/MoveInfo.h"
#include "Game/CurrTriInfo.h"
#include "Sys/GridDivider.h"
#include "Sys/TriangleTable.h"
#include "MapCollision.h"

Game::MapMgr::MapMgr() { }
Game::RoomMapMgr::RoomMapMgr(Cave::CaveInfo*) { }

struct Ground {
	Sys::VertexTable corners;
	Sys::TriangleTable faces;
	Sys::GridDivider grid;
	int* rooms;
	f32 wide, deep;
};
static void add_face(Ground& g, int a, int b, int c)
{
	if (g.faces.mCount >= g.faces.mLimit) return;
	Sys::Triangle& t = g.faces.mObjects[g.faces.mCount];
	t.mVertices[0] = a; t.mVertices[1] = b; t.mVertices[2] = c;
	g.rooms[g.faces.mCount++] = draw_from(0, 9);
	int slip = draw_from(0, 9) - 6;
	t.mCode.mContents = (slip < 0 ? 0 : slip) << 4;
}
static f32 halves(int most) { return (f32)draw_from(0, most) * 0.5f; }
static Ground& make_ground()
{
	Ground& g = *new Ground;
	g.corners.alloc(1024); g.faces.alloc(1024);
	g.corners.mCount = 0; g.faces.mCount = 0;
	g.rooms = new int[1024];
	int across = draw_from(1, 14), along = draw_from(1, 14), size = draw_from(20, 120), steep = draw_from(0, 80), holes = draw_from(0, 3);
	for (int z = 0; z <= along; z++) for (int x = 0; x <= across; x++) {
		Vector3f p; p.x = (f32)(x * size) * 0.5f; p.y = halves(steep); p.z = (f32)(z * size) * 0.5f;
		g.corners.addOne(p);
	}
	for (int z = 0; z < along; z++) for (int x = 0; x < across; x++) {
		int a = x + z * (across + 1), c = a + across + 1;
		if (draw_from(0, 19) >= holes) add_face(g, a, c, a + 1);
		if (draw_from(0, 19) >= holes) add_face(g, a + 1, c, c + 1);
	}
	g.wide = (f32)(across * size) * 0.5f; g.deep = (f32)(along * size) * 0.5f;
	int walls = draw_from(0, 60);
	for (int i = 0; i < walls; i++) {
		int first = g.corners.mCount;
		Vector3f p; p.x = halves(across * size); p.y = halves(100); p.z = halves(along * size);
		for (int k = 0; k < 3; k++) {
			Vector3f q; q.x = p.x + halves(80); q.y = p.y + halves(120); q.z = p.z + halves(80);
			g.corners.addOne(q);
		}
		add_face(g, first, first + 1, first + 2);
	}
	for (int i = 0; i < g.faces.mCount; i++) g.faces.mObjects[i].makePlanes(g.corners);
	BoundBox box;
	box.mMin = Vector3f(0.0f); box.mMax.x = g.wide; box.mMax.y = 0.0f; box.mMax.z = g.deep;
	int columns = draw_from(1, 20), rows = draw_from(1, 20);
	g.grid.create(box, columns, rows, &g.corners, &g.faces);
	return g;
}
static Game::RoomMapMgr& hold(Ground& g, bool has_floor)
{
	Game::RoomMapMgr& m = *new Game::RoomMapMgr(nullptr);
	m.mMapCollision            = new MapCollision;
	m.mMapCollision->mDivider  = &g.grid;
	m.mRoomTriIndices          = g.rooms;
	m.mFloorInfo               = new Game::Cave::FloorInfo;
	m.mFloorInfo->mParms.mFloorHidden.mValue = has_floor;
	return m;
}

static void grounds()
{
	Ground& g = make_ground();
	fold(g.faces.mCount);
	for (int i = 0; i < 12; i++) {
		Game::CurrTriInfo info;
		info.mPosition.x = halves(1400); info.mPosition.y = 0.0f; info.mPosition.z = halves(1400);
		info.mUpdateOnNewMaxY = draw_from(0, 1) == 0;
		g.grid.getCurrTri(info);
		fold(info.mTriangle ? info.mTriangle - g.faces.mObjects : 0xFFFF);
		if (info.mTriangle) { fold_plain(info.mMaxY); fold_plain(info.mMinY); fold_spot(info.mNormalVec); }
		fold_plain(g.grid.getMinY(info.mPosition));
	}
	bool has_floor = draw_from(0, 1) != 0;
	Game::RoomMapMgr& m = hold(g, has_floor);
	for (int i = 0; i < 6; i++) {
		Sys::Sphere ball;
		ball.mPosition.x = halves(1400); ball.mPosition.y = halves(200); ball.mPosition.z = halves(1400);
		ball.mRadius = 1.0f + halves(30);
		Vector3f velocity = any_spot(2400);
		f32 bounce = halves(2);
		bool is_hard = draw_from(0, 3) == 0;
		for (int k = 0; k < 10; k++) {
			velocity.y -= 9.0f;
			Game::MoveInfo info(&ball, &velocity, bounce);
			info.mDoHardIntersect = is_hard;
			m.traceMove(info, 1.0f / 30.0f);
			fold_spot(ball.mPosition); fold_spot(velocity);
			fold(!info.mFloorTriangle ? -1 : info.mFloorTriangle == &m.mTriangle ? -2 : info.mFloorTriangle - g.faces.mObjects);
			fold(info.mWallTriangle ? info.mWallTriangle - g.faces.mObjects : -1);
			if (info.mFloorTriangle) fold_spot(info.mFloorNormal);
			if (info.mWallTriangle) fold_spot(info.mWallNormal);
			fold(info.mRoomIndex);
		}
	}
}
