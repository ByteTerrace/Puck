/* Plays a demo with the simulation of the released Doom source (linuxdoom-1.10), without a window, sound, network or
   clock, and writes a digest of the state after each tic. It stands in for d_main.c, d_net.c and the i_*.c of the
   source, none of whose other files is changed. See README.md in this folder.

   Copyright (C) 1993-1996 by id Software, Inc. for what is taken from d_main.c. This file is under the GNU General
   Public License, version 2 or later.

   reference <data file> <demo lump> [<tic>]     with a tic, writes each word of the digest of that tic instead */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdarg.h>

#include "doomdef.h"
#include "doomstat.h"
#include "dstrings.h"
#include "sounds.h"
#include "z_zone.h"
#include "w_wad.h"
#include "s_sound.h"
#include "v_video.h"
#include "f_finale.h"
#include "f_wipe.h"
#include "m_argv.h"
#include "m_misc.h"
#include "m_menu.h"
#include "i_system.h"
#include "i_sound.h"
#include "i_video.h"
#include "g_game.h"
#include "hu_stuff.h"
#include "wi_stuff.h"
#include "st_stuff.h"
#include "am_map.h"
#include "p_setup.h"
#include "p_local.h"
#include "r_local.h"
#include "d_main.h"

/* ---- What d_main.c, d_net.c and i_*.c have for the others */

#define MAXEVENTS_HERE 64
event_t events[MAXEVENTS_HERE];
int eventhead, eventtail;
boolean devparm, nomonsters, respawnparm, fastparm, singletics, advancedemo, autostart, drone;
skill_t startskill;
int startepisode, startmap;
char *wadfiles[20];
char basedefault[1024];
FILE *debugfile;
gamestate_t wipegamestate = GS_DEMOSCREEN;
char *pagename;
doomcom_t *doomcom;
doomdata_t *netbuffer;
ticcmd_t localcmds[BACKUPTICS];
ticcmd_t netcmds[MAXPLAYERS][BACKUPTICS];
int nettics[MAXNETNODES];
int maketic, ticdup = 1;
int snd_MusicDevice, snd_SfxDevice, snd_DesiredMusicDevice, snd_DesiredSfxDevice;
int mb_used = 6;
FILE *sndserver;
char *sndserver_filename = "";

static int tics;
static int shown;             /* the tic whose words are written, or 0 */

static void finish(const char *why)
{
    printf("end %d %s\n", tics, why);
    fflush(stdout);
    exit(0);
}

void I_Error(char *error, ...)
{
    va_list args;
    va_start(args, error);
    vfprintf(stderr, error, args);
    va_end(args);
    fprintf(stderr, "\n");
    printf("error after tic %d\n", tics);
    fflush(stdout);
    exit(1);
}
/* The demo ends here: G_CheckDemoStatus calls it for a single demo. */
void I_Quit(void) { finish("demo"); }

void D_AdvanceDemo(void) { }
void D_PageTicker(void) { }
void D_PageDrawer(void) { }
void D_StartTitle(void) { }
void D_PostEvent(event_t *ev) { }
void NetUpdate(void) { }
void D_QuitNetGame(void) { }

byte *I_ZoneBase(int *size) { *size = 64 * 1024 * 1024; return (byte *) calloc(1, *size); }
byte *I_AllocLow(int length) { return (byte *) calloc(1, length); }
int I_GetTime(void) { return gametic; }
void I_WaitVBL(int count) { }
void I_Tactile(int on, int off, int total) { }
void I_StartFrame(void) { }
void I_StartTic(void) { }
ticcmd_t *I_BaseTiccmd(void) { static ticcmd_t none; return &none; }
void I_SetPalette(byte *palette) { }
void I_ReadScreen(byte *scr) { }
void I_UpdateNoBlit(void) { }
void I_FinishUpdate(void) { }
void I_BeginRead(void) { }
void I_EndRead(void) { }
void I_SetChannels() { }
int I_GetSfxLumpNum(sfxinfo_t *sfx) { return 0; }
int I_StartSound(int id, int vol, int sep, int pitch, int priority) { return 1; }
void I_StopSound(int handle) { }
int I_SoundIsPlaying(int handle) { return 0; }
void I_UpdateSoundParams(int handle, int vol, int sep, int pitch) { }
void I_SetMusicVolume(int volume) { }
void I_PauseSong(int handle) { }
void I_ResumeSong(int handle) { }
int I_RegisterSong(void *data) { return 1; }
void I_PlaySong(int handle, int looping) { }
void I_StopSong(int handle) { }
void I_UnRegisterSong(int handle) { }

/* ---- The digest */

#include "digest.h"

/* ---- The program */

int main(int argc, char **argv)
{
    static char none[1] = "";
    static char *no_words[2] = { none, NULL };
    extern int showMessages, screenblocks, numChannels, usegamma;
    byte *demo;
    int k;

    if (argc < 3) { fprintf(stderr, "reference <data file> <demo lump> [<tic>]\n"); return 2; }
    if (argc > 3) shown = atoi(argv[3]);
    myargc = 1;
    myargv = no_words;

    /* What M_LoadDefaults sets without a file, but for the loudness: the DOS program had its 8 of 15 times 8, and how far
       a sound is heard decides whether it draws a number. */
    snd_SfxVolume = 64;
    snd_MusicVolume = 64;
    showMessages = 1;
    screenblocks = 9;
    numChannels = 8;
    usegamma = 0;

    /* In the order of D_DoomMain. */
    V_Init();
    Z_Init();
    wadfiles[0] = argv[1];
    W_InitMultipleFiles(wadfiles);
    gamemode = W_CheckNumForName("MAP01") >= 0 ? commercial
        : W_CheckNumForName("E4M1") >= 0 ? retail
        : W_CheckNumForName("E3M1") >= 0 ? registered : shareware;
    M_Init();
    R_Init();
    P_Init();
    /* S_StartSoundAtVolume only asks whether there are samples, and complains about each sound without. */
    for (k = 1; k < NUMSFX; k++) S_sfx[k].data = (void *) S_sfx;
    S_Init(snd_SfxVolume, snd_MusicVolume);
    HU_Init();
    ST_Init();

    /* The demos were recorded with version 1.9, and the source calls itself 1.10. Their form is the same. The lump stays
       in the cache, so G_DoPlayDemo finds this byte. */
    demo = W_CacheLumpName(argv[2], PU_STATIC);
    if (*demo != 109) { fprintf(stderr, "demo of version %d\n", *demo); return 2; }
    *demo = VERSION;

    /* The last message of the start has no end of its line. */
    printf("\n");
    singledemo = true;
    gametic = 0;
    G_DeferedPlayDemo(argv[2]);
    while (1)
    {
        tics++;
        G_Ticker();
        gametic++;
        digest();
        if (shown == tics) finish("shown");
    }
}
