// CPU work only. Read the actual frame vectors, no graphics API.
#include "bench.h"

typedef struct { u32 kind, to, count, from, interpolate; } source;
typedef struct { u32 prefix[45], n; source src[3]; u32 barriers; } pass;
typedef struct { u32 header[6]; pass p; u32 constants[5]; } program;
_Static_assert(sizeof(program)==292 && sizeof(pass)==248,"frame/slice wire offsets");
typedef struct { u32 words[32]; } push;
typedef struct { int64_t prev[2], cur[2]; u32 flags, alpha; } sample;
typedef struct { push base; u32 to; } patch;
static program code;
static patch op;
enum { frames = 2048 };
static sample inputs[frames];
static push results[frames];

static void fixture(const char *name) {
#ifdef _WIN32
    FILE *f;
    CHECK(!fopen_s(&f,name,"r"));
#else
    FILE *f = fopen(name,"r");
#endif
    CHECK(f);
    char line[256];
    unsigned n=0;
    while (fgets(line,sizeof line,f)) {
        char *p = line, *q;
        for (;;) {
            unsigned long value = strtoul(p,&q,16);
            if (q==p) break;
            CHECK(n<sizeof code && value<=255);
            ((unsigned char *)&code)[n++] = (unsigned char)value;
            p=q;
        }
    }
    fclose(f);
    CHECK(n==sizeof code && code.header[3]==0 && code.header[4]==1 && code.header[5]==20);
    CHECK(code.p.n==3 && !code.p.barriers && code.p.prefix[39]==32);
}

// push_bytes for checked, resource-free programs with these two kinds.
// Give the control a hoisted constants pointer, checked ranges and typed loads.
static NOINLINE int interpret(const program *p, const sample *s, push *out) {
    memset(out,0,sizeof *out);
    float a = s->alpha / 65536.0f;
    for (u32 i=0;i<p->p.n;i++) {
        const source *r = p->p.src+i;
        for (u32 j=0;j<r->count;j++) {
            u32 *to = out->words + r->to/4+j;
            if (r->kind==1) *to = p->constants[r->from/4+j];
            else {
                if (!(s->flags&2)) return 0;
                u32 k = r->from/8+j;
                float v = (float)s->cur[k]/65536.0f;
                if (r->interpolate && (s->flags&1)) {
                    float u = (float)s->prev[k]/65536.0f;
                    v = u + (v-u)*a;
                }
                memcpy(to,&v,4);
            }
        }
    }
    return 1;
}
// One non-overlapping, interpolated fixed pair. Build in prepare, once per program slot.
// A plan outside this class retains the general interpreter.
static NOINLINE int prepare(const program *p, patch *q) {
    u32 end=0, pairs=0;
    memset(q,0,sizeof *q);
    for (u32 i=0;i<p->p.n;i++) {
        const source *r=p->p.src+i;
        if (r->to%4 || r->to<end || (u64)r->to+4ULL*r->count>32) return 0;
        end = r->to+4*r->count;
        if (r->kind==1 && !(r->from%4) && (u64)r->from+4ULL*r->count<=20)
            memcpy(q->base.words+r->to/4,p->constants+r->from/4,4*r->count);
        else if (r->kind==2 && r->count==2 && r->from==0 && r->interpolate==1) {
            pairs++;
            q->to = r->to/4;
        } else return 0;
    }
    return pairs==1;
}
static NOINLINE int apply(const patch *q, const sample *s, push *out) {
    if (!(s->flags&2)) return 0;
    *out = q->base;
    float a = s->alpha / 65536.0f;
    for (int i=0;i<2;i++) {
        float u = (float)s->prev[i]/65536.0f;
        float v = (float)s->cur[i]/65536.0f;
        float r = (s->flags&1) ? u + (v-u)*a : v;
        memcpy(out->words+q->to+i,&r,4);
    }
    return 1;
}
static void plain(void) { for(int i=0;i<frames;i++) interpret(&code,inputs+i,results+i); }
static void ready(void) { for(int i=0;i<frames;i++) apply(&op,inputs+i,results+i); }

void frame(void) {
    for (int edit=0;edit<=1;edit++) {
        fixture(edit ? "../../../../spec/vectors/frame/slice-color.hex" : "../../../../spec/vectors/frame/slice.hex");
        program overlap=code;
        overlap.p.src[1].to=4;
        CHECK(!prepare(&overlap,&op));
        CHECK(prepare(&code,&op));
        for (int i=0;i<=65536;i++) {
            sample s = {{(int64_t)draw(),(int64_t)draw()},{(int64_t)draw(),(int64_t)draw()},0,(u32)i};
            for (s.flags=0;s.flags<4;s.flags++) {
                push a,b;
                int ok = interpret(&code,&s,&a);
                CHECK(ok == apply(&op,&s,&b));
                CHECK(!ok || !memcmp(&a,&b,sizeof a));
            }
        }
        if (!edit) {
            for (int i=0;i<frames;i++) {
                inputs[i] = (sample){{i-2048,-i},{i-2047,-i-1},3,(u32)(draw()%65537)};
            }
            pair("push/pass",16,frames,plain,ready);
        }
    }
}
