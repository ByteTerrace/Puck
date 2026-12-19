#include "fixed.h"

// Keep the compiler's multiply, merge, symmetric saturation and branch structure
// identical around the two rounders. Intel SDM vol 2, BT and ADC.
static inline fixed product(fixed x, fixed y, int use_bt) {
    fixed high, tmp;
#define MUL "imulq %[y]\n\t"
#define END "adcq $0,%%rdx\n\tmovq %%rdx,%[tmp]\n\tshrdq $16,%%rdx,%%rax\n\t" \
            "sarq $63,%[tmp]\n\tsarq $15,%%rdx\n\tcmpq %[tmp],%%rdx\n\tjne 1f\n\t" \
            "cmpq $1,%%rax\n\tjno 2f\n\t1: movabsq $0x7fffffffffffffff,%%rax\n\t" \
            "xorq %[tmp],%%rax\n\tsubq %[tmp],%%rax\n\t2:"
#define REG : "+&a"(x), "=&d"(high), [tmp]"=&r"(tmp) : [y]"r"(y) : "cc"
    if (use_bt) {
        __asm__(MUL "btl $16,%%eax\n\tadcq $32767,%%rax\n\t" END REG);
    } else {
        __asm__(MUL "movq %%rax,%[tmp]\n\tshrq $16,%[tmp]\n\tandq $1,%[tmp]\n\t"
                "addq $32767,%[tmp]\n\taddq %[tmp],%%rax\n\t" END REG);
    }
#undef MUL
#undef END
#undef REG
    return x;
}

// Division in Emitter.FixedDivide. q and r are magnitudes, 0 <= r < d <= INT64_MAX.
static inline fixed divide(fixed x, fixed y, int bias) {
    u64 a = x<0 ? -x : x, d = y<0 ? -y : y;
    u64 q = a<<16, r = a>>48;
    if (r >= d) q = INT64_MAX;
    else {
        __asm__("divq %2" : "+a"(q), "+d"(r) : "r"(d) : "cc");
        if (q > INT64_MAX) q = INT64_MAX;
        else if (bias) {
            u64 adjusted = 2*r + (q&1);
            __asm__("cmpq %1,%2\n\tadcq $0,%0" : "+r"(q) : "r"(adjusted), "r"(d) : "cc");
        } else {
            // Existing two rounding branches. Don't let clang if-convert this control.
            u64 tmp;
            __asm__("addq %1,%1\n\tcmpq %3,%1\n\tjb 2f\n\tja 1f\n\t"
                    "movq %0,%2\n\tandq $1,%2\n\taddq %2,%0\n\tjmp 2f\n\t"
                    "1: addq $1,%0\n\t2:"
                    : "+r"(q), "+&r"(r), "=&r"(tmp) : "r"(d) : "cc");
        }
    }
    return (x<0) != (y<0) ? -(fixed)q : (fixed)q;
}

// Independent unsigned rational oracle, only called on valid inputs.
static fixed reference(fixed x, fixed y, int div) {
    typedef unsigned __int128 big;
    big a = x<0 ? -x : x, b = y<0 ? -y : y;
    big n = div ? a<<16 : a*b, d = div ? b : 65536;
    // For division the public 64-bit inputs can make a quotient wider than 64.
    // Neither Windows clang nor this probe needs a 128-bit division library.
    if (n >= d*INT64_MAX) return (x<0) != (y<0) ? -INT64_MAX : INT64_MAX;
    u64 rem = n>>64, q = (u64)n;
    __asm__("divq %2" : "+a"(q), "+d"(rem) : "r"((u64)d) : "cc");
    if (rem > d-rem || (rem == d-rem && (q&1))) ++q;
    return (x<0) != (y<0) ? -(fixed)q : (fixed)q;
}

// Q48.16 times a nonnegative raw coefficient <= 65536. High dword signed,
// low dword unsigned. The upper term adds an even integer after scaling.
static inline V scale(V x, V k) {
    V lo = _mm256_mul_epu32(x,k);
    V hi = _mm256_mul_epi32(_mm256_srli_epi64(x,32),k);
    V odd = _mm256_and_si256(_mm256_srli_epi64(lo,16),_mm256_set1_epi64x(1));
    V rounded = _mm256_add_epi64(lo,_mm256_add_epi64(odd,_mm256_set1_epi64x(32767)));
    return _mm256_add_epi64(_mm256_slli_epi64(hi,16),_mm256_srli_epi64(rounded,16));
}

enum { N = 2048, L = 65536 };
static fixed a[L], b[L], out[L];
static void mul_old(void) { for(int i=0;i<N;i++) out[i] = product(a[i],b[i],0); }
static void mul_bt(void)  { for(int i=0;i<N;i++) out[i] = product(a[i],b[i],1); }
static void div_old(void) { for(int i=0;i<N;i++) out[i] = divide(a[i],b[i],0); }
static void div_bias(void){ for(int i=0;i<N;i++) out[i] = divide(a[i],b[i],1); }
static void long_old(void) { for(int i=0;i<L;i++) out[i] = divide(a[i],b[i],0); }
static void long_bias(void){ for(int i=0;i<L;i++) out[i] = divide(a[i],b[i],1); }
static void drag(void)    { for(int i=0;i<N;i++) out[i] = times(a[i],58982); }
static void drag4(void) {
    for (int i=0;i<N;i+=4) store32(out+i,scale(load32(a+i),_mm256_set1_epi64x(58982)));
}
static void check(fixed x, fixed y) {
    fixed p = reference(x,y,0);
    CHECK(product(x,y,0) == p && product(x,y,1) == p);
    if (y) {
        fixed q = reference(x,y,1);
        CHECK(divide(x,y,0) == q && divide(x,y,1) == q);
    }
}
void arithmetic(void) {
    static const fixed edges[] = {-INT64_MAX,-INT64_MAX+1,-4294967296LL,-131072,-65536,
        -32768,-3,-1,0,1,3,32768,65536,131072,4294967295LL,INT64_MAX-1,INT64_MAX};
    for (unsigned i=0;i<sizeof edges/sizeof *edges;i++)
        for (unsigned j=0;j<sizeof edges/sizeof *edges;j++) check(edges[i],edges[j]);
    for (int k=0;k<=65536;k++) {
        fixed x[4] = {random_fixed(),INT64_MAX,-INT64_MAX,(fixed)k-32768}, y[4];
        store32(y,scale(load32(x),_mm256_set1_epi64x(k)));
        for (int j=0;j<4;j++) CHECK(y[j] == reference(x[j],k,0));
        check(x[0],random_fixed());
        check(x[0],k);
        check(k-32768,32768);       // both parities, negative and positive product ties
        check(2*k-65535,131072);    // quotient ties
    }
    for (int i=0;i<N;i++) a[i] = random_fixed();
    drag4();
    for (int i=0;i<N;i++) CHECK(out[i] == reference(a[i],58982,0));
    pair("wide drag/lane",64,N,drag,drag4);
    for (int i=0;i<L;i++) {
        a[i] = (int32_t)draw();
        b[i] = (int32_t)draw() | 1;
        check(a[i],b[i]);
    }
    pair("product/lane",64,N,mul_old,mul_bt);
    pair("division/lane",32,N,div_old,div_bias);
    pair("division long/lane",2,L,long_old,long_bias);
    // Keep the same working set and divisors' distribution, shorten the pattern.
    for (int i=N;i<L;i++) {
        a[i] = a[i%N];
        b[i] = b[i%N];
    }
    pair("division tiled/lane",2,L,long_old,long_bias);
    for (int i=0;i<N;i++) b[i] = 65536;
    pair("division exact/lane",32,N,div_old,div_bias);
}
