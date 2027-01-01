/* One cave floor of the original, from landing to the last tick, played by given button presses: its own section, managers,
 * captains, Pikmin, enemies, ground and camera, in the order in which its own frames call them. Nothing is drawn and
 * nothing sounds, and a film of the original is over in the tick in which it begins. */
#include "Game/SingleGame.h"
#include "Game/MapMgr.h"
#include "ParticleMgr.h"
#include "ModelEffect.h"
#include "Game/TimeMgr.h"
#include "Game/routeMgr.h"
#include "Game/mapParts.h"
#include "Game/Navi.h"
#include "Game/NaviState.h"
#include "Game/PikiMgr.h"
#include "Game/PikiState.h"
#include "Game/CameraMgr.h"
#include "Game/MoviePlayer.h"
#include "Game/gamePlayData.h"
#include "Game/gameStages.h"
#include "Game/gameStat.h"
#include "Game/generalEnemyMgr.h"
#include "Game/EnemyAnimKeyEvent.h"
#include "Game/Entities/Kochappy.h"
#include "Game/pelletMgr.h"
#include "Game/Entities/PelletCarcass.h"
#include "Game/Entities/ItemTreasure.h"
#include "Game/Entities/ItemGate.h"
#include "Game/gameGeneratorCache.h"
#include "Game/gameGenerator.h"
#include "Game/Entities/ItemDengekiGate.h"
#include "Game/Entities/ItemHoney.h"
#include "Game/Entities/ItemPikihead.h"
#include "Game/Entities/ItemBarrel.h"
#include "Game/Entities/ItemOnyon.h"
#include "Game/Entities/PelletOtakara.h"
#include "Game/Entities/PelletNumber.h"
#include "Game/Entities/PelletFruit.h"
#include "Game/Entities/PelletItem.h"
#include "Game/DynParticle.h"
#include "Game/plantsMgr.h"
#include "Game/DeathMgr.h"
#include "Game/BirthMgr.h"
#include "Game/cellPyramid.h"
#include "Game/CPlate.h"
#include "PikiAI.h"
#include "Graphics.h"
#include "System.h"
#include "Radar.h"
#include "Dolphin/rand.h"
#include "LoadResource.h"
#include "JSystem/JUtility/JUTTexture.h"
#include "id32.h"
#include "PSSystem/PSGame.h"
#include "PSGame/SeMgr.h"
#include "Screen/Game2DMgr.h"
#include "og/Screen/DispMember.h"

void say(const char* text);
void say_number(u32 n);
void say_hexadecimal(u32 w);
void leave(int code);
void flush_text();
extern int where_astray;
void open_disc(const char* path);
char* load_file(const char* path, u32& size);
extern bool shows_files;

using namespace Game;

// ---- What the original has of a system

static u32 time_now;
static GXRenderModeObj screen;
System* sys;
_GXRenderModeObj* System::getRenderModeObj() { return &screen; }
f32 System::getTime() { return 0.0f; }
void System::dvdLoadUseCallBack(DvdThreadCommand* c, IDelegate* d) { d->invoke(); c->mMode = DvdThreadCommand::CM_Completed; }
extern "C" OSTime OSGetTime() { return time_now; }
extern "C" void OSReport(const char* text, ...) { if (shows_files) { say("| "); say(text); } }
void JUTException::panic_f(const char* file, int line, const char* text, ...)
{
	if (line == 838) return; // that an address is one of the console's
	for (const char* p = file; *p; p++) if (!strncmp(p, "PSSystem/", 9) || !strncmp(p, "PSM", 3)) return; // sound
	say("panic in "); say(file); say(" "); say_number(line); say(": "); say(text); say("\n");
	flush_text();
	__asm__("int3");
}

// The beam below an Onyon is a model, and the original writes into it how wide it is.
ModelEffect* ParticleMgr::createModelEffect(ModelEffectCreateArg*) { return (ModelEffect*)new u8[1024]; }

// A picture that is made while the game runs, which only its size matters of.
JUTTexture::JUTTexture(int wide, int high, _GXTexFmt form)
{
	mFlags      = 0;
	mEmbPalette = nullptr;
	u8* whole   = new u8[32 + wide * high * 4];
	mTexInfo    = (ResTIMG*)whole;
	ResTIMG* t  = (ResTIMG*)whole;
	t->mTextureFormat = form; t->mSizeX = wide; t->mSizeY = high; t->mImageDataOffset = 32;
}
void JUTTexture::storeTIMG(const ResTIMG* t, u8) { mTexInfo = (ResTIMG*)t; }

// The heap that everything says it takes from: all that is asked of it is what kind it is.
static u32 heap_answer() { return 0; }
static u32 heap_kind() { return 'EXPH'; }
static void* heap_table[32];
static void** heap[64];
JKRHeap* JKRHeap::sCurrentHeap;
static void make_heap()
{
	for (int i = 0; i < 32; i++) heap_table[i] = (void*)heap_answer;
	heap_table[3]         = (void*)heap_kind;
	heap[0]               = heap_table;
	JKRHeap::sCurrentHeap = (JKRHeap*)heap;
}

// Four letters are one number, with the first in the highest byte.
void ID32::read(Stream& stream)
{
	if (stream.mMode != STREAM_MODE_TEXT) { u32 v = 0; for (int i = 0; i < 4; i++) v = v << 8 | (u8)stream.readByte(); setID(v); return; }
	char* t = stream.getNextToken();
	setID((u32)(u8)t[0] << 24 | (u32)(u8)t[1] << 16 | (u32)(u8)t[2] << 8 | (u8)t[3]);
}
void ID32::write(Stream& stream) { u32 v = getID(); for (int i = 24; i >= 0; i -= 8) stream.writeByte((u8)(v >> i)); }
LoadResource::Mgr* gLoadResourceMgr;
namespace LoadResource {
Node::Node(const char* path) : CNode((char*)path) { mFile = nullptr; mArchive = nullptr; }
Node::~Node() { }
Arg::Arg(const char* path) { memset(this, 0, sizeof(*this)); mPath = path; }
ArgAramOnly::ArgAramOnly(const char* path) : Arg(path) { }
Mgr::Mgr() { }
Node* Mgr::mountArchive(Arg& a)
{
	Node* n = load(a);
	if (n) n->mArchive = JKRArchive::mount(n->mFile, nullptr, JKRArchive::EMD_Tail);
	return n;
}
Node* Mgr::load(Arg& a)
{
	void* b = JKRDvdRipper::loadToMainRAM(a.mPath, nullptr, Switch_1, 0, nullptr, JKRDvdRipper::ALLOC_DIR_TOP, 0, nullptr, a.mNewSize);
	if (!b) return nullptr;
	Node* n  = new Node(a.mPath);
	n->mFile = b;
	return n;
}
}

// ---- Films that are over at once

static void tell_last();
namespace Game {
MoviePlayer* moviePlayer;
static char film[64];
static MoviePlayArg waiting[8];
static int wait_count;
static int over;    // how the floor ended: 1 down the hole, 2 back up, 3 without Pikmin, 4 without captains
MoviePlayer::MoviePlayer() { }
void MoviePlayer::reset() { }
int MoviePlayer::play(MoviePlayArg& a)
{
	if (isFlag(MVP_IsActive)) { if (wait_count < 8) waiting[wait_count++] = a; return MOVIEPLAY_INQUEUE; }
	strcpy(film, a.mMovieName);
	say("\nfilm "); say(film); say("\n");
	mDelegate1 = a.mDelegateEnd; mDelegate2 = a.mDelegateStart; mNaviID = a.mNaviID;
	mDemoState = DEMOSTATE_Loading;
	setFlag(MVP_IsActive);
	return MOVIEPLAY_SUCCESS;
}
bool MoviePlayer::isPlaying(char* name) { return mDemoState != DEMOSTATE_Inactive && !strcmp(name, film); }
bool MoviePlayer::update(Controller*, Controller*)
{
	if (mDemoState == DEMOSTATE_Inactive) return false;
	static const char* const last[] = { "s09_holein", "s0C_cv_escape", "s05_pikminzero", "s03_orimadown" };
	for (int i = 0; i < 4; i++) if (!strcmp(film, last[i]) && (i < 3 || naviMgr->mDeadNavis == 1)) over = i + 1;
	if (over) tell_last();
	if (mDelegate2) mDelegate2->invoke(mCurrentConfig, 0, mNaviID);
	mDemoState = DEMOSTATE_Inactive;
	resetFlag(MVP_IsActive);
	if (mDelegate1) mDelegate1->invoke(mCurrentConfig, 0, mNaviID);
	if (over) { wait_count = 0; return true; }
	if (wait_count) { MoviePlayArg a = waiting[0]; for (int i = 1; i < wait_count; i++) waiting[i - 1] = waiting[i]; wait_count--; play(a); }
	return true;
}
void MoviePlayer::clearSuspendedDemo() { wait_count = 0; }
bool MovieConfig::is(char* name) { return !strcmp(name, film); }
}

// ---- What a tick is

u32 digest;
static bool shows;
void fold(u32 w) { digest = (digest ^ w) * 16777619u; digest ^= digest >> 15; if (shows) { say_hexadecimal(w); say(" "); } }
static void fold(f32 x) { u32 w; memcpy(&w, &x, 4); fold(w); }
static void line(const char* name, int n) { say("\n"); say(name); say_number(n); }
static void word(u32 w) { say(" "); say_hexadecimal(w); }
static void word(f32 x) { u32 w; memcpy(&w, &x, 4); word(w); }
static void word(const Vector3f& v) { word(v.x); word(v.y); word(v.z); }
static void word(Matrixf& m) { for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) word(m.mMatrix.mtxView[i][j]); }
static void fold(const Vector3f& v) { fold(v.x); fold(v.y); fold(v.z); }

/* A recorded play: what it begins with, and then what the first controller says in each tick. */
struct Play { u32 seed, floor; u8 pikmin[7][3]; u8 rest[3]; };
struct Press { u16 down; s8 x, y, cx, cy; u8 left, right; };
static Press press_now, press_before;
extern "C" u32 PADRead(PADStatus* all)
{
	for (int i = 0; i < 4; i++) { memset(&all[i], 0, sizeof(all[i])); all[i].err = i ? -1 : 0; }
	all[0].button   = press_now.down;
	all[0].stickX   = press_now.x; all[0].stickY = press_now.y;
	all[0].substickX = press_now.cx; all[0].substickY = press_now.cy;
	all[0].triggerLeft = press_now.left; all[0].triggerRight = press_now.right;
	return 0;
}
// The two questions whether to leave, without their pictures: A says yes and B says no, from the tick after on.
static bool is_asked, is_bare, is_course;
static int answer()
{
	if (is_asked) { is_asked = false; return 0; }
	u16 now = press_now.down & ~press_before.down;
	return now & 0x100 ? 1 : now & 0x200 ? 2 : 0;
}
// What the floor told its screen last.
static og::Screen::DispMemberCave shown;
static bool is_shown;
namespace Screen {
bool Game2DMgr::setDispMember(og::Screen::DispMemberBase* d) { if (is_course) return true; shown = *(og::Screen::DispMemberCave*)d; is_shown = true; return true; }
bool Game2DMgr::is_GameCave() { return !is_course; }
bool Game2DMgr::open_CaveMoreMenu(og::Screen::DispMemberCaveMore&) { is_asked = true; return !is_bare; }
bool Game2DMgr::open_KanketuMenu(og::Screen::DispMemberKanketuMenu&) { is_asked = true; return !is_bare; }
bool Game2DMgr::open_CaveInMenu(og::Screen::DispMemberAnaDemo&) { is_asked = true; return !is_bare; }
int Game2DMgr::check_CaveInMenu() { return answer(); }
int Game2DMgr::check_CaveMoreMenu() { return answer(); }
int Game2DMgr::check_KanketuMenu() { return answer(); }
// The pages of the ship and the Onyons stand for themselves here: the stick asks for one more to come out (up) or to go in (down) in each tick, the
// other stick the same for purple ones, and A or B ends it.
static int menu_out[2], menu_in[2], menu_asks[2];
static void open_page(int i, og::Screen::DataContena& d)
{
	int room = MAX_PIKI_COUNT - d.mOnMapCount, lives = d.mInOnionCount;
	menu_out[i] = lives < room ? lives : room; menu_in[i] = d.mInSquadCount; menu_asks[i] = 0;
	if (menu_out[i] < 0) menu_out[i] = 0;
}
static int page_answer()
{
	Navi* n = naviMgr->getActiveNavi();
	if (!n || !n->mController1) return 0;
	f32 by[2] = { n->mController1->mMStick.mYPos, n->mController1->mSStick.mYPos };
	for (int i = 0; i < 2; i++) {
		if (by[i] > 0.5f && -menu_asks[i] < menu_out[i]) menu_asks[i]--;
		if (by[i] < -0.5f && menu_asks[i] < menu_in[i]) menu_asks[i]++;
	}
	u16 now = press_now.down & ~press_before.down;
	return now & 0x100 ? 2 : now & 0x200 ? 1 : 0;
}
bool Game2DMgr::open_Contena(og::Screen::DispMemberContena& d) { menu_out[1] = menu_in[1] = menu_asks[1] = 0; open_page(0, d.mDataContena); return true; }
bool Game2DMgr::open_UfoMenu(og::Screen::DispMemberUfoGroup& d) { open_page(0, d.mContena1.mDataContena); open_page(1, d.mContena2.mDataContena); return true; }
int Game2DMgr::check_Contena() { return page_answer(); }
int Game2DMgr::check_UfoMenu() { return page_answer(); }
int Game2DMgr::result_Contena() { return menu_asks[0]; }
void Game2DMgr::result_UfoMenu(int* a, int* b) { *a = menu_asks[0]; *b = menu_asks[1]; }
}
static int number(const char* t) { int n = 0; while (*t) n = n * 10 + *t++ - '0'; return n; }
static void say_whole(int n) { if (n < 0) { say("-"); n = -n; } say_number(n); }
// `ModelMgr::createModel`: each body has a heap for its model, as large as its largest one needs, so the next one stands
// where the last one stood. What was told of the first, like the balls of a Pikmin, goes by the next one then.
static bool is_tracing;    // It says who throws the dice, and the like.
u32 take_from(u32 at);
void clear_memory(u32 at, u32 size);
SysShape::Model* SysShape::ModelMgr::createModel(int model, int heap)
{
	if (!mModelData[model]) return nullptr;
	static struct { ModelMgr* of; u32 at, size, used; } all[64];
	int k = 0;
	while (k < 63 && all[k].of && all[k].of != this) k++;
	if (!all[k].of) {
		u32 from = take_from(0), most = 0;
		for (int i = 0; i < mModelDataLimit; i++) {
			if (!mModelData[i]) continue;
			take_from(from);
			SysShape::Model* m = new SysShape::Model(mModelData[i], mModelFlags, mViewNum);
			if (mDelegate) mDelegate->invoke(m);
			u32 end = take_from(from);
			clear_memory(from, end - from);
			if (end - from > most) most = end - from;
		}
		if (is_tracing) { say("bodies "); say_number(mHeapLimit); say(" of "); say_number(most); say(" bytes at most\n"); }
		all[k].of = this; all[k].at = from; all[k].size = most + 64;
		take_from(from + all[k].size * mHeapLimit);
	}
	const u32 size = all[k].size;
	u32 at = all[k].at + size * heap;
	clear_memory(at, all[k].used);
	u32 was = take_from(at);
	SysShape::Model* m = new SysShape::Model(mModelData[model], mModelFlags, mViewNum);
	if (mDelegate) mDelegate->invoke(m);
	u32 end = take_from(was);
	if (end > at + size) { say("a model is too large\n"); leave(3); }
	if (end - at > all[k].used) all[k].used = end - at;
	return m;
}
/* The original's dice, which also count who throws them. */
static struct { u32 from; u32 times; } throwers[256];
static u32 dice_now = 1;
extern "C" int rand()
{
	u32 from = (u32)__builtin_return_address(0);
	int i    = 0;
	while (i < 255 && throwers[i].from && throwers[i].from != from) i++;
	throwers[i].from = from; throwers[i].times++;
	dice_now = dice_now * 1103515245u + 12345u;
	return dice_now >> 16 & 0x7FFF;
}
extern "C" void srand(u32 seed) { dice_now = seed; }
static void say_throwers(int tick)
{
	say("dice in tick "); say_whole(tick); say(":");
	for (int i = 0; i < 256 && throwers[i].from; i++) { say(" "); say_hexadecimal(throwers[i].from); say("x"); say_number(throwers[i].times); throwers[i].from = throwers[i].times = 0; }
	say("\n");
}
// `FLT_MAX` of the original, which has it from a library that is not here.
extern "C" { int __float_max[] = { 0x7F7FFFFF }; int __float_epsilon[] = { 0x34000000 }; }
Creature* find_way_out();
#include "outing/pilot.h"
/* Its first step is written for the console's chip alone, and no other compiler sees it. */
void JMAQuatLerp(const Quaternion* p, const Quaternion* q, f32 t, Quaternion* to)
{
	f32 a = p->x * q->x, b = p->y * q->y;
	a = __builtin_fmaf(p->z, q->z, a); b = __builtin_fmaf(p->w, q->w, b);
	f32 with = a + b;
	const f32* x = &p->x; const f32* y = &q->x;
	f32 r[4];
	for (int i = 0; i < 4; i++) r[i] = with < 0.0f ? __builtin_fmaf(-t, x[i] + y[i], x[i]) : __builtin_fmaf(-t, x[i] - y[i], x[i]);
	to->x = r[0]; to->y = r[1]; to->z = r[2]; to->w = r[3];
}
// What keeps the pages: it says yes to whatever it is asked.
struct Nodder { virtual int a() { return 1; } virtual int b() { return 1; } virtual int c() { return 1; } virtual int d() { return 1; } virtual int e() { return 1; } virtual int f() { return 1; } virtual int g() { return 1; } virtual int h() { return 1; } virtual int i() { return 1; } virtual int j() { return 1; } virtual int k() { return 1; } virtual int l() { return 1; } int rest[256]; };
static Nodder nodder;
static void show_state(SingleGameSection* g, int tick)
{
	say_number(tick); say(" game "); say_number(g->mFsm->getCurrID(g));
	for (int i = 0; i < 2; i++) {
		Navi* n = naviMgr->getAt(i);
		say(i ? " | " : " captain "); say_number(n->mCurrentState ? n->mCurrentState->mId : 99);
		Vector3f p = n->getPosition();
		say(" "); say_whole((int)p.x); say(" "); say_whole((int)p.y); say(" "); say_whole((int)p.z);
	}
	int of[40] = {0}, acts[20] = {0}, n = 0;
	Iterator<Piki> it(pikiMgr);
	CI_LOOP(it) { Piki* p = *it; if (!p->isAlive()) continue; n++; of[p->mCurrentState ? p->mCurrentState->mId : 39]++; acts[p->mBrain->mActionId + 1]++; }
	say(" pikmin "); say_number(n); say(" states");
	for (int i = 0; i < 40; i++) if (of[i]) { say(" "); say_number(i); say("x"); say_number(of[i]); }
	say(" acts");
	for (int i = 0; i < 20; i++) if (acts[i]) { say(" "); say_whole(i - 1); say("x"); say_number(acts[i]); }
	say("\n   ");
	Iterator<Piki> w(pikiMgr);
	CI_LOOP(w) {
		Piki* p = *w;
		if (p->isAlive() && p->getStateID() != 0) { Vector3f at = p->getPosition(), v = p->getVelocity(); say(" pikmin "); say_number(p->getStateID()); say(p->isStickTo() ? " stuck" : ""); say(" at "); say_whole((int)at.x); say(" "); say_whole((int)at.y); say(" "); say_whole((int)at.z); say(" goes "); say_whole((int)v.y); }
	}
	GeneralMgrIterator<EnemyBase> e(generalEnemyMgr);
	for (e.first(); !e.isDone(); e.next()) {
		EnemyBase* o = e.getObject();
		Vector3f p   = o->getPosition();
		say(" foe "); say_number(o->getStateID()); say(" "); say_whole((int)o->mHealth); say(" at "); say_whole((int)p.x); say(" "); say_whole((int)p.y); say(" "); say_whole((int)p.z);
	}
	PelletIterator q;
	for (q.first(); !q.isDone(); q.next()) {
		Pellet* o  = *q;
		Vector3f p = o->getPosition();
		say(" load "); say(o->getConfigName()); say(" "); say_number(o->getStateID()); say(" by "); say_number(o->getTotalCarryPikmins()); say(" at "); say_whole((int)p.x); say(" "); say_whole((int)p.y); say(" "); say_whole((int)p.z);
	}
	if (ItemOnyon::mgr && ItemOnyon::mgr->mPod) { Vector3f p = ItemOnyon::mgr->mPod->getPosition(); say(" pod "); say_whole((int)p.x); say(" "); say_whole((int)p.z); }
	say(" money "); say_number(playData->getCavePokoCount());
	say("\n");
}

static bool tells;
static int tick;
#include "outing/lines.h"
static void tell_last() { if (tells) tell_tick(tick); }
bool is_marking;    // from the first tick on, for a build that counts each function that runs
void say_marks();
/* `outing <copy> <play>` plays a recorded play. `outing record <copy> <cave file> <floor> <seed> <red> <blue> <yellow>
 * <purple> <white> <ticks>` lets the player play, and writes what it was asked, what it pressed and all that came of it,
 * which is what `duels.puck` plays again. `outing dice` with the same words tells in place of that who throws the dice,
 * by the places in the code. */
// Nor does a treasure begin one: each of them has been in the pod once before. Only what there is but one of and an enemy still holds hasn't, or it would throw nothing.
static void no_films() {
	for (int i = 0; i < PelletOtakara::mgr->mConfigList->mConfigCnt; i++) playData->mZukanStat->mOtakara(i) |= KindCounter::KCF_Earned;
	for (int i = 0; i < PelletItem::mgr->mConfigList->mConfigCnt; i++) playData->mZukanStat->mItem(i) |= KindCounter::KCF_Earned;
	GeneralMgrIterator<EnemyBase> it(generalEnemyMgr);
	CI_LOOP(it) {
		EnemyBase* e = it.getObject();
		s16 code = e->mPelletDropCode.mValue;
		if (!code || e->mHeldPellet) continue;
		BasePelletMgr* m = code >> 8 == PelletType::Upgrade ? (BasePelletMgr*)PelletItem::mgr : PelletOtakara::mgr;
		if (strcmp("yes", m->mConfigList->mConfigs[code & 255].mParams.mUnique.mData)) continue;
		if (code >> 8 == PelletType::Upgrade) playData->mZukanStat->mItem(code & 255) &= ~KindCounter::KCF_Earned;
		else playData->mZukanStat->mOtakara(code & 255) &= ~KindCounter::KCF_Earned;
	}
}

int ask(int argc, char** argv)
{
	Play play;
	int ticks, every = 0;
	Press* presses = nullptr;
	const char* cave = nullptr;
	bool is_piloted  = true;
	bool tells_dice  = argc == 12 && !strcmp(argv[1], "dice");
	bool tells_all   = argc == 13;    // and who stands over each square
	if (tells_all) argc--;
	is_tracing = tells_dice;
	if (argc == 12 && (tells_dice || !strcmp(argv[1], "record"))) {
		memset(&play, 0, sizeof play);
		cave       = argv[3];
		play.floor = number(argv[4]) & 255;
		play.seed  = number(argv[5]);
		static const int color[] = { 1, 0, 2, 3, 4 };
		for (int i = 0; i < 5; i++) play.pikmin[color[i]][0] = number(argv[6 + i]);
		play.rest[0] = tells_all ? 6 : 2;
		ticks        = number(argv[11]);
		say("play");
		for (int i = 3; i < 11; i++) { say(" "); say(argv[i]); }
		say("\n");
		argv++;
	} else {
		u32 size;
		char* b = load_file(argv[2], size);
		play    = *(Play*)b;
		ticks   = (size - sizeof(Play)) / sizeof(Press);
		presses = new Press[ticks];
		memcpy(presses, b + sizeof(Play), ticks * sizeof(Press));
		every      = argc > 3 ? number(argv[3]) : 0;
		is_piloted = argc > 4;
		if (is_piloted) ticks = number(argv[4]);
		shows_files = argc > 5;
	}
	Pilot pilot;
	memset(&pilot, 0, sizeof pilot);
	if (is_piloted) pilot.dice = play.seed * 7919u + 12345u;
	pilot.dice_first = play.seed;
	pilot.leaves_from = play.rest[0] & 1 ? -1 : ticks * 2 / 3;
	make_heap();
	open_disc(argv[1]);
	screen.fbWidth = 608; screen.efbHeight = 448;
	sys             = (System*)new char[sizeof(System)];
	sys->mTimers    = (SysTimers*)new char[sizeof(SysTimers)];
	sys->mDeltaTime = 1.0f / 30.0f;
	sys->mGfx       = new Graphics;
	gLoadResourceMgr = new LoadResource::Mgr;
	JUTGamePad::init();
	PelletList::Mgr::globalInstance();
	stageList = new Stages;
	PlayData::construct();
	static char voices[sizeof(PSGame::SeMgr)];    // what stone says when it breaks: nothing, but it asks who would say it
	PSSystem::SingletonBase<PSGame::SeMgr>::sInstance = (PSGame::SeMgr*)voices;
	say("lists\n");
	SingleGameSection* g = new SingleGameSection(nullptr);
	gameSystem = new GameSystem(g);
	gameSystem->init();
	g->BaseHIOSection::initHIO(nullptr);
	moviePlayer = new MoviePlayer;
	g->mMovieFinishCallback = new Delegate3<BaseGameSection, MovieConfig*, u32, u32>(g, &BaseGameSection::movieDone);
	g->mMovieStartCallback  = new Delegate3<BaseGameSection, MovieConfig*, u32, u32>(g, &BaseGameSection::onMovieStart);
	g->initJ3D();
	g->mFsm = new SingleGame::FSM;
	g->mFsm->init(g);
	say("states\n");
	g->setupFixMemory_dvdload();
	say("fixed\n");
	Radar::mgr = new Radar::Mgr;
	// `course_2` in place of a cave's file is the third ground level, and `course_2_5` what it is on the sixth day.
	is_course = cave && !strncmp(cave, "course_", 7);
	g->mCurrentCourseInfo = stageList->getCourseInfo(is_course ? cave[7] - '0' : 0);
	g->mInCave = !is_course;
	gameSystem->mIsInCave = !is_course;
	if (is_course && cave[8]) gameSystem->mTimeMgr->mDayCount = number(cave + 9);
	g->mCurrentFloor = play.floor & 255;
	// The first of the three: 1 for the cave with nobody in it, and with nothing after a tick but the camera.
	is_bare = play.rest[0] & 1;
	if (cave) strcpy(g->mCaveFilename, cave); else strcpy(g->mCaveFilename, play.rest[0] & 8 ? "made_2.txt" : is_bare && !(play.rest[0] & 16) ? "made_1.txt" : "made_0.txt");
	// The two caves that the code of a kind asks for, by the names of their files.
	if (!strcmp(g->mCaveFilename, "forest_1.txt")) g->mCaveID.setID('f_01'); else if (!strcmp(g->mCaveFilename, "forest_2.txt")) g->mCaveID.setID('f_02'); else if (!strcmp(g->mCaveFilename, "forest_3.txt")) g->mCaveID.setID('f_03'); else if (!strcmp(g->mCaveFilename, "last_2.txt")) g->mCaveID.setID('l_02'); else if (!strcmp(g->mCaveFilename, "isle_1.txt")) g->mCaveID.setID('y_01'); else if (!strcmp(g->mCaveFilename, "isle_4.txt")) g->mCaveID.setID('y_04');
	GameStat::clear();
	for (int i = 0; i < 7; i++) for (int k = 0; k < 3; k++) playData->mCaveSaveData.mCavePikis.getCount(i, k) = play.pikmin[i][k];
	for (int i = 0; i < 64; i++) playData->setDemoFlag(i);
	for (int i = 0; i < 5; i++) playData->setMeetPikmin(i);    // nor does a color that is new to the player begin one
	for (int i = 0; i < 2; i++) playData->mSprayCount[i] = play.rest[0] & 2 ? 3 : 0;
	if (play.rest[0] & 2 && play.seed % 4 == 3) playData->mOlimarData[0].getItem(OlimarData::ODII_ProfessionalNoisemaker);    // the whistle plucks
	for (int i = 0; i < 2; i++) {
		u32 life = play.floor >> (8 + 8 * i) & 255;    // 255 says that the captain lies lost on a floor above
		playData->mNaviLifeMax[i] = life && life != 255 ? life : 100.0f;
		if (life == 255) playData->mDeadNaviID.setBit(i);
	}
	playData->mCaveSaveData.mActiveNaviID = play.floor >> 24 & 1;
	if (is_course) {
		// The caves of the course have been seen, so that no film shows them.
		for (int i = 0; i < 4; i++) for (int k = 0; k < playData->mCaveOtakara[i].mCaveCount; k++) playData->mCaveOtakara[i].mVisitStatus[k] = 1;
		for (int i = 0; i < 5; i++) { playData->setMeetPikmin(i); playData->setContainer(i); if (i < 3) playData->setBootContainer(i); playData->mPikiContainer.getCount(i, (play.seed + i) % 3) = (play.seed * 7 + i * 13) % 30; }
		for (int i = 0; i < 16; i++) playData->mDebtProgressFlags.setBit(i);
		playData->mCaveSaveData.mDayTime = play.seed % 5 == 4 ? 18.7f : 9.0f;    // some come back shortly before sunset
	}
	srand(play.seed);
	g->setupFloatMemory();
	g->postSetupFloatMemory();
	no_films();
	say("floor\n");
	if (every && !is_course) {
		RoomMapMgr* m = static_cast<RoomMapMgr*>(mapMgr);
		Iterator<MapRoom> r(&m->mRoomMgr);
		CI_LOOP(r) {
			Matrixf& t = (*r)->mRoomSpaceMtx;
			say("room "); say((*r)->mUnit->mName); say(" at "); say_whole((int)t.mMatrix.mtxView[0][3]); say(" "); say_whole((int)t.mMatrix.mtxView[2][3]); say(" turned "); say_whole((int)t.mMatrix.mtxView[0][0]); say(" "); say_whole((int)t.mMatrix.mtxView[0][2]); say("\n");
		}
	}
	tells = play.rest[0] & 2;
	tells_cells = play.rest[0] & 4;
	if (tells) tell_floor();
	const int where = is_course ? SingleGame::SGS_Game : SingleGame::SGS_Cave;
	// Whoever comes with Pikmin comes out of a cave, and anybody else begins a day.
	int company = 0;
	for (int i = 0; i < 7; i++) for (int k = 0; k < 3; k++) company += play.pikmin[i][k];
	SingleGame::GameArg begins(true, company ? SingleGame::MapEnter_CaveGeyser : SingleGame::MapEnter_NewDay);
	g->mFsm->transit(g, where, is_course ? &begins : nullptr);
	if (tells) tell_tick(-1);
	if (tells_dice) say_throwers(-1);
	is_marking = true;
	for (tick = 0; tick < ticks; tick++) {
		where_astray = tick;
		press_before = press_now;
		press_now = is_piloted ? pilot.think(tick) : presses[tick];
		if (is_piloted) { u32 w[2]; memcpy(w, &press_now, 8); if (!tells_dice) { say("\npress "); say_hexadecimal(w[0]); say(" "); say_hexadecimal(w[1]); say("\n"); } }
		sound_count = 0;
		JUTGamePad::read();
		if (g->mFsm->getCurrID(g) == where) no_films();
		if (is_bare && g->mFsm->getCurrID(g) == SingleGame::SGS_Cave) g->BaseGameSection::doUpdate(); else g->doUpdate();
		if (over) {
			if (tells) tell_over();
			break;
		}
		if (is_course && g->mFsm->getCurrID(g) == SingleGame::SGS_DayEnd) {
			// The sun has set: on until the page with what the day has brought.
			*(Nodder**)&Screen::gGame2DMgr->mScreenMgr = &nodder;
			SingleGame::DayEndState* evening = static_cast<SingleGame::DayEndState*>(g->mCurrentState);
			for (int i = 0; i < 40 && !(i && evening->mStatus == SingleGame::DayEndState::DESTATE_Cleanup && !moviePlayer->isFlag(MVP_IsActive)); i++) g->doUpdate();
			// What `DayEndState::exec` does next, but for that page.
			pikiMgr->forceEnterPikmins(false);
			g->advanceDayCount();
			over = 5;
			if (tells) { tell_over(); tell_night(evening->mLeftBehindPikis); }
			break;
		}
		if (gameSystem->paused()) {
			cameraMgr->controllerLock(CAMNAVI_Both);
			cameraMgr->update();
			cameraMgr->controllerUnLock(CAMNAVI_Both);
		} else if (cameraMgr) cameraMgr->update();
		if (tells) tell_tick(tick);
		if (tells_dice) say_throwers(tick);
		if (every && tick % every == 0) show_state(g, tick);
		if (g->mFsm->getCurrID(g) != where) { say("left the cave\n"); break; }
	}
	is_marking = false;
	say_marks();
	return 0;
}
