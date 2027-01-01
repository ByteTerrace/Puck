/* The original's two questions whether to leave a floor (`ObjAnaDemo`) and its pause menu in a cave (`ObjSMenuPauseDoukutu`),
 * with nothing to see: how long they take to come, what the buttons do, what comes of it and which sounds they ask for.
 * questions <seed> <count> */
#define private public
#define protected public
#include "JSystem/J2D/J2DPicture.h"
#include "JSystem/J2D/J2DScreen.h"
#include "og/newScreen/AnaDemo.h"
#include "og/newScreen/SMenu.h"
#include "og/Screen/DispMember.h"
#include "og/Screen/MenuMgr.h"
#include "og/Screen/ogScreen.h"
#include "og/Screen/callbackNodes.h"
#include "og/Screen/anime.h"
#include "og/Sound.h"
#include "PSSystem/PSSystemIF.h"
#include "Controller.h"
#include "System.h"
#include "Graphics.h"
#include "draws.h"
extern "C" int sscanf(const char*, const char*, ...);
u32 taken_so_far();
void give_back_to(u32);
void leave(int);
void* operator new(size_t size, int) { return operator new(size); }
void* operator new[](size_t size, int) { return operator new(size); }
void* operator new(size_t size, JKRHeap*, int) { return operator new(size); }
void* operator new[](size_t size, JKRHeap*, int) { return operator new(size); }

static void tell_word(u32 w) { say(" "); say_hexadecimal(w); }
namespace PSSystem {
SysIF* spSysIF;
JAISe* SysIF::playSystemSe(u32 id, u32) { say(" sound"); tell_word(id); return 0; }
}
System* sys;
extern "C" void OSReport(const char*, ...) { }
void JUTException::panic_f(const char* file, int line, const char* text, ...) { say("\npanic in "); say(file); say(" "); say_number(line); say(": "); say(text); say("\n"); leave(3); }

/* ---- A screen whose every pane is the same one */
static J2DPane* blank;
J2DPane* J2DScreen::search(u64) { return blank; }
bool J2DScreen::set(const char*, u32, JKRArchive*) { return true; }
static char* nothing_at_all() { return new char[1024]; }
namespace og { namespace Screen {
J2DPane* TagSearch(J2DScreen*, u64) { return blank; }
AnimText_Screen* setMenuScreen(JKRArchive*, P2DScreen::Mgr*, u64) { return (AnimText_Screen*)nothing_at_all(); }
AnimText_Screen* setMenuTitleScreen(JKRArchive*, P2DScreen::Mgr*, u64) { return (AnimText_Screen*)nothing_at_all(); }
MenuMgr::MenuMgr() { mIsCursorActive = false; }
void MenuMgr::startCursor(f32 t) { mIsCursorActive = true; }
void MenuMgr::killCursor() { mIsCursorActive = false; }
void MenuMgr::select(u16) { ogSound->setCursor(); }
} }

/* ---- Where it hangs */
static Controller* pad;
static const char* asked;    // what it has its scene do
Controller* Screen::SceneBase::getGamePad() const { return pad; }
bool Screen::SceneBase::setBackupScene() { asked = " back"; return true; }
bool Screen::SceneBase::startScene(StartSceneArg*) { return true; }
bool Screen::SceneBase::setScene(SetSceneArg& a) { asked = " page"; tell_word(a.getSceneType()); return true; }
void Screen::SceneBase::endScene(EndSceneArg*) { asked = " end"; }
void Screen::SceneBase::setColorBG(u8, u8, u8, u8) { }

static void one(u32 seed, u32 n)
{
	begin_case(seed, n);
	u32 kind = draw() % 3, in_danger = draw() % 2, is_stuck = in_danger && draw() % 3 == 0, is_first_day = draw() % 4 == 0, busy = draw() % 3;
	say_number(n); tell_word(kind); tell_word(in_danger); tell_word(is_stuck); tell_word(is_first_day);
	og::newScreen::SceneSMenuBase* scene = (og::newScreen::SceneSMenuBase*)new char[4096];
	pad = (Controller*)new char[sizeof(Controller)];
	Screen::ObjBase* o;
	og::newScreen::ObjAnaDemo* a = 0;
	og::newScreen::ObjSMenuPauseDoukutu* p = 0;
	og::Screen::DispMemberSMenuAll all;
	if (kind == 0) { og::Screen::DispMemberCaveMore* d = new og::Screen::DispMemberCaveMore; d->mCantProceed = is_stuck; d->mPikiInDanger = in_danger; scene->mDispMember = d; }
	if (kind == 1) { og::Screen::DispMemberKanketuMenu* d = new og::Screen::DispMemberKanketuMenu; d->mCantProceed = is_stuck; d->mPikiInDanger = in_danger; scene->mDispMember = d; }
	if (kind == 2) { all.doSetSubMemberAll(); all.mSMenuPauseDoukutu.mPikisInDanger = in_danger; all.mIsDay1 = is_first_day; scene->mDispMember = &all; }
	if (kind < 2) o = a = new og::newScreen::ObjAnaDemo("a"); else o = p = new og::newScreen::ObjSMenuPauseDoukutu("p");
	o->mOwner = scene;
	scene->mFinishState = -1;
	o->create(0);
	o->start(0);
	static const u16 keys[] = { 0x100, 0x200, 0x8, 0x4, 0x100, 0x1000, 0x20, 0x40, 0x400, 0x8 };
	asked = 0;
	for (int t = 0; t < 400 && o->mObjState; t++) {
		u32 r   = draw();
		u32 now = r % 256 < (busy == 0 ? 6u : busy == 1 ? 30u : 110u) ? keys[(r >> 8) % 10] : 0;
		if (busy == 1 && (now & 0x1060)) now = 0x4;
		pad->mButton.mButtonDown = now;
		say("\n"); say_number(n); say(" "); say_number(t); tell_word(now);
		o->update();
		tell_word(o->mObjState);
		if (a) { tell_word(bits_of(a->mSwingMovePosition)); tell_word(a->mCurrMenuSel); tell_word(a->mState); }
		else { tell_word(bits_of(p->mMovePos)); tell_word(p->mMenuState == og::newScreen::PAUSEMENU_YesNo ? p->mCurrGiveupSel : p->mCurrPauseSel); tell_word(p->mMenuState == og::newScreen::PAUSEMENU_YesNo); }
	}
	say("\nover"); say(asked ? asked : " stays");
	if (a) { tell_word(a->mDisp->mSelected); tell_word(a->mDisp->mExitStatus); } else tell_word(scene->mFinishState);
	say("\n");
}
int ask(int argc, char** argv)
{
	int seed = 1, count = 1;
	sscanf(argv[1], "%d", &seed); sscanf(argv[2], "%d", &count);
	sys = (System*)new char[sizeof(System)];
	sys->mDeltaTime = 1.0f / 30.0f;
	blank = new J2DPictureEx(0, JGeometry::TBox2f(0.0f, 0.0f, 9.0f, 9.0f), (const ResTIMG*)0, 0x1040000);
	u32 mark = taken_so_far();
	for (int n = 0; n < count; n++) { one(seed, n); give_back_to(mark); }
	return 0;
}
