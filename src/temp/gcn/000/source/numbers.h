/* The console's own steps, by the PC's: one step with one rounding, and 0 for what lies below the least normal number
 * before it is rounded. */
__attribute__((noinline)) static f64 toward_zero(f64 a, f64 b, f64 c)
{
	/* volatile, so that nothing of it is worked out by the compiler, which rounds to the nearest. */
	volatile f64 x = a, y = b, z = c;
	u32 how = 0xFF80, back = 0x9F80;
	__asm__ volatile("ldmxcsr %0" : : "m"(how));
	volatile f64 r = __builtin_fma(x, y, z);
	__asm__ volatile("ldmxcsr %0" : : "m"(back));
	return r;
}
static f32 settled(f32 r, f64 exact)
{
	if (__builtin_fabs(exact) < 0x1p-126) return __builtin_copysignf(0.0f, r);
	return r;
}
static f32 fused(f32 a, f32 b, f32 c) { return settled(__builtin_fmaf(a, b, c), toward_zero(a, b, c)); }
static f32 quotient(f32 a, f32 b) { return settled(a / b, (f64)a / (f64)b); }
static f32 product(f32 a, f32 b) { return settled(a * b, (f64)a * (f64)b); }
static f32 sum(f32 a, f32 b) { return settled(a + b, toward_zero(a, 1.0, b)); }
static int cut(f32 a) { return a != a ? (int)0x80000000 : a >= 2147483648.0f ? 0x7FFFFFFF : a <= -2147483648.0f ? (int)0x80000000 : (int)a; }

static void numbers()
{
	f32 a = float_of(draw_any(0x3F800000));
	f32 b = float_of(draw_any(bits_of(a)));
	/* Near the opposite of their product, where little is left. */
	f32 c = float_of(draw_any(bits_of(product(a, b)) ^ 0x80000000u));
	fold_float(sum(a, b));
	fold_float(sum(a, -b));
	fold_float(product(a, b));
	fold_float(quotient(a, b));
	fold_float(fused(a, b, c));
	fold_float(fused(a, b, -c));
	{ f32 r = fused(a, b, -c); fold_float(-r); }
	fold_float(sqrtf(a));
	fold_float((f32)__frsqrte(a));
	fold((u32)cut(a));
	fold_float((f32)(int)draw());
	fold((a < b) | (a <= b) << 1 | (a == b) << 2 | (a > b) << 3 | (a >= b) << 4 | (a != a) << 5);
}

/* The game's own sine, cosine and angle, which read tables that it makes at its start. */
static void waves()
{
	f32 x = draw_within(16.0f);
	f32 y = draw_within(1024.0f);
	f32 z = (draw() & 7) == 0 ? 0.0f : draw_within(1024.0f);
	if ((draw() & 15) == 0) x = float_of(draw_any(0x40C90FDB) & 0xBFFFFFFF) , x = x != x ? 0.0f : x;
	fold_float(sinf(x));
	fold_float(cosf(x));
	fold_float(JMAAtan2Radian(y, z));
	fold_float(JMAAtan2Radian(z, y));
	fold_float(acosf(x * 0.0625f));
	fold_float(roundAng(x));
	fold_float(angDist(x, y * 0.0078125f));
}
/* The tables themselves, eight places of each a question. */
static void tables()
{
	for (int i = 0; i < 8; i++) {
		int n = draw() & 2047;
		fold_float(JMath::sincosTable_.mTable[n].first);
		fold_float(JMath::sincosTable_.mTable[n].second);
		fold_float(JMath::atanTable_.mTable[n & 1023]);
		fold_float(JMath::asinAcosTable_.mTable[n & 1023]);
	}
}
