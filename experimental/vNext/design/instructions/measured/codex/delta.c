// Candidate for a peer's homogeneous column of 512 Q48.16 raw words.
// Residuals are differences modulo 2^64, ZigZag-coded as in Protocol Buffers.
// One byte width shared by 16. Work on a private worst-case-sized buffer.
// Only the returned prefix belongs to the wire representation.
#include "bench.h"
enum { N = 512, group = 16, cap = 8*N+N/group };
typedef unsigned char byte;
static u64 before[N], after[N];
static byte scalar[cap], packed[cap], take[9][32];
static unsigned sn, pn;

static unsigned width(u64 x) { return x ? 8-(__builtin_clzll(x)/8) : 0; }
static void plain(void) {
    byte *out = scalar;
    for (int i=0;i<N;i+=group) {
        u64 v[group], m=0;
        for (int j=0;j<group;j++) {
            u64 d = after[i+j]-before[i+j];
            v[j] = (d<<1) ^ (0-(d>>63));
            m |= v[j];
        }
        unsigned w = width(m);
        *out++ = (byte)w;
        // Same overlapping-store advantage as the candidate.
        for (int j=0;j<group;j++,out+=w) memcpy(out,v+j,8);
    }
    sn = (unsigned)(out-scalar);
}
static void stripes(void) {
    byte *out = packed;
    for (int i=0;i<N;i+=group) {
        V v[4], zero = _mm256_setzero_si256(), m = zero;
        for (int j=0;j<4;j++) {
            V d = _mm256_sub_epi64(load32(after+i+4*j),load32(before+i+4*j));
            v[j] = _mm256_xor_si256(_mm256_add_epi64(d,d),_mm256_cmpgt_epi64(zero,d));
            m = _mm256_or_si256(m,v[j]);
        }
        // Find the last nonzero byte in ANY of the four columns.
        u32 mask = ~(u32)_mm256_movemask_epi8(_mm256_cmpeq_epi8(m,zero));
        mask |= mask>>16;
        mask |= mask>>8;
        unsigned w = 31-__builtin_clz(1|((mask&255)<<1));
        *out++ = (byte)w;
        V pick = load32(take[w]);
        for (int j=0;j<4;j++) {
            V p = _mm256_shuffle_epi8(v[j],pick);
            _mm_storeu_si128((__m128i *)out,_mm256_castsi256_si128(p));
            _mm_storeu_si128((__m128i *)(out+2*w),_mm256_extracti128_si256(p,1));
            out+=4*w;
        }
    }
    pn = (unsigned)(out-packed);
}
static void verify(void) {
    plain();
    stripes();
    CHECK(sn == pn && pn<=cap && !memcmp(packed,scalar,pn));
    unsigned at=0;
    for (int i=0;i<N;i+=group) {
        CHECK(at<pn);
        unsigned w = packed[at++];
        CHECK(w<=8 && at+group*w<=pn);
        for (int j=0;j<group;j++) {
            u64 z=0;
            for (unsigned b=0;b<w;b++) z |= (u64)packed[at++]<<(8*b);
            u64 d = (z>>1) ^ (0-(z&1));
            CHECK(before[i+j]+d==after[i+j]);
        }
    }
    CHECK(at==pn);
}
void delta(void) {
    for (int w=0;w<=8;w++) for (int i=0;i<32;i++) {
        int j=i%16;
        take[w][i] = (byte)(j<w ? j : j<2*w ? j-w+8 : 128);
    }
    for (int t=0;t<4096;t++) {
        for (int i=0;i<N;i++) {
            before[i]=draw();
            unsigned bits = (t+i/group)%65;
            u64 z = bits ? draw()>>(64-bits) : 0;
            after[i]=before[i]+((z>>1)^(0-(z&1)));
        }
        verify();
    }
    for (int i=0;i<N;i++) after[i]=before[i]+(draw()%8193)-4096;
    verify();
    CHECK(pn==1056);
    pair("moving delta/page",512,1,plain,stripes);
    for (int i=0;i<N;i++) after[i]=before[i]^0x8000000000000000ULL;
    verify();
    CHECK(pn==cap);
    pair("full delta/page",512,1,plain,stripes);
}
