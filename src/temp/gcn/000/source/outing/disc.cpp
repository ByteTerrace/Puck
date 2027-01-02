/* The copy of the game for the original: files by name, unpacked, and with the numbers of its models and movements turned
 * the way round that this processor reads them. It takes a plain .iso and a .ciso. */
#include "types.h"
#include "string.h"
#include "JSystem/JKernel/JKRArchive.h"
#include "JSystem/JKernel/JKRDvdRipper.h"

void say(const char* text);
void say_number(u32 n);
void leave(int code);
int open_file(const char* path);
void read_at(int file, u32 at, void* to, u32 size);
int stricmp(const char*, const char*);

static int disc;
static u8 blocks[0x8000];        // The head of a .ciso, which says which blocks it holds.
static bool is_packed;
static u32 block_size;
static u8* table;                // The list of files.
static u32 file_count;

static u32 big(const u8* p) { return (u32)p[0] << 24 | p[1] << 16 | p[2] << 8 | p[3]; }
static u32 big_half(const u8* p) { return p[0] << 8 | p[1]; }
static void read_disc(u32 at, u8* to, u32 size)
{
	if (!is_packed) { read_at(disc, at, to, size); return; }
	while (size) {
		u32 b = at / block_size, off = at % block_size, n = block_size - off;
		if (n > size) n = size;
		u32 k = 0;
		for (u32 i = 0; i < b; i++) k += blocks[8 + i];
		if (blocks[8 + b]) read_at(disc, 0x8000 + k * block_size + off, to, n);
		else memset(to, 0, n);
		at += n; to += n; size -= n;
	}
}
void open_disc(const char* path)
{
	disc = open_file(path);
	if (disc < 0) { say("no copy here\n"); leave(2); }
	read_at(disc, 0, blocks, sizeof blocks);
	is_packed = blocks[0] == 'C' && blocks[1] == 'I' && blocks[2] == 'S' && blocks[3] == 'O';
	block_size = blocks[4] | blocks[5] << 8 | blocks[6] << 16 | (u32)blocks[7] << 24;
	u8 head[16];
	read_disc(0x424, head, 8);
	u32 size = big(head + 4);
	table = new u8[size + 32];
	read_disc(big(head), table, size);
	file_count = big(table + 8);
}
/* The number of a file, or -1. */
static int number_of_file(const char* path)
{
	// A name that begins anew after two strokes begins at the top of the disc again.
	for (const char* p = path; *p; p++) if (p[0] == '/' && p[1] == '/') path = p + 1;
	u32 at = 0, end = file_count;
	const u8* names = table + file_count * 12;
	while (*path == '/') path++;
	for (;;) {
		char part[256];
		int n = 0;
		while (*path && *path != '/') part[n++] = *path++;
		part[n] = 0;
		u32 i = at + 1;
		for (; i < end; i = table[i * 12] ? big(table + i * 12 + 8) : i + 1)
			if (!stricmp(part, (const char*)names + (big(table + i * 12) & 0xFFFFFF))) break;
		if (i >= end) return -1;
		while (*path == '/') path++;
		if (!*path) return table[i * 12] ? -1 : (int)i;
		if (!table[i * 12]) return -1;
		at = i; end = big(table + i * 12 + 8);
	}
}
/* A file unpacked, with 0 behind it. */
static u8* read_file(int i, u32& size)
{
	u32 n = big(table + i * 12 + 8);
	u8* b = new u8[n + 64];
	read_disc(big(table + i * 12 + 4), b, n);
	size = n;
	if (n < 16 || b[0] != 'Y' || b[1] != 'a' || b[2] != 'z' || b[3] != '0') return b;
	size   = big(b + 4);
	u8* to = new u8[size + 64];
	u32 at = 16, out = 0;
	while (out < size) {
		u32 bits = b[at++];
		for (int k = 7; k >= 0 && out < size; k--) {
			if (bits >> k & 1) { to[out++] = b[at++]; continue; }
			u32 w = big_half(b + at); at += 2;
			u32 count = w >> 12 ? (w >> 12) + 2 : b[at++] + 18;
			for (u32 from = out - (w & 0xFFF) - 1; count && out < size; count--) to[out++] = to[from++];
		}
	}
	return to;
}
bool shows_files;
static void note(const char* what, const char* path, bool is_there)
{
	if (!shows_files) return;
	say(what); say(is_there ? " " : " missing "); say(path); say("\n");
}

// ---- Models and movements

static void turn4(u8* p, u32 n) { for (; n; n--, p += 4) { u8 a = p[0], b = p[1]; p[0] = p[3]; p[1] = p[2]; p[2] = b; p[3] = a; } }
static void turn2(u8* p, u32 n) { for (; n; n--, p += 2) { u8 a = p[0]; p[0] = p[1]; p[1] = a; } }
static u32 at4(const u8* p) { return *(const u32*)p; }
static u32 at2(const u8* p) { return *(const u16*)p; }
static void turn_names(u8* p) { turn2(p, 2); turn2(p + 4, 2 * at2(p)); }
/* Where the list ends that begins at the offset that stands at [which] of [count] offsets from [first] on. */
static u32 end_of(const u8* b, u32 first, u32 count, u32 which)
{
	u32 from = at4(b + first + 4 * which), end = at4(b + 4);
	for (u32 i = 0; i < count; i++) { u32 x = at4(b + first + 4 * i); if (x > from && x < end) end = x; }
	return end;
}
static void turn_list2(u8* b, u32 first, u32 count, u32 which)
{
	u32 from = at4(b + first + 4 * which);
	if (from) turn2(b + from, (end_of(b, first, count, which) - from) / 2);
}
static void turn_list4(u8* b, u32 first, u32 count, u32 which)
{
	u32 from = at4(b + first + 4 * which);
	if (from) turn4(b + from, (end_of(b, first, count, which) - from) / 4);
}
static void turn_pictures(u8* p, u32 n) { for (; n; n--, p += 32) { turn2(p + 2, 2); turn2(p + 0xA, 1); turn4(p + 0xC, 1); turn2(p + 0x1A, 1); turn4(p + 0x1C, 1); } }
static void turn_block(u8* b)
{
	u32 name = at4(b);
	#define NAME(a, c, d, e) ((u32)(a) << 24 | (c) << 16 | (d) << 8 | (e))
	u32 n = 0;
	if (name != NAME('V', 'T', 'X', '1') && name != NAME('A', 'N', 'F', '1') && name != NAME('A', 'N', 'K', '1') && name != NAME('T', 'T', 'K', '1') && name != NAME('T', 'R', 'K', '1') && name != NAME('P', 'A', 'K', '1')) { turn2(b + 8, 1); n = at2(b + 8); }
	switch (name) {
	case NAME('I', 'N', 'F', '1'):
		turn4(b + 0xC, 3);
		turn2(b + at4(b + 0x14), (at4(b + 4) - at4(b + 0x14)) / 2);
		break;
	case NAME('V', 'T', 'X', '1'): {
		turn4(b + 8, 14);
		u8* f = b + at4(b + 8);
		for (;; f += 16) { turn4(f, 3); if (at4(f) == 255) break; }
		break;
	}
	case NAME('E', 'V', 'P', '1'):
		turn4(b + 0xC, 4);
		if (!n) break;
		turn_list2(b, 0xC, 4, 1); turn_list4(b, 0xC, 4, 2); turn_list4(b, 0xC, 4, 3);
		break;
	case NAME('D', 'R', 'W', '1'):
		turn4(b + 0xC, 2);
		turn_list2(b, 0xC, 2, 1);
		break;
	case NAME('J', 'N', 'T', '1'): {
		turn4(b + 0xC, 3);
		u8* j = b + at4(b + 0xC);
		for (u32 i = 0; i < n; i++, j += 64) { turn2(j, 1); turn4(j + 4, 3); turn2(j + 0x10, 3); turn4(j + 0x18, 10); }
		turn2(b + at4(b + 0x10), n);
		if (at4(b + 0x14)) turn_names(b + at4(b + 0x14));
		break;
	}
	case NAME('S', 'H', 'P', '1'): {
		turn4(b + 0xC, 8);
		u8* s = b + at4(b + 0xC);
		for (u32 i = 0; i < n; i++, s += 40) { turn2(s + 2, 4); turn4(s + 0xC, 7); }
		turn2(b + at4(b + 0x10), n);
		if (at4(b + 0x14)) turn_names(b + at4(b + 0x14));
		turn_list4(b, 0xC, 8, 3); turn_list2(b, 0xC, 8, 4); turn_list4(b, 0xC, 8, 7);
		u32 m = at4(b + 0x24), end = end_of(b, 0xC, 8, 6);
		for (; m + 8 <= end; m += 8) { turn2(b + m, 2); turn4(b + m + 4, 1); }
		break;
	}
	case NAME('M', 'A', 'T', '3'): {
		turn4(b + 0xC, 30);
		turn2(b + at4(b + 0x10), n);
		u32 most = 0;
		for (u32 i = 0; i < n; i++) { u32 r = at2(b + at4(b + 0x10) + 2 * i); if (r >= most) most = r + 1; }
		u8* d = b + at4(b + 0xC);
		for (u32 i = 0; i < most; i++, d += 0x14C) { turn2(d + 8, 74); turn2(d + 0xBC, 72); }
		turn_list4(b, 0xC, 30, 4); turn_list2(b, 0xC, 30, 15); turn_list2(b, 0xC, 30, 17);
		for (u32 k = 13; k < 15; k++) {
			u32 m = at4(b + 0xC + 4 * k), end = end_of(b, 0xC, 30, k);
			for (; m && m + 100 <= end; m += 100) { turn2(b + m + 2, 1); turn4(b + m + 4, 5); turn2(b + m + 24, 2); turn4(b + m + 28, 18); }
		}
		u32 m = at4(b + 0xC + 4 * 23), end = end_of(b, 0xC, 30, 23);
		for (; m && m + 44 <= end; m += 44) { turn2(b + m + 2, 1); turn4(b + m + 4, 4); turn2(b + m + 24, 10); }
		m = at4(b + 0xC + 4 * 3); end = end_of(b, 0xC, 30, 3);
		for (; m && m + 0x138 <= end; m += 0x138) for (u32 i = 0; i < 3; i++) turn4(b + m + 0x14 + 28 * i, 6);
		m = at4(b + 0xC + 4 * 29); end = end_of(b, 0xC, 30, 29);
		for (; m && m + 16 <= end; m += 16) turn4(b + m + 4, 3);
		if (at4(b + 0x14)) turn_names(b + at4(b + 0x14));
		break;
	}
	case NAME('T', 'E', 'X', '1'):
		turn4(b + 0xC, 2);
		turn_pictures(b + at4(b + 0xC), n);
		if (at4(b + 0x10)) turn_names(b + at4(b + 0x10));
		break;
	case NAME('T', 'R', 'K', '1'):
		turn2(b + 0xA, 11); turn4(b + 0x20, 14);
		for (u32 k = 0; k < 2; k++) for (u32 i = 0; i < at2(b + 0xC + 2 * k); i++) turn2(b + at4(b + 0x20 + 4 * k) + 28 * i, 12);
		for (u32 k = 0; k < 2; k++) { turn2(b + at4(b + 0x28 + 4 * k), at2(b + 0xC + 2 * k)); turn_names(b + at4(b + 0x30 + 4 * k)); }
		for (u32 k = 6; k < 14; k++) turn_list2(b, 0x20, 14, k);
		break;
	case NAME('P', 'A', 'K', '1'):
		turn2(b + 0xC, 6); turn4(b + 0x18, 7);
		turn2(b + at4(b + 0x18), 12 * at2(b + 0xE)); turn2(b + at4(b + 0x1C), at2(b + 0xE)); turn_names(b + at4(b + 0x20));
		for (u32 k = 3; k < 7; k++) turn_list2(b, 0x18, 7, k);
		break;
	case NAME('T', 'T', 'K', '1'):
		turn2(b + 0xA, 5); turn4(b + 0x14, 8);
		turn2(b + at4(b + 0x14), 9 * at2(b + 0xC)); turn2(b + at4(b + 0x18), at2(b + 0xC) / 3);
		if (at4(b + 0x1C)) turn_names(b + at4(b + 0x1C));
		turn4(b + at4(b + 0x24), at2(b + 0xC)); turn_list4(b, 0x14, 8, 5); turn_list2(b, 0x14, 8, 6); turn_list4(b, 0x14, 8, 7);
		break;
	case NAME('A', 'N', 'F', '1'):
		turn2(b + 0xA, 3); turn2(b + 0x10, 2); turn4(b + 0x14, 4);
		turn2(b + at4(b + 0x14), 18 * at2(b + 0xC));
		turn_list4(b, 0x14, 4, 1); turn_list2(b, 0x14, 4, 2); turn_list4(b, 0x14, 4, 3);
		break;
	case NAME('A', 'N', 'K', '1'):
		turn2(b + 0xA, 5); turn4(b + 0x14, 4);
		turn2(b + at4(b + 0x14), 27 * at2(b + 0xC));
		turn_list4(b, 0x14, 4, 1); turn_list2(b, 0x14, 4, 2); turn_list4(b, 0x14, 4, 3);
		break;
	}
}
/* What a file of the original's model library is for this processor, and anything else as it stands. */
static u8* ready(const u8* from, u32 size)
{
	u8* b = new u8[size + 64];
	memcpy(b, from, size);
	if (size > 32 && b[0] == 'J' && b[1] == '3' && b[2] == 'D') {
		turn4(b, 2); turn4(b + 0xC, 1);
		u8* at = b + 32;
		for (u32 i = 0; i < at4(b + 0xC); i++) { turn4(at, 2); u32 step = at4(at + 4); turn_block(at); at += step; }
	}
	return b;
}

// ---- The original's ways to ask for a file

extern "C" s32 DVDConvertPathToEntrynum(char* path) { return number_of_file(path); }
void* JKRDvdRipper::loadToMainRAM(const char* path, u8*, JKRExpandSwitch, u32, JKRHeap*, EAllocDirection, u32, int*, u32* size)
{
	int i = number_of_file(path);
	note("file", path, i >= 0);
	if (i < 0) return nullptr;
	u32 n;
	u8* b = read_file(i, n);
	if (size) *size = n;
	return ready(b, n);
}
void* JKRDvdRipper::loadToMainRAM(s32 i, u8*, JKRExpandSwitch, u32, JKRHeap*, EAllocDirection, u32, int*, u32* size)
{
	u32 n;
	u8* b = read_file(i, n);
	if (size) *size = n;
	return ready(b, n);
}

struct Folder : JKRArchive {
	u8* whole;
	const char* name;
	u8** made;
	Folder* next;
	static Folder* all;
	Folder(u8* b, const char* n) : whole(b), name(strcpy(new char[strlen(n) + 1], n)), next(all) { all = this; made = (u8**)new u8[4 * big(b + 0x20 + 8) + 4]; }
	const u8* info() const { return whole + big(whole + 8); }
	const u8* nodes() const { return info() + big(info() + 4); }
	const u8* entries() const { return info() + big(info() + 12); }
	const char* names() const { return (const char*)info() + big(info() + 20); }
	void* give(u32 i)
	{
		const u8* e = entries() + 20 * i;
		if (!made[i]) made[i] = ready(whole + big(whole + 8) + big(whole + 12) + big(e + 8), big(e + 12));
		return made[i];
	}
	virtual void* getResource(const char* path)
	{
		u32 node = 0;
		const char* all = path;
		while (*path == '/') path++;
		for (;;) {
			char part[256];
			int n = 0;
			while (*path && *path != '/') part[n++] = *path++;
			part[n] = 0;
			bool is_last = !*path;
			while (*path == '/') path++;
			const u8* d = nodes() + 16 * node;
			u32 first = big(d + 12), count = big_half(d + 10), i = 0;
			for (; i < count; i++) {
				const u8* e = entries() + 20 * (first + i);
				if (stricmp(part, names() + (big(e + 4) & 0xFFFFFF))) continue;
				if ((e[4] & 2) == 0) { if (is_last) return give(first + i); continue; }
				if (is_last) continue;
				node = big(e + 8);
				break;
			}
			if (i == count) { note("part", all, false); return nullptr; }
		}
	}
	virtual void* getResource(u32, const char* part)
	{
		for (u32 i = 0; i < big(info() + 8); i++) {
			const u8* e = entries() + 20 * i;
			if (!(e[4] & 2) && !stricmp(part, names() + (big(e + 4) & 0xFFFFFF))) return give(i);
		}
		note("part", part, false);
		return nullptr;
	}
	virtual bool becomeCurrent(const char*) { return true; }
	virtual size_t readResource(void*, u32, const char*) { return 0; }
	virtual size_t readResource(void*, u32, u32, const char*) { return 0; }
	virtual void removeResourceAll() { }
	virtual bool removeResource(void*) { return true; }
	virtual bool detachResource(void*) { return true; }
	virtual s32 getResSize(const void*) const { return 0; }
	virtual u32 countFile(const char*) const { return 0; }
	virtual JKRFileFinder* getFirstFile(const char*) const { return nullptr; }
	virtual u32 getExpandedResSize(const void*) const { return 0; }
	virtual void* fetchResource(SDIFileEntry*, u32*) { return nullptr; }
	virtual void* fetchResource(void*, u32, SDIFileEntry*, u32*) { return nullptr; }
	virtual void setExpandSize(SDIFileEntry*, u32) { }
	virtual u32 getExpandSize(SDIFileEntry*) const { return 0; }
	virtual void unmount() { }
	virtual ~Folder() { }
};
Folder* Folder::all;
JKRArchive::JKRArchive() { }
JKRFileLoader::JKRFileLoader() : mFileLoaderLink(this) { }
JKRDisposer::JKRDisposer() : mLink(this) { }
JKRArchive* JKRArchive::mount(const char* path, EMountMode, JKRHeap*, EMountDirection)
{
	int i = number_of_file(path);
	for (Folder* f = Folder::all; f; f = f->next) if (!stricmp(f->name, path)) return f;
	note("folder", path, i >= 0);
	if (i < 0) return nullptr;
	u32 n;
	u8* b = read_file(i, n);
	if (b[0] != 'R' || b[1] != 'A' || b[2] != 'R' || b[3] != 'C') { say("no folder: "); say(path); say("\n"); leave(2); }
	return new Folder(b, path);
}
JKRArchive* JKRArchive::mount(void* b, JKRHeap*, EMountDirection) { return new Folder((u8*)b, "memory"); }
void* JKRFileLoader::getGlbResource(const char* name, JKRFileLoader* in) 
{
	if (in) return in->getResource(0, name);
	bool shown  = shows_files;
	shows_files = false;
	void* b     = nullptr;
	for (Folder* f = Folder::all; f && !b; f = f->next) b = f->getResource(0, name);
	shows_files = shown;
	note("part of any folder", name, b);
	return b;
}
