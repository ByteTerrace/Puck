/* What the original's own screen over the floor (`ObjCave`, `ObjGround`) makes of made-up flat screens and of what it is told
 * in each tick: a file of fake/gauges.py with its numbers the way round that this processor has them. Of each tick, for each
 * of its six screens, what stands in its panes, where they were drawn and what was; which sounds and effects it asks for. */
#define private public
#define protected public
#define ask ask_screens
#include "screens.cpp"
#undef ask
#include "og/newScreen/Cave.h"
#include "og/newScreen/Ground.h"
#include "og/Screen/BloGroup.h"
#include "og/Screen/DopingScreen.h"
#include "og/Screen/NaviLifeGauge.h"
#include "og/Screen/PikminCounter.h"
#include "og/Screen/SunMeter.h"
#include "og/Screen/TotalPokoScreen.h"
#include "og/Screen/OtakaraSensor.h"
#include "og/Screen/DispMember.h"
#include "og/Sound.h"
#include "Game/MoviePlayer.h"
#include "TParticle2dMgr.h"
#include "System.h"
#include "Graphics.h"
#include "PSM/Scene.h"
#include "JSystem/JUtility/JUTException.h"

u32 taken_so_far();
void leave(int);
void give_back_to(u32);

/* ---- What it says while it goes on: sounds and effects */
static void tell_word(u32 w) { say(" "); say_hexadecimal(w); }
namespace PSSystem {
SysIF* spSysIF;
JAISe* SysIF::playSystemSe(u32 id, u32) { say("\nsound"); tell_word(id); return 0; }
}
void PSStartTresureLaderNoiseSE(u8 state, f32 noise, f32 level) { say("\nnoise"); tell_word(state); tell_word(bits_of(noise)); tell_word(bits_of(level)); }
void PSStartTreasureLaderSE(f32 level) { say("\nblip"); tell_word(bits_of(level)); }
// A scene of sounds that says yes to all it is asked: each word of it is its own address, which is `mov $1, %al; ret` read as code.
static int ask_system(int number, int a) { int r; __asm__ volatile("int $0x80" : "=a"(r) : "a"(number), "b"(a) : "memory"); return r; }
static const u32 scene_at = 0x20C301B0;
static void make_scene()
{
	u32 at[6] = { scene_at & ~4095u, 8192, 7, 0x32, ~0u, 0 };
	ask_system(90, (int)at);
	for (u32 a = scene_at; a + 4 <= at[0] + 8192; a += 4) *(u32*)a = scene_at;
}
namespace PSSystem { SceneMgr* spSceneMgr = (SceneMgr*)scene_at; }
namespace PSM {
void Scene_Ground::changeEnvSE_Noon() { say("\nnoon"); }
void Scene_Cave::startPollutUpSe() { say("\npollution"); }
}
extern "C" int sprintf(char* to, const char* form, ...)
{
	const char** more = (const char**)(&form + 1);
	char* t = to;
	for (; *form; form++) if (*form == '%' && form[1] == 's') { for (const char* s = *more++; *s; s++) *t++ = *s; form++; } else *t++ = *form;
	*t = 0;
	return t - to;
}
extern "C" void OSReport(const char*, ...) { }
void JUTException::panic_f(const char* file, int line, const char* text, ...) { say("\npanic in "); say(file); say(" "); say_number(line); say(": "); say(text); say("\n"); leave(3); }
TParticle2dMgr* particle2dMgr;
JPABaseEmitter* TParticle2dMgr::create(u16 id, Vector2f& at, u8 group, u8 kind) { say("\neffect"); tell_word(id); tell_word(bits_of(at.x)); tell_word(bits_of(at.y)); return (JPABaseEmitter*)16; }

/* ---- The rest of a system */
static u32 dice_now = 1;
extern "C" int rand() { dice_now = dice_now * 1103515245u + 12345u; return dice_now >> 16 & 0x7FFF; }
static GXRenderModeObj picture;
System* sys;
_GXRenderModeObj* System::getRenderModeObj() { return &picture; }
namespace Game { MoviePlayer* moviePlayer; }
static og::Screen::DispMemberCave cave;
static og::Screen::DispMemberGround ground;
static og::Screen::DispMemberBase* told;
og::Screen::DispMemberBase* Screen::ObjBase::getDispMember() { return told; }
void* JKRArchive::getResource(u32, const char* name) { return thing(name); }
// The folder, whose every function gives a picture where it is asked for one, and else a size that is large enough.
static u32 from_folder(void*, u32 kind, const char* name) { return kind == 'TIMG' ? (u32)thing(name) : 1u << 24; }
static void* folder_table[64];
static void** folder = folder_table;

static const u32* take_person(const u32* w, og::Screen::DataNavi& n)
{
	n.mNaviLifeRatio = float_of(w[0]); n.mFollowPikis = w[1]; n.mNextThrowPiki = w[2]; n.mDope1Count = w[3]; n.mDope0Count = w[4]; n.mActiveNaviID = w[5];
	return w + 6;
}
static const u32* take_reading(const u32* w)
{
	for (int i = 0; i < 2; i++) {
		og::Screen::DataGame* g = i ? &ground.mDataGame : &cave.mDataGame;
		g->mSunGaugeRatio = float_of(w[0]); g->mDayNum = w[1]; g->mTotalPikminCount = w[2]; g->mFloorNum = w[3]; g->mMapPikminCount = w[4]; g->mPokoCount = w[5];
	}
	w += 6;
	take_person(w, cave.mOlimarData); w = take_person(w, ground.mOlimarData);
	take_person(w, cave.mLouieData); w = take_person(w, ground.mLouieData);
	cave.mTreasureDist = ground.mTreasureDist = float_of(w[0]); cave.mRadarState = ground.mRadarState = w[1];
	cave.mDrawSensor = ground.mHasRadar = w[2]; cave.mPayDebt = ground.mPayDebt = w[3]; cave.mIsFinalFloor = w[4]; cave.mAppearRadar = w[5];
	cave.mRadarEnabled = ground.mRadarEnabled = w[6]; cave.mAllTreasureGotten = ground.mAllTreasuresGotten = w[7];
	cave.mIsBitterUnlocked = ground.mUnlockedSpicy = w[8]; cave.mIsSpicyUnlocked = ground.mUnlockedBitter = w[9];
	ground.mIsNotDay1 = w[10]; ground.mHasBitter = w[11]; ground.mHasSpicy = w[12];
	return w + 13;
}
static void fold_picture(J2DPane* p)
{
	if (p->mBloBlockType != 'PIC2') return;
	J2DPictureEx* q = (J2DPictureEx*)p;
	fold((u32)q->getBlack()); fold((u32)q->getWhite());
	fold(number_of_picture(q->getTexture(0)));
}
static void one_play(const u32* w, u32 n)
{
	const char* body = (const char*)(w + 1 + *w);
	w++;
	u32 is_cave = *w++;
	dice_now    = *w++;
	thing_count = *w++;
	for (u32 i = 0; i < thing_count; i++) { places[i] = body + *w++; things[i] = body + *w++; }
	J2DPrint::mStrBuff = 0;
	w = take_reading(w);
	og::newScreen::ObjCave* c   = is_cave ? new og::newScreen::ObjCave("cave") : 0;
	og::newScreen::ObjGround* g = is_cave ? 0 : new og::newScreen::ObjGround("ground");
	told = is_cave ? (og::Screen::DispMemberBase*)&cave : &ground;
	say_number(n); say(is_cave ? " cave" : " ground");
	Game::moviePlayer->mFlags.clear();
	if (c) { c->doCreate((JKRArchive*)&folder); c->doStart(0); } else { g->doCreate((JKRArchive*)&folder); g->doStart(0); }
	og::Screen::BloGroup* all_screens = c ? c->mBloGroup : g->mBloGroup;
	u32 times = *w++;
	for (u32 t = 0; t < times; t++) {
		u32 way = *w++, film = *w++;
		w = take_reading(w);
		say("\n"); say_number(n); say(" "); say_number(t);
		Game::moviePlayer->mFlags.typeView = 0;
		if (film) Game::moviePlayer->setFlag(Game::MVP_IsActive);
		if (way == 3) { if (c) c->doEnd(0); else g->doEnd(0); way = 2; }
		u32 ends = c ? way == 0 ? c->doUpdate() : way == 1 ? c->doUpdateFadein() : c->doUpdateFadeout() : way == 0 ? g->doUpdate() : way == 1 ? g->doUpdateFadein() : g->doUpdateFadeout();
		if (way == 1 && ends) { if (c) c->doUpdateFadeinFinish(); else g->doUpdateFadeinFinish(); }
		say("\nends"); tell_word(ends & 255); tell_word(dice_now);
		if (g) { if (ground.mIsNotDay1) g->mSunMeter->show(); else g->mSunMeter->hide(); }
		for (int k = 0; k < all_screens->mScreenNumCurrent; k++) {
			P2DScreen::Mgr_tuning* s = all_screens->mScreens[k];
			say("\nscreen "); say_number(k);
			J2DOrthoGraph graf(0.0f, 0.0f, 640.0f, 480.0f, -1.0f, 1.0f);
			graf.setPort();
			Graphics& gfx = *sys->mGfx;
			places_now = alpha_now = 0;
			digest = 2166136261u;
			if (shows) say("\n");
			s->draw(gfx, graf);
			tell(" drawn ");
			pane_count = 0;
			find_all(s);
			if (shows) say("\n");
			for (int i = 0; i < pane_count; i++) { fold_pane(all[i]); fold_picture(all[i]); }
			tell(" panes ");
			if (shows) say("\n");
			for (int i = 0; i < pane_count; i++) { if (shows) say("after\n"); fold_after(all[i]); }
			tell(" after "); say_number(pane_count);
		}
	}
	say("\n");
}
/* gauges <file> [one] */
int ask(int argc, char** argv)
{
	u32 size;
	char* file = argc > 1 ? load_file(argv[1], size) : 0;
	if (!file) return 1;
	make_scene();
	for (void*& f : folder_table) f = (void*)from_folder;
	picture.fbWidth = 608; picture.efbHeight = 448;
	sys = (System*)new char[sizeof(System)];
	sys->mDeltaTime = 1.0f / 30.0f;
	sys->mGfx = (Graphics*)new char[sizeof(Graphics)];
	new (&sys->mGfx->mOrthoGraph) J2DOrthoGraph(0.0f, 0.0f, 640.0f, 480.0f, -1.0f, 1.0f);
	Game::moviePlayer = (Game::MoviePlayer*)new char[sizeof(Game::MoviePlayer)];
	int only = -1;
	if (argc > 2) { sscanf(argv[2], "%d", &only); shows = true; }
	char* at = file + 4;
	u32 mark = taken_so_far();
	for (u32 n = 0; n < *(u32*)file; n++) {
		const u32* w = (const u32*)(at + 4);
		at += 4 + *(u32*)at;
		if (only < 0 || only == (int)n) one_play(w, n);
		give_back_to(mark);
	}
	return 0;
}
