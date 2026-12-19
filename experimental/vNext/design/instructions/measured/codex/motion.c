// worlds/slice/slice.puck, M9 tick's two axes with a different input each call.
#include "fixed.h"

typedef struct { fixed pos[2],vel[2]; } body;
typedef struct { int16_t axis[2]; u32 padding; } stick;
typedef struct { u64 tick; const void *world; u32 reads,writes; const stick *pad; } env;

static inline fixed clamp(fixed x, fixed n) { return x < -n ? -n : x > n ? n : x; }
static inline fixed axis(int16_t v) {
    int x = v == -32768 ? -32767 : v;
    return x < 0 ? -((-x*65536+16383)/32767) : (x*65536+16383)/32767;
}
static NOINLINE void wide(body *s, const env *e) {
    for (int i=0;i<2;i++) {
        fixed v = s->vel[i];
        fixed u = limit((exact)times(v,58982) + times(axis(e->pad->axis[i]),262));
        s->vel[i] = limit((exact)u - clamp(v,1));
        s->pos[i] = clamp(limit((exact)s->pos[i]+s->vel[i]),65536);
    }
}
static inline int small_axis(int16_t raw) {
    int v = raw == -32768 ? -32767 : raw;
    // Breakpoints for |v| are 8192 and 24576. Bias negative ties down here,
    // since 2/32767 is just greater than 1/16384 in magnitude.
    return 2*v + ((v + 8192 + (v>>31)) >> 14);
}
static inline int rne(int p) { return (p+32767+((p>>16)&1))>>16; }
static inline int inside(body *s) {
    return ((u64)s->pos[0]+65536 <= 131072) & ((u64)s->pos[1]+65536 <= 131072)
         & ((u64)s->vel[0]+4096 <= 8192) & ((u64)s->vel[1]+4096 <= 8192);
}
static inline void small(body *s, const env *e, int fold_axis) {
    for (int i=0;i<2;i++) {
        int v = (int)s->vel[i];
        int16_t raw = e->pad->axis[i];
        int force = fold_axis ? small_axis(raw) : (int)axis(raw);
        int u = rne(v*58982) + rne(force*262) - (int)clamp(v,1);
        s->vel[i] = u;
        s->pos[i] = clamp((int)s->pos[i]+u,65536);
    }
}
static NOINLINE void guarded(body *s, const env *e) {
    if (inside(s)) small(s,e,1);
    else wide(s,e);
}
static NOINLINE void proven(body *s, const env *e) { small(s,e,1); }
static NOINLINE void original_axis(body *s, const env *e) { small(s,e,0); }

enum { ticks = 2048 };
static stick pads[ticks];
static body result;
#define TRACE(name,step) \
    static void name(void) { \
        body s = {0}; \
        env e = {0}; \
        e.reads = 1; \
        for (int i=0;i<ticks;i++) { e.tick = i+1; e.pad = pads+i; step(&s,&e); } \
        result = s; \
    }
TRACE(ordinary,wide)
TRACE(test_each,guarded)
TRACE(test_once,proven)
TRACE(original,original_axis)

void motion(void) {
    body s = {0};
    env e = {0};
    e.reads = 1;
    for (int x=-32768;x<=32767;x++) {
        CHECK(axis(x) == small_axis(x));
        stick pad = {{(int16_t)draw(),(int16_t)x},0};
        e.pad = &pad;
        body a = s, b = s;
        wide(&s,&e);
        guarded(&a,&e);
        proven(&b,&e);
        CHECK(inside(&s) && !memcmp(&s,&a,sizeof s) && !memcmp(&s,&b,sizeof s));
        // A checkpoint from another plan may be outside this tick's invariant.
        a = (body){{random_fixed(),random_fixed()},{random_fixed(),random_fixed()}};
        b = a;
        wide(&a,&e);
        guarded(&b,&e);
        CHECK(!memcmp(&a,&b,sizeof a));
    }
    for (int v=-4096;v<=4096;v++) {
        stick pad = {{-32768,32767},0};
        e.pad = &pad;
        body a = {{-65536,65536},{v,v}}, b = a;
        wide(&a,&e);
        proven(&b,&e);
        CHECK(inside(&b) && !memcmp(&a,&b,sizeof a));
    }
    for (int i=0;i<ticks;i++) pads[i] = (stick){{(int16_t)draw(),(int16_t)draw()},0};
    ordinary();
    s = result;
    test_each();
    CHECK(!memcmp(&s,&result,sizeof s));
    test_once();
    CHECK(!memcmp(&s,&result,sizeof s));
    original();
    CHECK(!memcmp(&s,&result,sizeof s));
    pair("slice guard/tick",12,ticks,ordinary,test_each);
    pair("slice proved/tick",12,ticks,ordinary,test_once);
    pair("slice axis/tick",12,ticks,original,test_once);
}
