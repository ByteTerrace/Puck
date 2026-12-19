// Consecutive draws of exactly one stream (spec/arithmetic.md §4).
// Leapfrog with O'Neill's advance operation, here at a fixed distance of eight.
#include "bench.h"
#define M 6364136223846793005ULL
enum { N=2048 };
static u32 one[N], eight[N];
static u64 state, inc, end1, end8;
static unsigned count;
static u32 output(u64 s) {
    u32 x = (u32)(((s>>18)^s)>>27), r = (u32)(s>>59);
    return (x>>r) | (x<<((-r)&31));
}
static void plain(void) {
    u64 s=state;
    for (unsigned i=0;i<count;i++) {
        one[i]=output(s);
        s=s*M+inc;
    }
    end1=s;
}
static inline V advance(V x, V a, V b) {
    V wide = _mm256_mul_epu32(x,a);
    V pair = _mm256_mullo_epi32(x,_mm256_shuffle_epi32(a,0xb1));
    V cross = _mm256_add_epi32(pair,_mm256_shuffle_epi32(pair,0xb1));
    return _mm256_add_epi64(_mm256_add_epi64(wide,b),_mm256_slli_epi64(cross,32));
}
// Low dwords of two vectors in time order.
static inline V join(V x,V y) {
    V v = _mm256_castps_si256(_mm256_shuffle_ps(_mm256_castsi256_ps(x),_mm256_castsi256_ps(y),0x88));
    return _mm256_permute4x64_epi64(v,0xd8);
}
static inline V bits(V s) {
    return _mm256_srli_epi64(_mm256_xor_si256(s,_mm256_srli_epi64(s,18)),27);
}
static void batch(void) {
    u64 start[8], stride=1, sum=0;
    for (unsigned i=0;i<8;i++) {
        start[i]=state*stride+inc*sum;
        stride*=M;
        sum=sum*M+1;
    }
    V a=_mm256_set1_epi64x(stride), b=_mm256_set1_epi64x(inc*sum);
    V x=load32(start), y=load32(start+4);
    unsigned i=0;
    for (;i+8<=count;i+=8) {
        V r=join(_mm256_srli_epi64(x,59),_mm256_srli_epi64(y,59));
        V l=_mm256_sub_epi32(_mm256_set1_epi32(32),r);
        V v=join(bits(x),bits(y));
        // VPSLLVD with a count of 32 gives zero. Plain PIR shl by 32 is illegal.
        store32(eight+i,_mm256_or_si256(_mm256_srlv_epi32(v,r),_mm256_sllv_epi32(v,l)));
        x=advance(x,a,b);
        y=advance(y,a,b);
    }
    u64 s=(u64)_mm256_extract_epi64(x,0);
    for (;i<count;i++) {
        eight[i]=output(s);
        s=s*M+inc;
    }
    end8=s;
}
static void check(void) {
    plain();
    batch();
    CHECK(end1==end8 && !memcmp(one,eight,count*4));
}
void stream(void) {
    inc=109;
    state=(inc+42)*M+inc;
    count=16;
    check();
    CHECK(one[0]==0xa15c02b7 && one[1]==0x7b47f409 && one[2]==0xba1d3330);
    for (count=0;count<=N;count++) {
        state=draw();
        inc=draw()|1;
        check();
    }
    count=N;
    pair("stream 2048/draw",64,count,plain,batch);
    count=8;
    pair("stream 8/draw",8192,count,plain,batch);
}
