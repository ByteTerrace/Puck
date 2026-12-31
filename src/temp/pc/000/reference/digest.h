/* The digest of all that a level is made of, as src/temporary/pc/000/traces.puck makes it of the port: FNV-1a of 32 bits over words
   of 32 bits, the lowest byte first. A program that is made of the released source includes this and has `tics` and
   `shown`. This file is under the GNU General Public License, version 2 or later: see README.md. */

typedef unsigned int word32;
#define FNV_BASIS 2166136261u
#define FNV_PRIME 16777619u

static word32 all, part;
static const char *group;

static word32 fold(word32 h, word32 w)
{
    h = (h ^ (w & 255)) * FNV_PRIME;
    h = (h ^ ((w >> 8) & 255)) * FNV_PRIME;
    h = (h ^ ((w >> 16) & 255)) * FNV_PRIME;
    return (h ^ (w >> 24)) * FNV_PRIME;
}
static void word(const char *name, int nth, int w)
{
    all = fold(all, (word32) w);
    part = fold(part, (word32) w);
    if (shown == tics) printf("%s %d %s %d\n", group, nth, name, w);
}
static void begin(const char *name) { group = name; part = FNV_BASIS; }

/* The place of each thing in the list of the thinkers, by its address. */
#define SLOTS 65536
static void *slot_of[SLOTS];
static int place_in[SLOTS];
static unsigned slot(void *p)
{
    unsigned at = (((unsigned long) p) >> 2) * 2654435761u >> 16;
    while (slot_of[at] && slot_of[at] != p) at = (at + 1) & (SLOTS - 1);
    return at;
}
static int place(void *p) { unsigned at; if (!p) return -1; at = slot(p); return slot_of[at] ? place_in[at] : -1; }

static void digest(void)
{
    int i, k, n, dice, people, things, world;
    thinker_t *t;
    extern int prndindex;

    all = FNV_BASIS;
    begin("dice");
    word("play", 0, prndindex);
    word("other", 0, rndindex);
    word("leveltime", 0, leveltime);
    dice = part;

    memset(slot_of, 0, sizeof(slot_of));
    n = 0;
    for (t = thinkercap.next; t != &thinkercap; t = t->next)
        if (t->function.acp1 == (actionf_p1) P_MobjThinker) { unsigned at = slot(t); slot_of[at] = t; place_in[at] = n++; }

    begin("player");
    for (i = 0; i < MAXPLAYERS; i++)
    {
        player_t *p = &players[i];
        if (!playeringame[i]) continue;
        word("place", i, place(p->mo));
        word("x", i, p->mo ? p->mo->x : 0);
        word("y", i, p->mo ? p->mo->y : 0);
        word("z", i, p->mo ? p->mo->z : 0);
        word("momx", i, p->mo ? p->mo->momx : 0);
        word("momy", i, p->mo ? p->mo->momy : 0);
        word("momz", i, p->mo ? p->mo->momz : 0);
        word("angle", i, p->mo ? (int) p->mo->angle : 0);
        word("playerstate", i, p->playerstate);
        word("health", i, p->health);
        word("armorpoints", i, p->armorpoints);
        word("armortype", i, p->armortype);
        word("readyweapon", i, p->readyweapon);
        word("pendingweapon", i, p->pendingweapon);
        for (k = 0; k < NUMWEAPONS; k++) word("weaponowned", i * 16 + k, p->weaponowned[k] ? 1 : 0);
        for (k = 0; k < NUMAMMO; k++) word("ammo", i * 16 + k, p->ammo[k]);
        for (k = 0; k < NUMPOWERS; k++) word("power", i * 16 + k, p->powers[k]);
        for (k = 0; k < NUMCARDS; k++) word("card", i * 16 + k, p->cards[k] ? 1 : 0);
        for (k = 0; k < NUMPSPRITES; k++)
        {
            word("sprite", i * 16 + k, p->psprites[k].state ? (int) (p->psprites[k].state - states) : 0);
            word("spritetics", i * 16 + k, p->psprites[k].state ? p->psprites[k].tics : 0);
        }
        word("killcount", i, p->killcount);
        word("itemcount", i, p->itemcount);
        word("secretcount", i, p->secretcount);
        word("viewz", i, p->viewz);
    }
    people = part;

    begin("thing");
    n = 0;
    for (t = thinkercap.next; t != &thinkercap; t = t->next)
    {
        mobj_t *mo = (mobj_t *) t;
        if (t->function.acp1 != (actionf_p1) P_MobjThinker) continue;
        word("type", n, mo->type);
        word("x", n, mo->x);
        word("y", n, mo->y);
        word("z", n, mo->z);
        word("momx", n, mo->momx);
        word("momy", n, mo->momy);
        word("momz", n, mo->momz);
        word("angle", n, (int) mo->angle);
        word("state", n, (int) (mo->state - states));
        word("tics", n, mo->tics);
        word("health", n, mo->health);
        word("flags", n, mo->flags);
        word("target", n, place(mo->target));
        n++;
    }
    word("count", 0, n);
    things = part;

    begin("world");
    for (i = 0; i < numsectors; i++)
    {
        word("floor", i, sectors[i].floorheight);
        word("ceiling", i, sectors[i].ceilingheight);
        word("light", i, sectors[i].lightlevel);
    }
    for (i = 0; i < numlines; i++) word("special", i, lines[i].special);
    for (i = 0; i < numsides; i++)
    {
        word("textureoffset", i, sides[i].textureoffset);
        word("rowoffset", i, sides[i].rowoffset);
    }
    world = part;

    if (!shown) printf("%d %08x %08x %08x %08x %08x\n", tics, all, dice, people, things, world);
}
