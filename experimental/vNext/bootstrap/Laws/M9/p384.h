// FIPS 186-5 §6.4.2 with release.md §0's encodings. Public data only.
// NIST P-384 constants in the same representation as src/std/p384.puck, R = 2^384.
typedef word Num[6];
typedef struct { Num x, y, z; } Point;
static const Num p_words = {0x00000000ffffffff, 0xffffffff00000000, 0xfffffffffffffffe, 0xffffffffffffffff, 0xffffffffffffffff, 0xffffffffffffffff};
static const Num n_words = {0xecec196accc52973, 0x581a0db248b0a77a, 0xc7634d81f4372ddf, 0xffffffffffffffff, 0xffffffffffffffff, 0xffffffffffffffff};
static const Num p_r2 = {0xfffffffe00000001, 0x0000000200000000, 0xfffffffe00000000, 0x0000000200000000, 0x0000000000000001, 0x0000000000000000};
static const Num n_r2 = {0x2d319b2419b409a9, 0xff3d81e5df1aa419, 0xbc3e483afcb82947, 0xd40d49174aab1cc5, 0x3fb05b7a28266895, 0x0c84ee012b39bf21};
static const Num p_one = {0xffffffff00000001, 0x00000000ffffffff, 0x0000000000000001, 0x0000000000000000, 0x0000000000000000, 0x0000000000000000};
static const Num n_one = {0x1313e695333ad68d, 0xa7e5f24db74f5885, 0x389cb27e0bc8d220, 0x0000000000000000, 0x0000000000000000, 0x0000000000000000};
static const Num b_m = {0x081188719d412dcc, 0xf729add87a4c32ec, 0x77f2209b1920022e, 0xe3374bee94938ae2, 0xb62b21f41f022094, 0xcd08114b604fbff9};
static const Num gx_m = {0x3dd0756649c0b528, 0x20e378e2a0d6ce38, 0x879c3afc541b4d6e, 0x6454868459a30eff, 0x812ff723614ede2b, 0x4d3aadc2299e1513};
static const Num gy_m = {0x23043dad4b03a4fe, 0xa1bfa8bf7bb4a9ac, 0x8bade7562e83b050, 0xc6c3521968f4ffd9, 0xdd8002263969a840, 0x2b78abc25a15c5e9};
static const Num p_minus2 = {0x00000000fffffffd, 0xffffffff00000000, 0xfffffffffffffffe, 0xffffffffffffffff, 0xffffffffffffffff, 0xffffffffffffffff};
static const Num n_minus2 = {0xecec196accc52971, 0x581a0db248b0a77a, 0xc7634d81f4372ddf, 0xffffffffffffffff, 0xffffffffffffffff, 0xffffffffffffffff};
static const Num unit = {1, 0, 0, 0, 0, 0};
static const word pinv = 0x100000001, ninv = 0x6ed46089e88fdc45;

static void copy(Num dst, const Num src) {
    for (int i = 0; i < 6; ++i) dst[i] = src[i];
}

static int cmp(const Num a, const Num b) {
    for (int i = 5; i >= 0; --i)
        if (a[i] != b[i]) return a[i] > b[i] ? 1 : -1;
    return 0;
}

static int zero(const Num a) {
    word all = 0;
    for (int i = 0; i < 6; ++i) all |= a[i];
    return all == 0;
}

static word subtract(const Num a, const Num b, Num out) {
    word borrow = 0;
    for (int i = 0; i < 6; ++i) {
        wide v = (wide)a[i] - b[i] - borrow;
        out[i] = (word)v;
        borrow = v >> 127;
    }
    return borrow;
}

static void reduce(const Num a, word top, const Num m, Num out) {
    Num t;
    word borrow = subtract(a,m,t);
    copy(out, top || !borrow ? t : a);
}

// Coarsely integrated operand scanning (Koç, Acar and Kaliski, 1996).
static void mont(const Num a, const Num b, Num out, const Num m, word inv) {
    word t[7] = {0};
    for (int i = 0; i < 6; ++i) {
        word carry = 0;
        for (int j = 0; j < 6; ++j) {
            wide v = (wide)a[j]*b[i] + t[j] + carry;
            t[j] = (word)v;
            carry = v >> 64;
        }
        wide high = (wide)t[6] + carry;
        word q = t[0]*inv;
        carry = ((wide)q*m[0] + t[0]) >> 64;
        for (int j = 1; j < 6; ++j) {
            wide v = (wide)q*m[j] + t[j] + carry;
            t[j-1] = (word)v;
            carry = v >> 64;
        }
        high += carry;
        t[5] = (word)high;
        t[6] = high >> 64;
    }
    reduce(t,t[6],m,out);
}

void fmul(const Num a, const Num b, Num out) {
    mont(a,b,out,p_words,pinv);
}

static void fadd(const Num a, const Num b, Num out) {
    Num t;
    word carry = 0;
    for (int i = 0; i < 6; ++i) {
        wide v = (wide)a[i] + b[i] + carry;
        t[i] = (word)v;
        carry = v >> 64;
    }
    reduce(t,carry,p_words,out);
}

static void fsub(const Num a, const Num b, Num out) {
    if (subtract(a,b,out)) {
        word carry = 0;
        for (int i = 0; i < 6; ++i) {
            wide v = (wide)out[i] + p_words[i] + carry;
            out[i] = (word)v;
            carry = v >> 64;
        }
    }
}

static int bit(const Num a, int i) {
    return (a[i/64] >> (i%64)) & 1;
}

static void power(const Num a, const Num exp, Num out, const Num m, word inv, const Num one) {
    Num t;
    copy(t,one);
    for (int i = 383; i >= 0; --i) {
        mont(t,t,t,m,inv);
        if (bit(exp,i)) mont(t,a,t,m,inv);
    }
    copy(out,t);
}

// Explicit-Formulas Database, short Weierstrass, Jacobian a = -3, dbl-2001-b.
static void twice(const Point *p, Point *out) {
    Num delta, gamma, beta, alpha, u, v, x, y, z;
    fmul(p->z,p->z,delta);
    fmul(p->y,p->y,gamma);
    fmul(p->x,gamma,beta);
    fsub(p->x,delta,u);
    fadd(p->x,delta,v);
    fmul(u,v,alpha);
    fadd(alpha,alpha,u);
    fadd(u,alpha,alpha);
    fmul(alpha,alpha,x);
    fadd(beta,beta,u);
    fadd(u,u,u);
    fadd(u,u,v);
    fsub(x,v,x);
    fadd(p->y,p->z,z);
    fmul(z,z,z);
    fsub(z,gamma,z);
    fsub(z,delta,z);
    fsub(u,x,v);
    fmul(alpha,v,y);
    fmul(gamma,gamma,v);
    fadd(v,v,v);
    fadd(v,v,v);
    fadd(v,v,v);
    fsub(y,v,y);
    copy(out->x,x); copy(out->y,y); copy(out->z,z);
}

// add-2007-bl, with the exceptional cases handled separately.
static void combine(const Point *a, const Point *b, Point *out) {
    if (zero(a->z)) { *out = *b; return; }
    if (zero(b->z)) { *out = *a; return; }
    Num aa, bb, u1, u2, s1, s2, h, r, t, i, j, v, x, y, z;
    fmul(a->z,a->z,aa);
    fmul(b->z,b->z,bb);
    fmul(a->x,bb,u1);
    fmul(b->x,aa,u2);
    fmul(a->y,b->z,t); fmul(t,bb,s1);
    fmul(b->y,a->z,t); fmul(t,aa,s2);
    fsub(u2,u1,h);
    fsub(s2,s1,r); fadd(r,r,r);
    if (zero(h)) {
        if (zero(r)) twice(a,out);
        else {
            copy(out->x,p_one); copy(out->y,p_one);
            for (int k = 0; k < 6; ++k) out->z[k] = 0;
        }
        return;
    }
    fadd(h,h,i); fmul(i,i,i);
    fmul(h,i,j);
    fmul(u1,i,v);
    fmul(r,r,x); fsub(x,j,x); fsub(x,v,x); fsub(x,v,x);
    fsub(v,x,t); fmul(r,t,y);
    fmul(s1,j,t); fadd(t,t,t); fsub(y,t,y);
    fadd(a->z,b->z,z); fmul(z,z,z);
    fsub(z,aa,z); fsub(z,bb,z); fmul(z,h,z);
    copy(out->x,x); copy(out->y,y); copy(out->z,z);
}

static void decode(const uint8_t *p, Num a) {
    for (int i = 0; i < 6; ++i) a[5-i] = read64(p+8*i);
}

static int on_curve(const uint8_t *key) {
    Num x, y, lhs, rhs, t;
    if (*key != 4) return 0;
    decode(key+1,x); decode(key+49,y);
    if (cmp(x,p_words) >= 0 || cmp(y,p_words) >= 0) return 0;
    fmul(x,p_r2,x); fmul(y,p_r2,y);
    fmul(y,y,lhs);
    fmul(x,x,rhs); fmul(rhs,x,rhs);
    fadd(x,x,t); fadd(t,x,t);
    fsub(rhs,t,rhs); fadd(rhs,b_m,rhs);
    return cmp(lhs,rhs) == 0;
}

word verify(const uint8_t *msg, word n, const uint8_t *sig, const uint8_t *key) {
    Num r, s, half, e, w, u1, u2, z, x;
    decode(sig,r); decode(sig+48,s);
    for (int i = 0; i < 6; ++i)
        half[i] = (n_words[i] >> 1) | (i == 5 ? 0 : n_words[i+1] << 63);
    if (zero(r) || zero(s) || cmp(r,n_words) >= 0 || cmp(s,half) > 0 || !on_curve(key)) return 0;
    uint8_t digest[48];
    hash(msg,n,digest);
    decode(digest,e); reduce(e,0,n_words,e);
    mont(s,n_r2,w,n_words,ninv);
    power(w,n_minus2,w,n_words,ninv,n_one);
    mont(e,w,u1,n_words,ninv);
    mont(r,w,u2,n_words,ninv);

    // Shamir's trick, starting at infinity.
    Point g, q, both, acc = {0};
    copy(g.x,gx_m); copy(g.y,gy_m); copy(g.z,p_one);
    decode(key+1,q.x); decode(key+49,q.y);
    fmul(q.x,p_r2,q.x); fmul(q.y,p_r2,q.y); copy(q.z,p_one);
    combine(&g,&q,&both);
    copy(acc.x,p_one); copy(acc.y,p_one);
    for (int i = 383; i >= 0; --i) {
        twice(&acc,&acc);
        int a = bit(u1,i), b = bit(u2,i);
        if (a || b) combine(&acc,a ? (b ? &both : &g) : &q,&acc);
    }
    if (zero(acc.z)) return 0;
    power(acc.z,p_minus2,z,p_words,pinv,p_one);
    fmul(z,z,z); fmul(acc.x,z,x); fmul(x,unit,x);
    reduce(x,0,n_words,x);
    return cmp(x,r) == 0;
}
