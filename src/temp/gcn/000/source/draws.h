/* What the reference and the port ask the same questions with: numbers drawn from one word, and a digest of the
 * answers. draws.puck has the same, line for line. */
static u32 draw_state;
static u32 digest;
static bool shows;

void say(const char* text);
void say_hexadecimal(u32 w);
void say_number(u32 n);

static void begin_case(u32 group, u32 n) { draw_state = group * 0x9E3779B1u + n * 0x85EBCA77u; }
static u32 draw()
{
	u32 z = (draw_state += 0x9E3779B9u);
	z     = (z ^ (z >> 16)) * 0x21F0AAADu;
	z     = (z ^ (z >> 15)) * 0x735A2D97u;
	return z ^ (z >> 15);
}
/* A whole number from [least] to [most]. */
static int draw_from(int least, int most) { return least + (int)(draw() % (u32)(most - least + 1)); }

static void fold(u32 w)
{
	if (shows) { say_hexadecimal(w); say("\n"); }
	for (int i = 0; i < 4; i++) digest = (digest ^ ((w >> (i * 8)) & 255)) * 16777619u;
}
/* What the digest was after each part of a question, for all questions so far. */
static u32 stages[24];
static int stage_count;
static void stage() { if (stage_count < 24) { stages[stage_count] = (stages[stage_count] ^ digest) * 16777619; stage_count++; } }
static u32 bits_of(f32 x) { u32 b; memcpy(&b, &x, 4); return b; }
static f32 float_of(u32 b) { f32 x; memcpy(&x, &b, 4); return x; }
/* All that is no number is one. */
static void fold_float(f32 x) { fold(x != x ? 0x7FC00000u : bits_of(x)); }
/* The same, and -0 is 0: see README.md. */
static void fold_plain(f32 x) { fold(x != x ? 0x7FC00000u : x == 0.0f ? 0 : bits_of(x)); }

static const u32 special[16] = { 0x00000000, 0x80000000, 0x3F800000, 0xBF800000, 0x7F800000, 0xFF800000, 0x7FC00000, 0x00000001,
	                             0x807FFFFF, 0x00800000, 0x7F7FFFFF, 0x3F7FFFFF, 0x3F800001, 0x4B000000, 0xCF000000, 0x4EFFFFFF };
/* Any number: a special one, any bits, or one near [beside], where sums cancel and ties are made. */
static u32 draw_any(u32 beside)
{
	u32 r = draw();
	u32 b = draw();
	switch (r & 7) {
	case 0: return special[b & 15];
	case 1: return beside ^ (b & 0x80000007u);
	case 2: return beside + (b & 0x07FFFFFFu) - 0x04000000u;
	case 3: return b & 0xFFFF0000u;
	case 4: return (beside & 0x7F800000u) | (b & 0x807FFFFFu);
	default: return b;
	}
}
/* A number from -most to most in 2^20 steps, where [most] is a power of two. */
static f32 draw_within(f32 most) { return (f32)((int)draw() >> 11) * (most / 1048576.0f); }
