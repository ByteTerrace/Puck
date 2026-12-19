// XXH3-128, seed 0, exactly 4096 bytes. See src/std/xxh3.puck and
// https://github.com/Cyan4973/xxHash/blob/v0.8.3/doc/xxhash_spec.md
// Only the known-immutable stripes are new. Both timed paths use the same AVX2 operations.
#include "bench.h"

static const u64 secret[24] = {
    0xbe4ba423396cfeb8ULL, 0x1cad21f72c81017cULL, 0xdb979083e96dd4deULL, 0x1f67b3b7a4a44072ULL,
    0x78e5c0cc4ee679cbULL, 0x2172ffcc7dd05a82ULL, 0x8e2443f7744608b8ULL, 0x4c263a81e69035e0ULL,
    0xcb00c391bb52283cULL, 0xa32e531b8b65d088ULL, 0x4ef90da297486471ULL, 0xd8acdea946ef1938ULL,
    0x3f349ce33f76faa8ULL, 0x1d4f0bc7c7bbdcf9ULL, 0x3159b4cd4be0518aULL, 0x647378d9c97e9fc8ULL,
    0xc3ebd33483acc5eaULL, 0xeb6313faffa081c5ULL, 0x49daf0b751dd0d17ULL, 0x9e68d429265516d3ULL,
    0xfca1477d58be162bULL, 0xce31d07ad1b8f88fULL, 0x280416958f3acb45ULL, 0x7e404bbbcafbd7afULL
};
static const u64 initial[8] = {
    0xc2b2ae3d, 0x9e3779b185ebca87, 0xc2b2ae3d27d4eb4f, 0x165667b19e3779f9,
    0x85ebca77c2b2ae63, 0x85ebca77, 0x27d4eb2f165667c5, 0x9e3779b1
};
typedef struct { V a, b; } sums;
typedef struct { u64 hi, lo; } hash;
typedef struct { u64 live; sums frozen[4]; } plan;
static const unsigned char *key(int offset) { return (const unsigned char *)secret + offset; }

static inline V add(V a, V b) { return _mm256_add_epi64(a,b); }
static inline V step(V acc, V d, V k) {
    V x = _mm256_xor_si256(d,k);
    V product = _mm256_mul_epu32(x,_mm256_srli_epi64(x,32));
    return add(add(acc,_mm256_shuffle_epi32(d,0x4e)), product);
}
static inline sums stripe(sums s, const u64 *p, int offset) {
    s.a = step(s.a, load32(p), load32(key(offset)));
    s.b = step(s.b, load32(p+4), load32(key(offset+32)));
    return s;
}
static inline V mix(V x, V k) {
    V m = _mm256_set1_epi32((int)0x9e3779b1u);
    x = _mm256_xor_si256(k,_mm256_xor_si256(x,_mm256_srli_epi64(x,47)));
    return add(_mm256_mul_epu32(x,m),
               _mm256_slli_epi64(_mm256_mul_epu32(_mm256_srli_epi64(x,32),m),32));
}
static inline sums scramble(sums s) {
    return (sums){mix(s.a,load32(key(128))),mix(s.b,load32(key(160)))};
}
static u64 merge(const u64 *p, u64 acc, int offset) {
    u64 k[8];
    memcpy(k,key(offset),64);
    for (int i = 0; i < 8; i+=2) {
        unsigned __int128 v = (unsigned __int128)(p[i]^k[i]) * (p[i+1]^k[i+1]);
        acc += (u64)v ^ (u64)(v>>64);
    }
    acc = (acc ^ (acc>>37)) * 0x165667919e3779f9ULL;
    return acc ^ (acc>>32);
}
static inline hash finish(sums s) {
    u64 p[8];
    store32(p,s.a);
    store32(p+4,s.b);
    return (hash){merge(p,~(4096*initial[2]),117),merge(p,4096*initial[1],11)};
}
static NOINLINE hash full(const u64 *p) {
    sums s = {load32(initial),load32(initial+4)};
    for (int block = 0; block < 4; ++block) {
        int n = block == 3 ? 15 : 16;
        for (int j = 0; j < n; ++j) s = stripe(s,p+128*block+8*j,8*j);
        if (block != 3) s = scramble(s);
    }
    return finish(stripe(s,p+504,121));
}
static inline int offset(int i) { return i == 63 ? 121 : 8*(i&15); }
static NOINLINE void prepare(plan *q, const u64 *p, u64 live) {
    memset(q,0,sizeof *q);
    q->live = live;
    q->frozen[0] = (sums){load32(initial),load32(initial+4)};
    for (int i = 0; i < 64; i++) {
        if ((live>>i)&1) continue;
        q->frozen[i/16] = stripe(q->frozen[i/16],p+8*i,offset(i));
    }
}
static NOINLINE hash partial(const plan *q, const u64 *p) {
    sums s = {0};
    for (int b = 0; b < 4; ++b) {
        s.a = add(s.a,q->frozen[b].a);
        s.b = add(s.b,q->frozen[b].b);
        u32 mask = (q->live >> (16*b)) & 65535;
        while (mask) {
            int i = b*16 + __builtin_ctz(mask);
            s = stripe(s,p+8*i,offset(i));
            mask &= mask-1;
        }
        if (b != 3) s = scramble(s);
    }
    return finish(s);
}
enum { count = 128 };
static u64 data[count][512];
static plan plans[count];
static hash result[count];
static void read_all(void) {
    for (int i = 0; i < count; ++i) result[i] = full(data[i]);
}
static void read_live(void) {
    for (int i = 0; i < count; ++i) result[i] = partial(plans+i,data[i]);
}
static void prepare_all(void) {
    for (int i = 0; i < count; ++i) prepare(plans+i,data[i],3);
}
static void same(void) {
    read_live();
    for (int i = 0; i < count; ++i) {
        hash h = full(data[i]);
        CHECK(result[i].hi == h.hi && result[i].lo == h.lo);
    }
}
static void batch(u64 mask, int slice) {
    for (int i = 0; i < count; ++i) {
        if (slice) memset(data[i],0,4096);
        prepare(plans+i,data[i],mask);
        for (int j = 0; j < 512; ++j)
            if ((mask>>(j/8))&1) data[i][j] = draw();
        if (slice) { // seat (6 bytes), shape (32), gap and tail zero
            data[i][0] &= 0xffffffffffffULL;
            memset(data[i]+1,0,56);
            memset(data[i]+12,0,32);
        }
    }
    same();
}
void pages(void) {
    u64 g = 2654435761;
    for (int j = 0; j < 4096; ++j) {
        ((unsigned char *)data[0])[j] = g>>56;
        g *= 11400714785074694797ULL;
    }
    hash h = full(data[0]); // spec/vectors/xxh3-128/values.txt
    CHECK(h.hi == 0xb9cfaea2ca5626a4ULL && h.lo == 0xe91206429d1f48f9ULL);
    // Negative control: omitting the final mutable stripe must be detectable.
    prepare(plans,data[0],0);
    data[0][511] ^= 1;
    CHECK(partial(plans,data[0]).hi != full(data[0]).hi);
    for (int t = 0; t < 80; ++t) {
        for (int i = 0; i < count; ++i) {
            u64 mask = t < 64 ? 1ULL<<t : draw();
            prepare(plans+i,data[i],mask);
            for (int j = 0; j < 512; ++j)
                if ((mask>>(j/8))&1) data[i][j] = draw();
        }
        same();
    }
    batch(3,1);
    pair("page 2/64",16,count,read_all,read_live);
    pair("page prepare once",16,count,read_all,prepare_all);
    batch(0x1111111111111111ULL,0);
    pair("page 16/64",16,count,read_all,read_live);
    batch(~0ULL,0);
    pair("page 64/64",16,count,read_all,read_live);
}
