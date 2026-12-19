// First fit for contiguous image pages (not the layout's generational pool).
// Adapt the run intersection and suffix carry in https://go.dev/src/runtime/mpallocbits.go
#include "bench.h"

static NOINLINE unsigned plain(const u64 *map, unsigned n, unsigned want) {
    unsigned run = 0;
    for (unsigned i=0;i<n;i++) {
        if ((map[i/64]>>(i%64))&1) run=0;
        else if (++run==want) return i+1-want;
    }
    return n;
}
static NOINLINE unsigned words(const u64 *map, unsigned n, unsigned want) {
    if (want>n) return n;
    unsigned tail=0;
    for (unsigned i=0;i<n;i+=64) {
        u64 used = map[i/64];
        if (n-i<64) used |= ~0ULL<<(n-i); // partial last word
        unsigned head = used ? __builtin_ctzll(used) : 64;
        if (tail+head>=want) return i-tail;
        if (!used) { tail+=64; continue; }
        if (want<=64) {
            u64 starts = ~used;
            for (unsigned span=1;span<want;span*=2) {
                unsigned shift = want-span < span ? want-span : span;
                starts &= starts>>shift;
            }
            if (starts) return i+__builtin_ctzll(starts);
        }
        tail=__builtin_clzll(used);
    }
    return n;
}

enum { maps=64, pages_per_map=4096 };
static u64 bits[maps][64];
static unsigned need[maps], result[maps];
static void ask(void) {
    for (int i=0;i<maps;i++) result[i] = plain(bits[i],pages_per_map,need[i]);
}
static void intersect(void) {
    for (int i=0;i<maps;i++) result[i] = words(bits[i],pages_per_map,need[i]);
}
static void verify(const u64 *m, unsigned n, unsigned k) {
    CHECK(plain(m,n,k)==words(m,n,k));
}
void pool(void) {
    for (unsigned i=0;i<65536;i++) {
        u64 m=i;
        for (unsigned k=1;k<=17;k++) verify(&m,16,k);
    }
    for (int i=0;i<20000;i++) {
        u64 m[7];
        for (int j=0;j<7;j++) m[j]=(i&1) ? draw() : 0;
        unsigned n=draw()%449, start=draw()%385, width=draw()%193+1;
        for (unsigned k=start;k<n && k<start+width;k++)
            m[k/64] &= ~(1ULL<<(k%64));
        verify(m,n,width);
        verify(m,n,1+draw()%150);
    }
    for (int i=0;i<maps;i++) {
        need[i]=3+i%14;
        for(int j=0;j<64;j++) bits[i][j]=draw() | draw();
        verify(bits[i],4096,need[i]);
    }
    pair("run fragmented/query",2,maps,ask,intersect);
    for (int i=0;i<maps;i++) {
        // Dense prefix of live bindings, then unused address space.
        unsigned first = 512+draw()%3072;
        for(int j=0;j<64;j++) bits[i][j]=j<(int)(first/64) ? ~0ULL : 0;
        bits[i][first/64]=(1ULL<<(first%64))-1;
        need[i]=1+draw()%128;
        verify(bits[i],4096,need[i]);
    }
    pair("run prefix/query",4,maps,ask,intersect);
    memset(bits,0,sizeof bits);
    for (int i=0;i<maps;i++) need[i]=1;
    pair("run empty/query",512,maps,ask,intersect);
}
