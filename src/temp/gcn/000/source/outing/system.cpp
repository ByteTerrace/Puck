/* `../runtime.cpp`, and what else the whole original asks of a system. */
void make_things();
#define BEFORE_ALL make_things();
#include "../runtime.cpp"

int open_file(const char* path) { return system_call(5, (int)path, 0, 0); }
void read_at(int file, u32 at, void* to, u32 size)
{
	system_call(19, file, at, 0);
	char* t = (char*)to;
	while (size) { int n = system_call(3, file, (int)t, size); if (n <= 0) break; t += n; size -= n; }
}

/* The things of stubs.py: each word of one is the address of its first. */
extern "C" const u32 all_things[];
void make_things()
{
	for (const u32* t = all_things; *t; t++) {
		u32 at[6] = { *t & ~4095u, 65536, 7, 0x32, ~0u, 0 };
		int r = system_call(90, (int)at, 0, 0);
		if ((u32)r != at[0]) { say("no room for a thing\n"); leave(3); }
		for (u32 a = *t; a + 4 <= at[0] + 65536; a += 4) *(u32*)a = *t;
	}
}

extern "C" {
void* memmove(void* to, const void* from, size_t n)
{
	char* t = (char*)to; const char* f = (const char*)from;
	if (t < f) while (n--) *t++ = *f++; else while (n--) t[n] = f[n];
	return to;
}
int memcmp(const void* a, const void* b, size_t n) { const u8* x = (const u8*)a; const u8* y = (const u8*)b; for (; n; n--, x++, y++) if (*x != *y) return *x - *y; return 0; }
char* strcat(char* to, const char* from) { strcpy(to + strlen(to), from); return to; }
char* strncpy(char* to, const char* from, size_t n) { size_t i = 0; for (; i < n && from[i]; i++) to[i] = from[i]; for (; i < n; i++) to[i] = 0; return to; }
char* strchr(const char* s, int c) { for (;; s++) { if (*s == (char)c) return (char*)s; if (!*s) return 0; } }
char* strrchr(const char* s, int c) { const char* r = 0; for (;; s++) { if (*s == (char)c) r = s; if (!*s) return (char*)r; } }
char* strstr(const char* a, const char* b) { size_t n = strlen(b); for (; *a; a++) if (!strncmp(a, b, n)) return (char*)a; return n ? 0 : (char*)a; }
int tolower(int c) { return c >= 'A' && c <= 'Z' ? c + 32 : c; }
int toupper(int c) { return c >= 'a' && c <= 'z' ? c - 32 : c; }
int isdigit(int c) { return c >= '0' && c <= '9'; }
int atoi(const char* t) { int n = 0; bool minus = *t == '-'; if (minus) t++; while (*t >= '0' && *t <= '9') n = n * 10 + (*t++ - '0'); return minus ? -n : n; }
int abs(int x) { return x < 0 ? -x : x; }

int vsprintf(char* to, const char* how, __builtin_va_list all)
{
	char* t = to;
	for (; *how; how++) {
		if (*how != '%') { *t++ = *how; continue; }
		how++;
		bool zeros = *how == '0';
		u32 wide = 0;
		while (*how >= '0' && *how <= '9') wide = wide * 10 + (*how++ - '0');
		if (*how == '.') { how++; while (*how >= '0' && *how <= '9') how++; }
		while (*how == 'l' || *how == 'h') how++;
		char n[16];
		int i = 15;
		n[i]  = 0;
		switch (*how) {
		case 's': { const char* s = __builtin_va_arg(all, const char*); while (*s) *t++ = *s++; break; }
		case 'c': *t++ = (char)__builtin_va_arg(all, int); break;
		case 'f': __builtin_va_arg(all, f64); *t++ = '?'; break;
		case 'd': case 'i': case 'u': case 'x': case 'X': {
			int v   = __builtin_va_arg(all, int);
			u32 u   = (*how == 'd' || *how == 'i') && v < 0 ? -(u32)v : v;
			u32 by  = *how == 'x' || *how == 'X' ? 16 : 10;
			do { n[--i] = "0123456789abcdef"[u % by]; u /= by; } while (u);
			while (15 - i < (int)wide && i > 1) n[--i] = zeros ? '0' : ' ';
			if (u32(v) != u && (*how == 'd' || *how == 'i') && v < 0) n[--i] = '-';
			while (n[i]) *t++ = n[i++];
			break;
		}
		default: *t++ = *how;
		}
	}
	*t = 0;
	return t - to;
}
int sprintf(char* to, const char* how, ...)
{
	__builtin_va_list all;
	__builtin_va_start(all, how);
	int n = vsprintf(to, how, all);
	__builtin_va_end(all);
	return n;
}
}
extern "C" f64 __frsqrte(f64);
#include "../pairs.h"

// Memory with a boundary or a heap of the original's: all of it comes from one place.
struct JKRHeap;
void* operator new(size_t size, int) { return take(size); }
void* operator new[](size_t size, int) { return take(size); }
void* operator new(size_t size, JKRHeap*, int) { return take(size); }
void* operator new[](size_t size, JKRHeap*, int) { return take(size); }

// For a heap that the original gives back and fills again: what is taken next comes from there.
u32 take_from(u32 at) { u32 was = taken; taken = at; return was; }
void clear_memory(u32 at, u32 size) { for (u32 i = 0; i < size; i++) memory[at + i] = 0; }

void say_marks() { }
