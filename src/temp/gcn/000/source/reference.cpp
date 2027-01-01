/* The original's own functions, asked the questions that probes.puck asks of the port. */
#include "types.h"
#include "trig.h"
#include "Dolphin/rand.h"
#include "Game/Cave/RandMapMgr.h"
#include "Game/GameSystem.h"
#include "JSystem/JUtility/JUTException.h"
#include "draws.h"
#include "numbers.h"
#include "caves.h"
#include "real.h"
#include "routes.h"
#include "squads.h"
#include "throngs.h"
#include "grounds.h"
#include "marches.h"
#include "cartings.h"
#include "stalkings.h"
#include "models.h"

void give_all_back();

struct Group { const char* name; void (*run)(); u32 cases; };
static const Group groups[] = {
	{ "numbers", numbers, 4096 },
	{ "waves", waves, 1024 },
	{ "tables", tables, 256 },
	{ "floors", floors, 4 },
	{ "ways", ways, 32 },
	{ "squads", squads, 32 },
	{ "throngs", throngs, 8 },
	{ "grounds", grounds, 8 },
	{ "marches", marches, 8 },
	{ "cartings", cartings, 4 },
	{ "stalkings", stalkings, 4 },
};

static u32 number_of(const char* text) { u32 n = 0; while (*text >= '0' && *text <= '9') n = n * 10 + (*text++ - '0'); return n; }
static void run(u32 g, u32 n) { begin_case(g, n); groups[g].run(); give_all_back(); }

/* reference names, or reference real <file of disc.py> <floors for each>, or reference <blocks>, or reference <group> <case>, which writes each word that is folded, or reference <group> <case>
 * <count>, which writes a digest of each of so many cases. */
int ask(int argc, char** argv)
{
	if (argc > 1 && !strcmp(argv[1], "names")) return say_names();
	if (argc > 2 && !strcmp(argv[1], "models")) { shows = argc > 3; return ask_models(argv[2]); }
	if (argc > 3 && !strcmp(argv[1], "real")) return ask_real(argv[2], number_of(argv[3]));
	u32 blocks = argc > 1 ? number_of(argv[1]) : 16;
	if (argc > 2) {
		u32 g = number_of(argv[1]), n = number_of(argv[2]);
		if (argc > 3) {
			for (u32 end = n + number_of(argv[3]); n < end; n++) {
				digest = 2166136261u;
				run(g, n);
				say_number(n); say(" "); say_hexadecimal(digest); say("\n");
			}
			return 0;
		}
		shows = true;
		run(g, n);
		return 0;
	}
	for (u32 g = 0; g < sizeof groups / sizeof groups[0]; g++) {
		for (u32 k = 0; k < blocks; k++) {
			digest = 2166136261u;
			for (u32 n = 0; n < groups[g].cases; n++) run(g, k * groups[g].cases + n);
			say(groups[g].name); say(" "); say_number(k); say(" "); say_hexadecimal(digest); say("\n");
		}
	}
	return 0;
}
