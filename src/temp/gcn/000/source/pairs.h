/* The console's own pieces of its library for frames and points, which it does with two numbers at a time: each line here is
 * one of its instructions, with one rounding for each of the two. */
#pragma clang fp contract(off)
struct Pair { f32 a, b; };
static inline f32 joined(f32 a, f32 c, f32 b) { return __builtin_fmaf(a, c, b); }
static inline Pair mul(Pair a, Pair c) { return { a.a * c.a, a.b * c.b }; }
static inline Pair mul0(Pair a, Pair c) { return { a.a * c.a, a.b * c.a }; }
static inline Pair mul1(Pair a, Pair c) { return { a.a * c.b, a.b * c.b }; }
static inline Pair madd(Pair a, Pair c, Pair b) { return { joined(a.a, c.a, b.a), joined(a.b, c.b, b.b) }; }
static inline Pair madd0(Pair a, Pair c, Pair b) { return { joined(a.a, c.a, b.a), joined(a.b, c.a, b.b) }; }
static inline Pair msub(Pair a, Pair c, Pair b) { return { joined(a.a, c.a, -b.a), joined(a.b, c.b, -b.b) }; }
static inline Pair nmsub(Pair a, Pair c, Pair b) { Pair r = msub(a, c, b); return { -r.a, -r.b }; }
static inline Pair nmadd(Pair a, Pair c, Pair b) { Pair r = madd(a, c, b); return { -r.a, -r.b }; }
static inline Pair sum0(Pair a, Pair c, Pair b) { return { a.a + b.b, c.b }; }
static inline Pair sum1(Pair a, Pair c, Pair b) { return { c.a, a.a + b.b }; }
static inline Pair m00(Pair a, Pair b) { return { a.a, b.a }; }
static inline Pair m01(Pair a, Pair b) { return { a.a, b.b }; }
static inline Pair m10(Pair a, Pair b) { return { a.b, b.a }; }
static inline Pair m11(Pair a, Pair b) { return { a.b, b.b }; }
static inline Pair both(f32 x) { return { x, x }; }
static inline Pair two(const f32* p) { return { p[0], p[1] }; }
static inline void put(f32* p, Pair x) { p[0] = x.a; p[1] = x.b; }

/* The guess of one over a number, of which the chip has a table. Its numbers are those that the makers of the Dolphin
 * emulator measured on a console. */
static const u32 parts[32] = { 0x7ff800, 0x783800, 0x70ea00, 0x6a0800, 0x638800, 0x5d6200, 0x579000, 0x520800, 0x4cc800, 0x47ca00, 0x430800,
	                           0x3e8000, 0x3a2c00, 0x360800, 0x321400, 0x2e4a00, 0x2aa800, 0x272c00, 0x23d600, 0x209e00, 0x1d8800, 0x1a9000,
	                           0x17ae00, 0x14f800, 0x124400, 0x0fbe00, 0x0d3800, 0x0ade00, 0x088400, 0x065000, 0x041c00, 0x020c00 };
static const u32 steps[32] = { 0x3e1, 0x3a7, 0x371, 0x340, 0x313, 0x2ea, 0x2c4, 0x2a0, 0x27f, 0x261, 0x245, 0x22a, 0x212, 0x1fb, 0x1e5, 0x1d1,
	                           0x1be, 0x1ac, 0x19b, 0x18b, 0x17c, 0x16e, 0x15b, 0x15b, 0x143, 0x143, 0x12d, 0x12d, 0x11a, 0x11a, 0x108, 0x106 };
extern "C" f32 __fres(f32 x)
{
	u32 w;
	memcpy(&w, &x, 4);
	u32 minus = w & 0x80000000, e = w >> 23 & 255, m = w & 0x7FFFFF;
	if (e == 0) w = minus | 0x7F800000;
	else if (e == 255) w = m ? w : minus;
	else if (e >= 253) w = minus;
	else {
		u32 i = m >> 18, k = m >> 8 & 1023;
		w = minus | (253 - e) << 23 | (parts[i] - (steps[i] * k + 1) / 2);
	}
	memcpy(&x, &w, 4);
	return x;
}
/* A factor on the right loses what lies behind its 25th digit. */
static inline f64 shorter(f64 x) { u64 w; memcpy(&w, &x, 8); w = (w & 0xFFFFFFFFF8000000ull) + (w & 0x8000000ull); memcpy(&x, &w, 8); return x; }
static f32 one_over_length(f32 square)
{
	f64 g = __frsqrte(square);
	f32 n = (f32)(g * shorter(g)), h = (f32)(g * 0.5);
	return -joined(n, square, -3.0f) * h;
}

extern "C" {
void PSVECNormalize(const f32* v, f32* to)
{
	Pair xy = two(v), z = { v[2], 1.0f };
	Pair q = mul(xy, xy), s = madd(z, z, q);
	f32 by = one_over_length(s.a + q.b);
	put(to, mul0(xy, both(by)));
	to[2] = z.a * by;
}
void PSMTX44Copy(const f32 (*a)[4], f32 (*to)[4]) { memcpy(to, a, 64); }
void PSMTXTranspose(const f32 (*m)[4], f32 (*to)[4])
{
	f32 r[3][4];
	for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) r[i][j] = j < 3 ? m[j][i] : 0.0f;
	memcpy(to, r, 48);
}
u32 PSMTXInverse(const f32 (*m)[4], f32 (*to)[4])
{
	Pair f0 = { m[0][0], 1.0f }, f1 = two(&m[0][1]), f2 = { m[1][0], 1.0f }, f3 = two(&m[1][1]), f4 = { m[2][0], 1.0f }, f5 = two(&m[2][1]);
	Pair f6 = m10(f1, f0), f7 = m10(f3, f2), f8 = m10(f5, f4);
	Pair f11 = msub(f1, f7, mul(f3, f6)), f13 = msub(f3, f8, mul(f5, f7)), f12 = msub(f5, f6, mul(f1, f8));
	Pair f10 = msub(f2, f5, mul(f3, f4)), f9 = msub(f1, f4, mul(f0, f5));
	Pair g8 = msub(f0, f3, mul(f1, f2));
	Pair d  = madd(f4, f11, madd(f2, f12, mul(f0, f13)));
	if (d.a == 0.0f) return 0;
	Pair g = both(__fres(d.a)), by = nmsub(d, mul(g, g), { g.a + g.a, g.b + g.b });
	f13 = mul0(f13, by); f12 = mul0(f12, by); f11 = mul0(f11, by); f10 = mul0(f10, by); f9 = mul0(f9, by); g8 = mul0(g8, by);
	Pair x = both(m[0][3]), y = both(m[1][3]), z = both(m[2][3]);
	Pair last = nmadd(f11, z, madd(f12, y, mul(f13, x)));
	Pair low  = nmadd(g8, z, madd(f9, y, mul(f10, x)));
	put(to[0], m00(f13, f12)); put(to[1], m11(f13, f12));
	to[2][0] = f10.a; to[2][1] = f9.a; to[2][2] = g8.a;
	put(to[0] + 2, m00(f11, last)); put(to[1] + 2, m11(f11, last));
	to[2][3] = low.a;
	return 1;
}
f64 sin(f64);
f64 cos(f64);
f64 tan(f64);
void PSMTXRotTrig(f32 (*m)[4], char axis, f32 s, f32 c)
{
	axis |= 0x20;
	if (axis != 'x' && axis != 'y' && axis != 'z') return;
	memset(m, 0, 48);
	if (axis == 'x') { m[0][0] = 1.0f; m[1][1] = c; m[1][2] = -s; m[2][1] = s; m[2][2] = c; }
	if (axis == 'y') { m[0][0] = c; m[0][2] = s; m[1][1] = 1.0f; m[2][0] = -s; m[2][2] = c; }
	if (axis == 'z') { m[0][0] = c; m[0][1] = -s; m[1][0] = s; m[1][1] = c; m[2][2] = 1.0f; }
}
void PSMTXRotRad(f32 (*m)[4], char axis, f32 rad) { PSMTXRotTrig(m, axis, (f32)sin(rad), (f32)cos(rad)); }
void PSMTXRotAxisRad(f32 (*m)[4], const f32* axis, f32 rad)
{
	f32 s = (f32)sin(rad), c = (f32)cos(rad);
	Pair xy = two(axis), z = both(axis[2]), zero = both(0.0f);
	Pair q = mul(xy, xy), r = madd(z, z, q);
	f32 by = one_over_length(r.a + q.b), left = 1.0f - c;
	Pair C = both(c);
	xy = mul0(xy, both(by)); z = mul0(z, both(by));
	Pair t4 = mul0(xy, both(left)), t9 = mul0(xy, both(s)), t5 = mul0(z, both(left));
	Pair t3 = mul1(t4, xy), t2 = mul0(t4, xy);
	t4 = mul0(t4, z);
	Pair t6 = both(-joined(z.a, s, -t3.a)), t7 = both(joined(z.a, s, t3.a)), t0 = { -t9.a, -t9.b };
	Pair t8 = sum0(t4, zero, t9);
	t2 = sum0(t2, t6, C);
	t3 = sum1(C, t7, t3);
	t6 = sum0(t0, zero, t4);
	put(m[0] + 2, t8);
	t0 = sum0(t4, t4, t0);
	put(m[0], t2);
	t5 = mul0(t5, z);
	put(m[1], t3);
	t4 = sum1(t9, t0, t4);
	put(m[1] + 2, t6);
	t5 = sum0(t5, zero, C);
	put(m[2], t4); put(m[2] + 2, t5);
}
void PSMTXTrans(f32 (*m)[4], f32 x, f32 y, f32 z) { memset(m, 0, 48); m[0][0] = m[1][1] = m[2][2] = 1.0f; m[0][3] = x; m[1][3] = y; m[2][3] = z; }
void PSMTXScale(f32 (*m)[4], f32 x, f32 y, f32 z) { memset(m, 0, 48); m[0][0] = x; m[1][1] = y; m[2][2] = z; }
void PSMTXTransApply(const f32 (*a)[4], f32 (*to)[4], f32 x, f32 y, f32 z) { memmove(to, a, 48); to[0][3] += x; to[1][3] += y; to[2][3] += z; }
void PSMTXScaleApply(const f32 (*a)[4], f32 (*to)[4], f32 x, f32 y, f32 z)
{
	f32 by[3] = { x, y, z };
	for (int i = 0; i < 3; i++) for (int j = 0; j < 4; j++) to[i][j] = a[i][j] * by[i];
}
void PSMTXQuat(f32 (*m)[4], const f32* q)
{
	Pair one = both(1.0f), zero = both(0.0f), twos = both(2.0f);
	Pair t0 = two(q), t1 = two(q + 2), t2 = mul(t0, t0), t5 = m10(t0, t0), t4 = madd(t1, t1, t2), t3 = mul(t1, t1);
	Pair by = sum0(t4, t4, t4), t7 = mul1(t5, t1), t9 = both(__fres(by.a));
	t4 = sum1(t3, t4, t2);
	by = nmsub(by, t9, twos);
	Pair t6 = mul1(t1, t1);
	by = mul(t9, by);
	t2 = sum0(t2, t2, t2);
	by = both(by.a * 2.0f);
	Pair t8 = madd(t0, t5, t6);
	t6 = msub(t0, t5, t6);
	t2 = nmsub(t2, by, one);
	t4 = nmsub(t4, by, one);
	t8 = mul(t8, by); t6 = mul(t6, by);
	m[2][2] = t2.a;
	t5 = madd0(t0, t1, t7);
	t1 = m00(t8, t4);
	t7 = nmsub(t7, twos, t5);
	t0 = m10(t4, t6);
	put(m[1], t1);
	t5 = mul(t5, by); t7 = mul(t7, by);
	put(m[0], t0);
	m[0][2] = t5.a;
	put(m[1] + 2, m10(t7, zero));
	put(m[2], m01(t7, t5));
	m[0][3] = m[2][3] = 0.0f;
}
void C_MTXPerspective(f32 (*m)[4], f32 angle, f32 aspect, f32 n, f32 f)
{
	angle = angle * 0.5f;
	angle = angle * (3.14159265358979323846f / 180.0f);
	f32 cot = 1.0f / (f32)tan(angle), by = 1.0f / (f - n);
	memset(m, 0, 64);
	m[0][0] = cot / aspect; m[1][1] = cot; m[2][2] = -n * by; m[2][3] = -(f * n) * by; m[3][2] = -1.0f;
}
/* The console's library leaves these to others under longer names. */
f64 __ieee754_pow(f64, f64);
f64 __ieee754_fmod(f64, f64);
f64 __ieee754_atan2(f64, f64);
f64 __ieee754_exp(f64);
f64 pow(f64 a, f64 b) { return __ieee754_pow(a, b); }
f64 fmod(f64 a, f64 b) { return __ieee754_fmod(a, b); }
f64 atan2(f64 a, f64 b) { return __ieee754_atan2(a, b); }
f64 exp(f64 a) { return __ieee754_exp(a); }
long long __divdi3(long long a, long long b)
{
	u64 x = a < 0 ? -(u64)a : a, y = b < 0 ? -(u64)b : b, q = 0, r = 0;
	for (int i = 63; i >= 0; i--) { r = r << 1 | (x >> i & 1); if (r >= y) { r -= y; q |= 1ull << i; } }
	return (a < 0) != (b < 0) ? -(long long)q : (long long)q;
}
}
