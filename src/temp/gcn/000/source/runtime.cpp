/* The little that the original's code needs of a system: memory, a few calls of the C library, and the processor's own
 * instructions as the console has them. Nothing is ever given back, as the console's heaps for a level do it. */
#include "types.h"

static int system_call(int number, int a, int b, int c)
{
	int r;
	__asm__ volatile("int $0x80" : "=a"(r) : "a"(number), "b"(a), "c"(b), "d"(c) : "memory");
	return r;
}
static char written[65536];
static u32 used;
void flush_text() { system_call(4, 1, (int)written, used); used = 0; }
void leave(int code) { flush_text(); system_call(1, code, 0, 0); for (;;) { } }
void say(const char* text) { for (; *text; text++) { if (used == sizeof written) flush_text(); written[used++] = *text; } }
void say_hexadecimal(u32 w) { char t[9]; for (int i = 0; i < 8; i++) t[i] = "0123456789abcdef"[(w >> (28 - 4 * i)) & 15]; t[8] = 0; say(t); }
void say_number(u32 n) { char t[12]; int i = 11; t[i] = 0; do { t[--i] = '0' + n % 10; } while (n /= 10); say(t + i); }

/* When the original goes astray: what was said so far, and the places in its code that it came through, as `nm -C` of the
 * same program names them. Nothing of the copy is in that. */
int where_astray = -1;    // the tick
static u32 top_of_stack;
extern "C" char __executable_start[], etext[];
static void say_code(u32 w) { if (w >= (u32)__executable_start && w < (u32)etext) { say(" "); say_hexadecimal(w); } }
static void astray(int signal, void*, u32* about)
{
	u32 code = about[19], *stack = (u32*)about[12];
	static bool again;
	if (again) system_call(1, 4, 0, 0);
	again = true;
	say("\nastray "); say_number(signal); say(" in tick "); if (where_astray < 0) say("none"); else say_number(where_astray);
	say(" at"); say_code(code); say(code < 4096 ? " nowhere" : ""); say(" through");
	u32 begin = (u32)stack;
	for (int i = 0; i < 400 && begin + 4 * i < top_of_stack; i++) say_code(stack[i]);
	say("\n");
	leave(4);
}
__asm__(".globl astray_back\nastray_back:\n mov $173, %eax\n int $0x80\n");
extern "C" void astray_back();
static void mind_going_astray()
{
	static char other[65536];
	u32 at[3] = { (u32)other, 0, sizeof other };
	system_call(186, (int)at, 0, 0);
	static const int signals[] = { 4, 5, 7, 8, 11 };
	for (int s : signals) {
		u32 how[5] = { (u32)astray, 0x0C000004, (u32)astray_back, 0, 0 };
		register int size __asm__("esi") = 8;
		int r;
		__asm__ volatile("int $0x80" : "=a"(r) : "a"(174), "b"(s), "c"(how), "d"(0), "r"(size) : "memory");
	}
}

static char memory[1024 << 20] __attribute__((aligned(64)));
static u32 taken;
static void* take(u32 size)
{
	char* p = memory + taken;
	taken += (size + 31) & ~31u;
	if (taken > sizeof memory) { say("out of memory\n"); leave(3); }
	return p;
}
/* What is taken anew holds 0, so whatever the original leaves unset is the same in each run. */
void give_back_to(u32 mark) { for (u32 i = mark; i < taken; i++) memory[i] = 0; taken = mark; }
void give_all_back() { give_back_to(0); }
u32 taken_so_far() { return taken; }

/* A file whole, or 0. It stands outside of the memory that is given back. */
static char loaded[64 << 20];
char* load_file(const char* path, u32& size)
{
	int f = system_call(5, (int)path, 0, 0);
	if (f < 0) return 0;
	for (size = 0; size < sizeof loaded;) {
		int n = system_call(3, f, (int)(loaded + size), sizeof loaded - size);
		if (n <= 0) break;
		size += n;
	}
	system_call(6, f, 0, 0);
	return loaded;
}

void* operator new(size_t size) { return take(size); }
void* operator new[](size_t size) { return take(size); }
void operator delete(void*) noexcept { }
void operator delete[](void*) noexcept { }
void operator delete(void*, size_t) noexcept { }
void operator delete[](void*, size_t) noexcept { }

extern "C" {
void __cxa_pure_virtual() { say("a function that isn't there\n"); leave(3); }
int __cxa_atexit(void (*)(void*), void*, void*) { return 0; }
void* __dso_handle;
void* memcpy(void* to, const void* from, size_t n) { char* t = (char*)to; const char* f = (const char*)from; while (n--) *t++ = *f++; return to; }
void* memset(void* to, int c, size_t n) { char* t = (char*)to; while (n--) *t++ = c; return to; }
char* strcpy(char* to, const char* from) { char* t = to; while ((*t++ = *from++)) { } return to; }
size_t strlen(const char* s) { size_t n = 0; while (s[n]) n++; return n; }
int strcmp(const char* a, const char* b) { while (*a && *a == *b) { a++; b++; } return (u8)*a - (u8)*b; }
int strncmp(const char* a, const char* b, size_t n) { for (; n; n--, a++, b++) { if (*a != *b) return (u8)*a - (u8)*b; if (!*a) break; } return 0; }

int stricmp(const char* a, const char* b)
{
	for (;; a++, b++) {
		int x = (u8)*a, y = (u8)*b;
		if (x >= 'A' && x <= 'Z') x += 32;
		if (y >= 'A' && y <= 'Z') y += 32;
		if (x != y || !x) return x - y;
	}
}
/* Only "%d" and "%f" are asked for. A number of up to 15 digits comes out as the nearest one. */
int sscanf(const char* text, const char* how, ...)
{
	__builtin_va_list all;
	__builtin_va_start(all, how);
	void* to = __builtin_va_arg(all, void*);
	__builtin_va_end(all);
	bool minus = *text == '-';
	if (*text == '-' || *text == '+') text++;
	if (how[1] == 'd') {
		if (*text < '0' || *text > '9') return 0;
		u32 n = 0;
		while (*text >= '0' && *text <= '9') n = n * 10 + (*text++ - '0');
		*(int*)to = minus ? -(int)n : (int)n;
		return 1;
	}
	f64 digits = 0, scale = 1;
	int count  = 0;
	bool behind = false;
	for (;; text++) {
		if (*text == '.' && !behind) { behind = true; continue; }
		if (*text < '0' || *text > '9') break;
		count++;
		digits = digits * 10 + (*text - '0');
		if (behind) scale *= 10;
	}
	if (!count) return 0;
	f64 x      = digits / scale;
	*(f32*)to = (f32)(minus ? -x : x);
	return 1;
}

/* The console does these with two numbers at a time: the third column and the first together, the fourth and the second
 * together, and then the sum of the two. */
void PSMTXMultVec(const f32 (*m)[4], const f32* in, f32* out)
{
	f32 x = in[0], y = in[1], z = in[2];
	for (int i = 0; i < 3; i++) out[i] = __builtin_fmaf(m[i][2], z, m[i][0] * x) + __builtin_fmaf(m[i][3], 1.0f, m[i][1] * y);
}
void PSMTXIdentity(f32 (*m)[4]) { for (int i = 0; i < 3; i++) for (int k = 0; k < 4; k++) m[i][k] = i == k; }

int __float_nan[] = { 0x7FC00000 };
int __float_huge[] = { 0x7F800000 };
int __double_huge[] = { 0, 0x7FF00000 };
f64 __fabs(f64 x) { return __builtin_fabs(x); }
f32 __fabsf(f32 x) { return __builtin_fabsf(x); }
f64 __ieee754_sqrt(f64 x) { return __builtin_sqrt(x); }
f64 sqrt(f64 x) { return __builtin_sqrt(x); }

/* The guess of one over a square root that stands in the console's chip as a table. Its numbers are those that the
 * makers of the Dolphin emulator measured on a console. */
static const u32 begins[32] = { 0x1A7E800, 0x17CB800, 0x1552800, 0x130C000, 0x10F2000, 0x0EFF000, 0x0D2E000, 0x0B7C000,
	                            0x09E5000, 0x0867000, 0x06FF000, 0x05AB800, 0x046A000, 0x0339800, 0x0218800, 0x0105800,
	                            0x3FFA000, 0x3C29000, 0x38AA000, 0x3572000, 0x3279000, 0x2FB7000, 0x2D26000, 0x2AC0000,
	                            0x2881000, 0x2665000, 0x2468000, 0x2287000, 0x20C1000, 0x1F12000, 0x1D79000, 0x1BF4000 };
static const u32 falls[32] = { 0x568, 0x4F3, 0x48D, 0x435, 0x3E7, 0x3A2, 0x365, 0x32E, 0x2FC, 0x2D0, 0x2A8,
	                           0x283, 0x261, 0x243, 0x226, 0x20B, 0x7A4, 0x700, 0x670, 0x5F2, 0x584, 0x524,
	                           0x4CC, 0x47E, 0x43A, 0x3FA, 0x3C2, 0x38E, 0x35E, 0x332, 0x30A, 0x2E6 };
f64 __frsqrte(f64 x)
{
	u64 b;
	memcpy(&b, &x, 8);
	int e  = (int)(b >> 52) & 2047;
	u64 m  = b & 0xFFFFFFFFFFFFFull;
	bool n = b >> 63;
	if (e == 0 && m == 0) b = n ? 0xFFF0000000000000ull : 0x7FF0000000000000ull;
	else if (e == 2047 && m) return x;
	else if (n) b = 0x7FF8000000000000ull;
	else if (e == 2047) b = 0;
	else {
		if (e == 0) { for (e = 1; !(m >> 52); e--) m <<= 1; m &= 0xFFFFFFFFFFFFFull; }
		u32 i = (u32)(m >> 37) | ((u32)(e & 1) << 15);
		/* Half of how far the power is from -1, taken from 0, and what lies behind the point of that is cut off. */
		int left = 2 * 0x3FF - (e - 0x3FE);
		b = ((u64)(left >> 1) << 52) | ((u64)(begins[i >> 11] - falls[i >> 11] * (i & 2047)) << 26);
	}
	memcpy(&x, &b, 8);
	return x;
}
}

extern void (*__init_array_start[])() __attribute__((visibility("hidden")));
extern void (*__init_array_end[])() __attribute__((visibility("hidden")));
int ask(int argc, char** argv);
extern "C" void begin_program(int* stack)
{
	/* As the console is set: what falls below the least normal number is 0. */
	u32 how = 0x9F80;
	__asm__ volatile("ldmxcsr %0" : : "m"(how));
	top_of_stack = (u32)stack;
	mind_going_astray();
#ifdef BEFORE_ALL
	BEFORE_ALL
#endif
	for (void (**f)() = __init_array_start; f != __init_array_end; f++) (*f)();
	leave(ask(stack[0], (char**)(stack + 1)));
}
__asm__(".globl _start\n_start:\n mov %esp, %eax\n and $-32, %esp\n sub $28, %esp\n push %eax\n call begin_program\n");

/* What the original has as machine code for two numbers at a time, in the order in which that takes its sums. Nothing is
 * written before all is read. */
typedef f32 (*Rows)[4];
typedef const f32 (*ConstRows)[4];
extern "C" void PSVECCrossProduct(const f32* a, const f32* b, f32* to)
{
	f32 x = b[1] * a[2], y = b[0] * a[2], z = b[1] * a[0];
	f32 r[3] = { __builtin_fmaf(a[1], b[2], -x), -__builtin_fmaf(a[0], b[2], -y), -__builtin_fmaf(a[1], b[0], -z) };
	memcpy(to, r, 12);
}
extern "C" void PSMTXCopy(ConstRows a, Rows to) { memcpy(to, a, 48); }
extern "C" void PSMTXConcat(ConstRows a, ConstRows b, Rows to)
{
	f32 m[3][4];
	for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) {
		f32 x = __builtin_fmaf(a[i][2], b[2][j], __builtin_fmaf(a[i][1], b[1][j], a[i][0] * b[0][j]));
		m[i][j] = j < 2 ? x : __builtin_fmaf(j == 3 ? 1.0f : 0.0f, a[i][3], x);
	}
	memcpy(to, m, 48);
}
void J3DMtxProjConcat(Rows a, Rows b, Rows to)
{
	f32 m[3][4];
	for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) {
		f32 x = a[i][0] * b[0][j];
		for (int k = 1; k < 4; k++) x = __builtin_fmaf(a[i][k], b[k][j], x);
		m[i][j] = x;
	}
	memcpy(to, m, 48);
}
void JMAMTXApplyScale(ConstRows a, Rows to, f32 x, f32 y, f32 z)
{
	for (int i = 0; i < 3; i++) { to[i][0] = a[i][0] * x; to[i][1] = a[i][1] * y; to[i][2] = a[i][2] * z; to[i][3] = a[i][3]; }
}
