/* pairs.h, for a program whose other files see the console library by its own names. */
#include "types.h"
#include "math.h"
#include "string.h"
#include "pairs.h"
/* `__StringRead` of the original's scanf.c, which reads a text letter by letter for strtol. */
struct Letters { char* next; int is_over; };
extern "C" int __StringRead(void* p, int c, int what)
{
	Letters& l = *(Letters*)p;
	if (what == 0) { char r = *l.next; if (!r) { l.is_over = 1; return -1; } l.next++; return (u8)r; }
	if (what == 1) { if (!l.is_over) l.next--; else l.is_over = 0; return c; }
	return l.is_over;
}
extern "C" void* memmove(void* to, const void* from, size_t n)
{
	char* t = (char*)to; const char* f = (const char*)from;
	if (t < f) while (n--) *t++ = *f++; else while (n--) t[n] = f[n];
	return to;
}
