#pragma once
/* What the mixer of the original is asked to do, in the order in which it is asked, and where each block of 192 samples
 * is put together in between. Written to the file that RS_SOUND names. */
#include <stdint.h>
#include <stdarg.h>
#include <string.h>
#include <stdio.h>
#include <stdlib.h>
#include <pthread.h>
__attribute__((weak)) FILE *sound_file;
__attribute__((weak)) int sound_inside;
unsigned sound_bits(float x) { unsigned n; memcpy(&n, &x, 4); return n; }
__attribute__((weak)) int sound_wanted = -1;
__attribute__((weak)) pthread_mutex_t sound_lock = PTHREAD_MUTEX_INITIALIZER;
void sound_note(uint32_t kind, int n, ...) {
    uint32_t w[24]; int i; va_list a; extern unsigned char g_FrontendActive;
    if ((g_FrontendActive && ((kind >= 40 && kind <= 43) || kind == 47 || (kind >= 80 && kind <= 84) || kind == 121 || kind == 122 || kind == 136)) || kind == 60 || kind == 65 || kind == 70 || kind == 71 || kind == 72 || kind == 123 || kind == 124 || kind == 126 || (kind >= 128 && kind <= 131) || kind == 134 || kind == 153 || kind == 154 || kind == 155 || kind == 157 || kind == 158 || kind == 159) {
        extern void things_sound(int, int, const uint32_t *);
        va_start(a, n); for (i = 0; i < n; i++) w[i] = va_arg(a, uint32_t); va_end(a); things_sound(kind, n, w);
    }
    if (sound_wanted == 0) return;
    pthread_mutex_lock(&sound_lock);
    if (sound_wanted < 0) { sound_wanted = getenv("RS_SOUND") != NULL; if (sound_wanted) sound_file = fopen(getenv("RS_SOUND"), "wb"); }
    if (sound_wanted && sound_file) {
        w[0] = kind << 16 | n;
        va_start(a, n); for (i = 0; i < n; i++) w[i + 1] = va_arg(a, uint32_t); va_end(a);
        fwrite(w, 4, n + 1, sound_file); fflush(sound_file);
    }
    pthread_mutex_unlock(&sound_lock);
}
/* One at a time: what the game says, the tick that unpacks it, and the mixer. */
__attribute__((weak)) pthread_mutex_t speech_lock = PTHREAD_RECURSIVE_MUTEX_INITIALIZER_NP;
void speech_hold(void) { if (sound_wanted) pthread_mutex_lock(&speech_lock); }
void speech_let(void) { if (sound_wanted) pthread_mutex_unlock(&speech_lock); }
uint32_t sound_sum(const void *p, uint32_t n) { const uint8_t *b = p; uint32_t s = 0x811C9DC5u; while (n--) s = (s ^ *b++) * 16777619u; return s; }
