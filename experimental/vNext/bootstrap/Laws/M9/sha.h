// FIPS 180-4 §§4–6. Standard constants also tabulated in src/std/sha{256,384}.puck.
static const uint32_t k256[64] = {
  0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
  0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
  0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
  0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
  0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
  0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
  0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
  0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2};
static const word k384[80] = {
  0x428a2f98d728ae22, 0x7137449123ef65cd, 0xb5c0fbcfec4d3b2f, 0xe9b5dba58189dbbc,
  0x3956c25bf348b538, 0x59f111f1b605d019, 0x923f82a4af194f9b, 0xab1c5ed5da6d8118,
  0xd807aa98a3030242, 0x12835b0145706fbe, 0x243185be4ee4b28c, 0x550c7dc3d5ffb4e2,
  0x72be5d74f27b896f, 0x80deb1fe3b1696b1, 0x9bdc06a725c71235, 0xc19bf174cf692694,
  0xe49b69c19ef14ad2, 0xefbe4786384f25e3, 0x0fc19dc68b8cd5b5, 0x240ca1cc77ac9c65,
  0x2de92c6f592b0275, 0x4a7484aa6ea6e483, 0x5cb0a9dcbd41fbd4, 0x76f988da831153b5,
  0x983e5152ee66dfab, 0xa831c66d2db43210, 0xb00327c898fb213f, 0xbf597fc7beef0ee4,
  0xc6e00bf33da88fc2, 0xd5a79147930aa725, 0x06ca6351e003826f, 0x142929670a0e6e70,
  0x27b70a8546d22ffc, 0x2e1b21385c26c926, 0x4d2c6dfc5ac42aed, 0x53380d139d95b3df,
  0x650a73548baf63de, 0x766a0abb3c77b2a8, 0x81c2c92e47edaee6, 0x92722c851482353b,
  0xa2bfe8a14cf10364, 0xa81a664bbc423001, 0xc24b8b70d0f89791, 0xc76c51a30654be30,
  0xd192e819d6ef5218, 0xd69906245565a910, 0xf40e35855771202a, 0x106aa07032bbd1b8,
  0x19a4c116b8d2d0c8, 0x1e376c085141ab53, 0x2748774cdf8eeb99, 0x34b0bcb5e19b48a8,
  0x391c0cb3c5c95a63, 0x4ed8aa4ae3418acb, 0x5b9cca4f7763e373, 0x682e6ff3d6b2b8a3,
  0x748f82ee5defb2fc, 0x78a5636f43172f60, 0x84c87814a1f0ab72, 0x8cc702081a6439ec,
  0x90befffa23631e28, 0xa4506cebde82bde9, 0xbef9a3f7b2c67915, 0xc67178f2e372532b,
  0xca273eceea26619c, 0xd186b8c721c0c207, 0xeada7dd6cde0eb1e, 0xf57d4f7fee6ed178,
  0x06f067aa72176fba, 0x0a637dc5a2c898a6, 0x113f9804bef90dae, 0x1b710b35131c471b,
  0x28db77f523047d84, 0x32caab7b40c72493, 0x3c9ebe0a15c9bebc, 0x431d67c49c100d4c,
  0x4cc5d4becb3e42b6, 0x597f299cfc657e2a, 0x5fcb6fab3ad6faec, 0x6c44198c4a475817
};

static word read64(const uint8_t *p) {
    word v;
    __builtin_memcpy(&v, p, 8);
    return __builtin_bswap64(v);
}

#define R32 __builtin_rotateright32
#define R64 __builtin_rotateright64

void by_word(uint32_t *s, const uint8_t *p, word count) {
    for (word block = 0; block < count && block < UINT32_MAX; ++block, p += 64) {
        uint32_t w[64];
        for (int i = 0; i < 16; ++i) {
            __builtin_memcpy(w+i, p+4*i, 4);
            w[i] = __builtin_bswap32(w[i]);
        }
        for (int i = 16; i < 64; ++i) {
            uint32_t x = w[i-15], y = w[i-2];
            w[i] = w[i-16] + (R32(x,7)^R32(x,18)^(x>>3)) + w[i-7] + (R32(y,17)^R32(y,19)^(y>>10));
        }
        uint32_t a=s[0], b=s[1], c=s[2], d=s[3], e=s[4], f=s[5], g=s[6], h=s[7];
        for (int i = 0; i < 64; ++i) {
            uint32_t t = h + (R32(e,6)^R32(e,11)^R32(e,25)) + ((e&f)^(~e&g)) + k256[i] + w[i];
            uint32_t u = (R32(a,2)^R32(a,13)^R32(a,22)) + ((a&b)^(a&c)^(b&c));
            h=g; g=f; f=e; e=d+t; d=c; c=b; b=a; a=t+u;
        }
        s[0]+=a; s[1]+=b; s[2]+=c; s[3]+=d; s[4]+=e; s[5]+=f; s[6]+=g; s[7]+=h;
    }
}

// Gulley et al., Intel SHA Extensions (2013). Only entered after CPUID. Four schedule words per step.
__attribute__((target("sha")))
void by_instruction(uint32_t *s, const uint8_t *p, word count) {
    __m128i a = _mm_set_epi32(s[0],s[1],s[4],s[5]), b = _mm_set_epi32(s[2],s[3],s[6],s[7]);
    const __m128i rev = _mm_set_epi8(12,13,14,15,8,9,10,11,4,5,6,7,0,1,2,3);
    for (word block = 0; block < count && block < UINT32_MAX; ++block, p += 64) {
        __m128i x = a, y = b;
        __m128i w0 = _mm_shuffle_epi8(_mm_loadu_si128((const __m128i *)p), rev);
        __m128i w1 = _mm_shuffle_epi8(_mm_loadu_si128((const __m128i *)(p+16)), rev);
        __m128i w2 = _mm_shuffle_epi8(_mm_loadu_si128((const __m128i *)(p+32)), rev);
        __m128i w3 = _mm_shuffle_epi8(_mm_loadu_si128((const __m128i *)(p+48)), rev);
        for (int i = 0; i < 16; ++i) {
            __m128i wk = _mm_add_epi32(w0, _mm_loadu_si128((const __m128i *)(k256+4*i)));
            b = _mm_sha256rnds2_epu32(b,a,wk);
            a = _mm_sha256rnds2_epu32(a,b,_mm_shuffle_epi32(wk,0xee));
            __m128i next = _mm_sha256msg2_epu32(_mm_add_epi32(_mm_sha256msg1_epu32(w0,w1),
                _mm_alignr_epi8(w3,w2,4)),w3);
            w0=w1; w1=w2; w2=w3; w3=next;
        }
        a = _mm_add_epi32(a,x);
        b = _mm_add_epi32(b,y);
    }
    a = _mm_shuffle_epi32(a,0x1b);
    b = _mm_shuffle_epi32(b,0x1b);
    _mm_storeu_si128((__m128i *)s, _mm_unpacklo_epi64(a,b));
    _mm_storeu_si128((__m128i *)(s+4), _mm_unpackhi_epi64(a,b));
}

static void compress(word *s, const uint8_t *p) {
    word w[80];
    for (int i = 0; i < 16; ++i) w[i] = read64(p+8*i);
    for (int i = 16; i < 80; ++i) {
        word x = w[i-15], y = w[i-2];
        w[i] = w[i-16] + (R64(x,1)^R64(x,8)^(x>>7)) + w[i-7] + (R64(y,19)^R64(y,61)^(y>>6));
    }
    word a=s[0], b=s[1], c=s[2], d=s[3], e=s[4], f=s[5], g=s[6], h=s[7];
    for (int i = 0; i < 80; ++i) {
        word t = h + (R64(e,14)^R64(e,18)^R64(e,41)) + ((e&f)^(~e&g)) + k384[i] + w[i];
        word u = (R64(a,28)^R64(a,34)^R64(a,39)) + ((a&b)^(a&c)^(b&c));
        h=g; g=f; f=e; e=d+t; d=c; c=b; b=a; a=t+u;
    }
    s[0]+=a; s[1]+=b; s[2]+=c; s[3]+=d; s[4]+=e; s[5]+=f; s[6]+=g; s[7]+=h;
}

void hash(const uint8_t *p, word n, uint8_t *out) {
    word s[8] = {0xcbbb9d5dc1059ed8, 0x629a292a367cd507, 0x9159015a3070dd17, 0x152fecd8f70e5939, 0x67332667ffc00b31, 0x8eb44a8768581511, 0xdb0c2e0d64f98fa7, 0x47b5481dbefa4fa4};
    for (word i = 0; i < n/128; ++i, p += 128) compress(s,p);
    uint8_t tail[256] = {0};
    unsigned used = n%128, end = used < 112 ? 128 : 256;
    for (unsigned i = 0; i < used; ++i) tail[i] = p[i];
    tail[used] = 128;
    word high = __builtin_bswap64(n>>61), bits = __builtin_bswap64(n*8);
    __builtin_memcpy(tail+end-16,&high,8);
    __builtin_memcpy(tail+end-8,&bits,8);
    compress(s,tail);
    if (end == 256) compress(s,tail+128);
    for (int i = 0; i < 6; ++i) {
        word v = __builtin_bswap64(s[i]);
        __builtin_memcpy(out+8*i,&v,8);
    }
}
