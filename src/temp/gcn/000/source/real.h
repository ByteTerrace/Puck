/* The game's own cave floors, from the file that disc.py makes of a copy of the game. The original's own functions read
 * the texts. cavefiles.puck reads the same file. */
#include "Game/generalEnemyMgr.h"
#include "Game/enemyInfo.h"
#include "Game/pelletMgr.h"
#include "Game/Entities/ItemGate.h"
#include "stream.h"
#include "id32.h"
char* load_file(const char* path, u32& size);
void give_back_to(u32 mark);
void give_all_back();
u32 taken_so_far();

/* Which treasure and which gate it is changes nothing of a floor, so whoever is asked for its number says 0. */
static int say_nothing() { return 0; }
static void* no_functions[256];
static void* nobody[1024];
int stricmp(const char*, const char*);
namespace Game {
GeneralEnemyMgr* generalEnemyMgr;
PelletMgr* pelletMgr;
ItemGateMgr* itemGateMgr;
/* A name that is none stops the original. Here it gets a number that no kind has. */
int GeneralEnemyMgr::getEnemyID(char* name, int flags)
{
	for (int i = 0; i < gEnemyInfoNum; i++)
		if (!stricmp(gEnemyInfo[i].mName, name) && (gEnemyInfo[i].mFlags & flags)) return gEnemyInfo[i].mId;
	return 0xFFFF;
}
char* GeneralEnemyMgr::getEnemyName(int id, int flags) { return EnemyInfoFunc::getEnemyName(id, flags); }
void PelletMgr::makeOtakaraItemCode(char*, OtakaraItemCode&) { }
}
/* The console holds the first letter of a name of four in the highest byte. */
void ID32::read(Stream& stream)
{
	char* t = stream.getNextToken();
	setID((u32)(u8)t[0] << 24 | (u32)(u8)t[1] << 16 | (u32)(u8)t[2] << 8 | (u8)t[3]);
}

/* Every kind of creature with its number, or with -1 if no list may name it. */
static int say_names()
{
	for (int i = 0; i < gEnemyInfoNum; i++) {
		if (gEnemyInfo[i].mFlags & EFlag_CanBeSpawned) say_number(gEnemyInfo[i].mId); else say("-1");
		say(" "); say(gEnemyInfo[i].mName); say("\n");
	}
	return 0;
}

struct Record { const char* kind; const char* name; char* text; u32 size; };
static Record records[4096];
static u32 record_count;
/* `kind name size`, a line's end, so many bytes, and a line's end again. */
static bool index_records(char* file, u32 size)
{
	for (u32 at = 0; at < size && file[at] && record_count < 4096;) {
		Record& r = records[record_count++];
		r.kind    = file + at;
		while (file[at] != ' ') at++;
		file[at++] = 0;
		r.name     = file + at;
		while (file[at] != ' ') at++;
		file[at++] = 0;
		r.size     = 0;
		while (file[at] != '\n') r.size = r.size * 10 + (file[at++] - '0');
		r.text = file + ++at;
		at += r.size;
		if (at >= size || file[at] != '\n') return false;
		file[at++] = 0;
	}
	return true;
}
/* The console's file system takes capitals and small letters for the same. */
static Record* record_of(const char* kind, const char* name)
{
	for (u32 i = 0; i < record_count; i++) if (!strcmp(records[i].kind, kind) && !stricmp(records[i].name, name)) return &records[i];
	return nullptr;
}
static bool read_parts(const char* units)
{
	Record* r = record_of("units", units);
	if (!r) return false;
	RamStream in(r->text, -1);
	in.setMode(STREAM_MODE_TEXT, 1);
	made_count = in.readInt();
	made_parts = (MapUnitInterface*)operator new(sizeof(MapUnitInterface) * made_count);
	for (int i = 0; i < made_count; i++) {
		/* PartsView::read, but for what makes a model. */
		MapUnitInterface* p = &made_parts[i];
		new (&p->mDoor, 0) Game::Door;
		p->mBaseGen = new BaseGen;
		p->mMapUnit = (MapUnit*)operator new(sizeof(MapUnit));
		u32 flags   = in.readInt();
		p->mName    = in.readString(nullptr, 0);
		p->mMapUnit->load(in);
		p->mUnitKind = in.readShort();
		if (flags >= 1) p->mFlags.readBytes(in);
		p->mDoorCount = in.readInt();
		for (int k = 0; k < p->mDoorCount; k++) {
			Game::Door* d = new Game::Door;
			d->read(in);
			p->mDoor.add(d);
		}
		if (Record* l = record_of("layout", p->mName)) {
			RamStream places(l->text, -1);
			places.setMode(STREAM_MODE_TEXT, 1);
			p->mBaseGen->read(places);
		}
	}
	return true;
}
static int ask_real(const char* path, u32 count)
{
	for (void*& f : no_functions) f = (void*)say_nothing;
	for (void*& w : nobody) w = no_functions;
	pelletMgr       = (PelletMgr*)nobody;
	itemGateMgr     = (ItemGateMgr*)nobody;
	generalEnemyMgr = (GeneralEnemyMgr*)nobody;
	u32 size;
	char* file = load_file(path, size);
	if (!file || !index_records(file, size)) { say("this is no record of the port\n"); return 1; }
	for (u32 i = 0; i < record_count; i++) {
		if (strcmp(records[i].kind, "cave")) continue;
		RamStream in(records[i].text, -1);
		in.setMode(STREAM_MODE_TEXT, 1);
		CaveInfo* cave = new CaveInfo;
		cave->read(in);
		int n = 0;
		FOREACH_NODE(FloorInfo, cave->mFloorInfo.mChild, w)
		{
			bool is_there = read_parts(w->mParms.mCaveUnitFile.mValue);
			for (int mode = 0; mode < 3; mode++) {
				memset(stages, 0, sizeof stages);
				u32 mark = taken_so_far();
				int most = 0, whole = 0;
				for (u32 k = 0; is_there && k < count; k++) {
					begin_case(101 + mode, k);
					digest      = 2166136261u;
					stage_count = 0;
					fold_floor(mode, w, !w->mNext, mode == 1 && (k & 1));
					give_back_to(mark);
					if (stage_count > most) { most = stage_count; whole = 0; }
					if (stage_count == most) whole++;
				}
				say(records[i].name); say(" "); say_number(n); say(" "); say_number(mode);
				if (!is_there) say(" no parts");
				else { say(" "); say_number(whole); }
				for (int k = 0; k < most; k++) { say(" "); say_hexadecimal(stages[k]); }
				say("\n");
			}
			n++;
		}
		give_all_back();
	}
	return 0;
}
