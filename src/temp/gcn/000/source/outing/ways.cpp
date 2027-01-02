/* Where a floor can be left, for the pilot. In a file of its own behind the original's in the link, so that what these
 * headers bring along takes the place of nothing. */
#include "Game/Entities/ItemHole.h"
#include "Game/Entities/ItemBigFountain.h"
#include "Game/Entities/ItemCave.h"
#include "Iterator.h"
using namespace Game;
Creature* find_way_out()
{
	Creature* out = nullptr;
	if (ItemHole::mgr) { Iterator<BaseItem> h(ItemHole::mgr); CI_LOOP(h) out = *h; }
	if (ItemBigFountain::mgr && !out) { Iterator<BaseItem> h(ItemBigFountain::mgr); CI_LOOP(h) out = *h; }
	if (ItemCave::mgr && !out) { Iterator<BaseItem> h(ItemCave::mgr); CI_LOOP(h) out = *h; }
	return out;
}
