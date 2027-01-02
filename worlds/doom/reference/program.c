/* The whole program of the released Doom source (linuxdoom-1.10), without a window, sound, network or clock. It stands
   in for the i_*.c of the source alone. Keys come from a script, each turn of the main loop is one tic, and each picture
   that it shows gives one line: its number, a digest of its points, one of its colors, the stage and the tic.
   See README.md in this folder. This file is under the GNU General Public License, version 2 or later.

   program <pictures> <script> <words of the program>...

   The script is `<picture>:<place>[-<pictures>] ...`: from which picture on the key at that place of the keyboard is
   down, and for how many. `shot:<picture>` writes that picture to shot<picture>.raw. The data file is found as the
   program finds it: doom1.wad, doomu.wad or doom2.wad in the folder DOOMWADDIR. */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdarg.h>

#include "doomdef.h"
#include "doomstat.h"
#include "sounds.h"
#include "z_zone.h"
#include "w_wad.h"
#include "s_sound.h"
#include "v_video.h"
#include "m_argv.h"
#include "i_system.h"
#include "i_sound.h"
#include "i_video.h"
#include "i_net.h"
#include "d_main.h"
#include "d_net.h"
#include "p_local.h"
#include "r_local.h"

typedef unsigned int word32;

extern boolean singletics;
extern byte gammatable[5][256];

static int pictures, most;
static char *script;
static byte shown[768];
static word32 look;

static word32 digest(byte *from, int count)
{
    word32 h = 2166136261u;
    while (count--) h = (h ^ *from++) * 16777619u;
    return h;
}

/* ---- i_system.h */

void I_Error(char *error, ...)
{
    va_list args;
    va_start(args, error);
    printf("error ");
    vprintf(error, args);
    va_end(args);
    printf("\n");
    fflush(stdout);
    exit(1);
}
void I_Quit(void)
{
    printf("quit%s\n", gameaction == ga_completed || gamestate == GS_INTERMISSION ? ", the level was done" : "");
    fflush(stdout);
    exit(0);
}
/* One tic for each turn of the main loop. */
void I_Init(void) { singletics = true; }
byte *I_ZoneBase(int *size) { *size = 64 << 20; return (byte *) malloc(*size); }
/* The clock stands while the main loop goes round, as NetUpdate would make commands ahead by it. While one picture runs
   down before another it goes one on for each that is shown, so that is one step for each. */
extern int gametime;
static int now, has_shown;
int I_GetTime(void)
{
    now += has_shown;
    has_shown = 0;
    return now;
}
void I_StartFrame(void) { has_shown = 0; gametime = now; }
ticcmd_t *I_BaseTiccmd(void) { static ticcmd_t none; return &none; }
byte *I_AllocLow(int length) { byte *p = (byte *) malloc(length); memset(p, 0, length); return p; }
void I_Tactile(int on, int off, int total) {}

/* ---- The keys: the places of the keyboard as the hardware numbers them, and what the program calls these keys */

static int key_at(int place)
{
    static char rows[] = "\0\0331234567890-=\177\tqwertyuiop[]\r\0asdfghjkl;'`\0\\zxcvbnm,./\0*\0 ";
    if (place > 0 && place < 58 && place < sizeof(rows) && rows[place]) return rows[place];
    if (place >= 59 && place <= 68) return KEY_F1 + place - 59;
    switch (place)
    {
        case 29: case 97: return KEY_RCTRL;
        case 42: case 54: return KEY_RSHIFT;
        case 56: case 100: return KEY_RALT;
        case 57: return ' ';
        case 87: return KEY_F11;
        case 88: return KEY_F12;
        case 103: return KEY_UPARROW;
        case 105: return KEY_LEFTARROW;
        case 106: return KEY_RIGHTARROW;
        case 108: return KEY_DOWNARROW;
        case 119: return KEY_PAUSE;
    }
    return 0;
}

/* What went up or down since the last look, in the order of the pictures. */
void I_StartTic(void)
{
    static int seen;
    int at, from, place, count;
    char *s;
    event_t event;
    for (at = seen + 1; at <= pictures + 1; at++)
        for (s = script; *s; s++)
        {
            if (*s < '0' || *s > '9') { while (*s && *s != ' ') s++; if (!*s) break; continue; }
            from = atoi(s);
            while (*s != ':') s++;
            place = atoi(++s);
            while (*s >= '0' && *s <= '9') s++;
            count = 2;
            if (*s == '-') { count = atoi(++s); while (*s >= '0' && *s <= '9') s++; }
            memset(&event, 0, sizeof(event));
            event.data1 = key_at(place);
            if (at == from) { event.type = ev_keydown; D_PostEvent(&event); }
            if (at == from + count) { event.type = ev_keyup; D_PostEvent(&event); }
            if (!*s) break;
        }
    seen = pictures + 1;
}

/* ---- i_video.h */

void I_InitGraphics(void)
{
    static char names[4][8] = { "DEMO1", "DEMO2", "DEMO3", "DEMO4" };
    int k;
    byte *demo;
    /* The demos of version 1.9 have the form of these, whose number is another. */
    for (k = 0; k < 4; k++)
        if (W_CheckNumForName(names[k]) >= 0)
        {
            demo = W_CacheLumpName(names[k], PU_STATIC);
            if (demo[0] == 109) demo[0] = VERSION;
        }
    /* S_StartSoundAtVolume only asks whether there are samples. */
    for (k = 1; k < NUMSFX; k++) S_sfx[k].data = (void *) S_sfx;
    /* The programs of the time had eight times the number of the menu here. With MENU_VOLUME in the environment it is as in
       the release, and the menu shows it right. */
    if (!getenv("MENU_VOLUME")) S_SetSfxVolume(snd_SfxVolume * 8);
}
void I_ShutdownGraphics(void) {}
void I_SetPalette(byte *palette)
{
    int i;
    for (i = 0; i < 768; i++) shown[i] = gammatable[usegamma][palette[i]];
    look = digest(shown, 768);
}
void I_UpdateNoBlit(void) {}
void I_WaitVBL(int count) {}
void I_ReadScreen(byte *to) { memcpy(to, screens[0], SCREENWIDTH * SCREENHEIGHT); }
void I_BeginRead(void) {}
void I_EndRead(void) {}
void I_FinishUpdate(void)
{
    char want[32], name[32], *at;
    FILE *file;
    pictures++;
    has_shown = 1;
    printf("%d %08x %08x %d %d\n", pictures, digest(screens[0], SCREENWIDTH * SCREENHEIGHT), look, gamestate, gametic);
    sprintf(want, "shot:%d", pictures);
    at = strstr(script, want);
    if (at && (at[strlen(want)] == ' ' || !at[strlen(want)]))
    {
        sprintf(name, "shot%d.raw", pictures);
        file = fopen(name, "wb");
        fwrite(screens[0], 1, SCREENWIDTH * SCREENHEIGHT, file);
        fwrite(shown, 1, 768, file);
        fclose(file);
    }
    if (pictures >= most)
    {
        fflush(stdout);
        exit(0);
    }
}

/* ---- i_sound.h */

void I_InitSound(void) {}
void I_UpdateSound(void) {}
void I_SubmitSound(void) {}
void I_ShutdownSound(void) {}
void I_SetChannels(void) {}
int I_GetSfxLumpNum(sfxinfo_t *sfx) { return 0; }
int I_StartSound(int id, int vol, int sep, int pitch, int priority) { return 0; }
void I_StopSound(int handle) {}
int I_SoundIsPlaying(int handle) { return 1; }
void I_UpdateSoundParams(int handle, int vol, int sep, int pitch) {}
void I_InitMusic(void) {}
void I_ShutdownMusic(void) {}
void I_SetMusicVolume(int volume) {}
void I_PauseSong(int handle) {}
void I_ResumeSong(int handle) {}
int I_RegisterSong(void *data) { return 0; }
void I_PlaySong(int handle, int looping) {}
void I_StopSong(int handle) {}
void I_UnRegisterSong(int handle) {}

/* ---- i_net.h */

void I_InitNetwork(void)
{
    doomcom = (doomcom_t *) malloc(sizeof(*doomcom));
    memset(doomcom, 0, sizeof(*doomcom));
    doomcom->id = DOOMCOM_ID;
    doomcom->ticdup = 1;
    doomcom->numplayers = doomcom->numnodes = 1;
}
void I_NetCmd(void) {}

int main(int argc, char **argv)
{
    most = atoi(argv[1]);
    script = argv[2];
    argv[2] = argv[0];
    myargc = argc - 2;
    myargv = argv + 2;
    D_DoomMain();
    return 0;
}
