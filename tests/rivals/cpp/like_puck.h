// The algorithms of Puck's library in C++, so that compiler stands beside compiler: CRC-32 as in
// src/std/hashing/crcs.puck and the big integers as in src/std/maths/bigintegers.puck and src/std/text/asciiwords.puck,
// with the same steps, block sizes and thresholds. Why each step is right is written there. Where Puck uses an
// instruction that C++ has no operator for, an intrinsic stands here. Room on the stack is cleared only where the
// algorithm needs it.
#pragma once

#include <immintrin.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <cstring>

namespace like_puck {

using u8 = std::uint8_t;
using u32 = std::uint32_t;
using u64 = std::uint64_t;
using u128 = unsigned __int128;

// ---- CRC-32: 64 bytes at a time by carry-less products, the rest by eight tables

constexpr u64 ieee = 0xEDB88320;

constexpr u64 reached(u64 byte, u32 zeros) {
    u64 crc = byte;
    for (u32 i = 0; i < 8 * zeros + 8; ++i) crc = (crc >> 1) ^ (crc & 1 ? ieee : 0);
    return crc;
}

constexpr auto rows = [] {
    std::array<std::array<u64, 256>, 8> all{};
    for (u32 k = 0; k < 8; ++k)
        for (u32 i = 0; i < 256; ++i) all[k][i] = reached(i, k);
    return all;
}();

// The remainder of x^n as a word whose lowest bit is that of x^63.
constexpr u64 power(u32 n) {
    u64 v = u64(1) << 63;
    const u64 past = u64(1) << 31;
    for (u32 i = 0; i < n; ++i) {
        const bool is_past = v & (past << 1);
        v >>= 1;
        if (is_past) v ^= past | (ieee << 32);
    }
    return v;
}

struct Fold {
    u64 first, second;
};
constexpr Fold fold_by(u32 by) { return {power(by + 63), power(by - 1)}; }
constexpr u32 far_bits = 512, near_bits = 128;
constexpr Fold ieee_far = fold_by(far_bits), ieee_near = fold_by(near_bits);
constexpr u64 stride = far_bits / 8;

static inline __m128i load_16(const u8* at) { return _mm_loadu_si128(reinterpret_cast<const __m128i*>(at)); }

static inline __m128i moved(__m128i x, __m128i by) {
    return _mm_xor_si128(_mm_clmulepi64_si128(x, by, 0x00), _mm_clmulepi64_si128(x, by, 0x11));
}

static u64 by_rows(u64 crc, const u8* data, u64 length) {
    const u64 whole = length / 8;
    for (u64 k = 0; k < whole; ++k) {
        u64 x;
        std::memcpy(&x, data + k * 8, 8);
        x ^= crc;
        crc = rows[7][x & 0xFF] ^ rows[6][(x >> 8) & 0xFF] ^ rows[5][(x >> 16) & 0xFF] ^ rows[4][(x >> 24) & 0xFF] ^
              rows[3][(x >> 32) & 0xFF] ^ rows[2][(x >> 40) & 0xFF] ^ rows[1][(x >> 48) & 0xFF] ^ rows[0][x >> 56];
    }
    for (u64 i = whole * 8; i < length; ++i) crc = (crc >> 8) ^ rows[0][(crc ^ data[i]) & 0xFF];
    return crc;
}

static u32 crc32_of(const u8* data, u64 length) {
    const u64 ones = 0xFFFFFFFF;
    if (length < 2 * stride) return u32(by_rows(ones, data, length) ^ ones);
    const __m128i far = _mm_set_epi64x((long long)ieee_far.second, (long long)ieee_far.first);
    const __m128i near = _mm_set_epi64x((long long)ieee_near.second, (long long)ieee_near.first);
    __m128i a = _mm_xor_si128(load_16(data), _mm_cvtsi64_si128((long long)ones));
    __m128i b = load_16(data + 16);
    __m128i c = load_16(data + 32);
    __m128i d = load_16(data + 48);
    data += stride;
    length -= stride;
    while (length >= stride) {
        a = _mm_xor_si128(moved(a, far), load_16(data));
        b = _mm_xor_si128(moved(b, far), load_16(data + 16));
        c = _mm_xor_si128(moved(c, far), load_16(data + 32));
        d = _mm_xor_si128(moved(d, far), load_16(data + 48));
        data += stride;
        length -= stride;
    }
    b = _mm_xor_si128(b, moved(a, near));
    c = _mm_xor_si128(c, moved(b, near));
    d = _mm_xor_si128(d, moved(c, near));
    u8 last[16];
    _mm_storeu_si128(reinterpret_cast<__m128i*>(last), d);
    return u32(by_rows(by_rows(0, last, 16), data, length) ^ ones);
}

// ---- Big integers: words and rows

constexpr u64 most_words = 256, block = 4, wide_block = 6;
constexpr u64 digits = 19, tens = 10000000000000000000u, top_bit = u64(1) << 63;

using Carry = unsigned char;

static inline u64 add_carry(u64 a, u64 b, Carry& carry) {
    unsigned long long sum;
    carry = _addcarry_u64(carry, a, b, &sum);
    return sum;
}

static inline u64 sub_borrow(u64 a, u64 b, Carry& borrow) {
    unsigned long long difference;
    borrow = _subborrow_u64(borrow, a, b, &difference);
    return difference;
}

static inline u128 pair(u64 high, u64 low) { return u128(high) << 64 | low; }
static inline u64 upper(u128 of) { return u64(of >> 64); }
static inline u64 sat(u64 a, u64 b) { return a > b ? a - b : 0; }
static inline u64 shifted_left(u64 high, u64 low, u64 by) { return (high << by) | ((low >> 1) >> (63 - by)); }

static u64 significant(const u64* a, u64 n) {
    while (n > 0 && a[n - 1] == 0) --n;
    return n;
}

static bool is_clear(const u64* of, u64 n, u64 from) {
    for (u64 i = from; i < n; ++i)
        if (of[i] != 0) return false;
    return true;
}

static int compare(const u64* a, u64 an, const u64* b, u64 bn) {
    const u64 both = std::min(an, bn);
    if (an != bn) {
        if (!is_clear(a, an, both)) return 1;
        if (!is_clear(b, bn, both)) return -1;
    }
    const u64 blocks = both / block;
    for (u64 k = 0; k < both % block; ++k) {
        const u64 p = a[both - 1 - k], q = b[both - 1 - k];
        if (p != q) return p < q ? -1 : 1;
    }
    for (u64 k = blocks; k-- > 0;) {
        const u64 *x = a + k * block, *y = b + k * block;
        if (std::memcmp(x, y, block * sizeof(u64)) == 0) continue;
        for (u64 i = block; i-- > 0;)
            if (x[i] != y[i]) return x[i] < y[i] ? -1 : 1;
    }
    return 0;
}

static Carry add_blocks(u64* to, const u64* a, const u64* b, u64 n) {
    Carry carry = 0;
    for (u64 k = 0; k < n / block; ++k) {
        const u64 *x = a + k * block, *y = b + k * block;
        u64* z = to + k * block;
        const u64 s0 = add_carry(x[0], y[0], carry);
        const u64 s1 = add_carry(x[1], y[1], carry);
        const u64 s2 = add_carry(x[2], y[2], carry);
        const u64 s3 = add_carry(x[3], y[3], carry);
        z[0] = s0;
        z[1] = s1;
        z[2] = s2;
        z[3] = s3;
    }
    return carry;
}

static Carry subtract_blocks(u64* to, const u64* a, const u64* b, u64 n) {
    Carry borrow = 0;
    for (u64 k = 0; k < n / block; ++k) {
        const u64 *x = a + k * block, *y = b + k * block;
        u64* z = to + k * block;
        const u64 s0 = sub_borrow(x[0], y[0], borrow);
        const u64 s1 = sub_borrow(x[1], y[1], borrow);
        const u64 s2 = sub_borrow(x[2], y[2], borrow);
        const u64 s3 = sub_borrow(x[3], y[3], borrow);
        z[0] = s0;
        z[1] = s1;
        z[2] = s2;
        z[3] = s3;
    }
    return borrow;
}

static bool add(const u64* a, u64 an, const u64* b, u64 bn, u64* out, u64 n) {
    if (an == 1 && bn == 1 && n > 1) {
        Carry carry = 0;
        out[0] = add_carry(a[0], b[0], carry);
        out[1] = carry;
        for (u64 i = 2; i < n; ++i) out[i] = 0;
        return true;
    }
    const u64 both = std::min({an, bn, n});
    const u64 whole = both / block * block;
    Carry carry = whole > 0 ? add_blocks(out, a, b, whole) : Carry(0);
    for (u64 i = whole; i < both; ++i) out[i] = add_carry(a[i], b[i], carry);
    const u64* longer = an < bn ? b : a;
    const u64 more = std::max(an, bn);
    for (u64 i = both; i < std::min(more, n); ++i) out[i] = add_carry(longer[i], 0, carry);
    if (more < n) {
        out[more] = carry;
        for (u64 i = more + 1; i < n; ++i) out[i] = 0;
        return true;
    }
    return !carry && is_clear(a, an, n) && is_clear(b, bn, n);
}

static bool subtract(const u64* a, u64 an, const u64* b, u64 bn, u64* out, u64 n) {
    if (an == 1 && bn == 1 && n > 0) {
        Carry borrow = 0;
        out[0] = sub_borrow(a[0], b[0], borrow);
        for (u64 i = 1; i < n; ++i) out[i] = borrow ? ~u64(0) : 0;
        return !borrow;
    }
    const u64 both = std::min({an, bn, n});
    const u64 whole = both / block * block;
    Carry borrow = whole > 0 ? subtract_blocks(out, a, b, whole) : Carry(0);
    for (u64 i = whole; i < both; ++i) out[i] = sub_borrow(a[i], b[i], borrow);
    const u64 more = std::max(an, bn);
    bool fits = true;
    for (u64 i = both; i < more; ++i) {
        const u64 s = sub_borrow(i < an ? a[i] : 0, i < bn ? b[i] : 0, borrow);
        if (i < n)
            out[i] = s;
        else if (s != 0)
            fits = false;
    }
    for (u64 i = more; i < n; ++i) out[i] = borrow ? ~u64(0) : 0;
    return !borrow && fits;
}

struct Products {
    u64 w0, w1, w2, w3, over;
};

static inline Products products(const u64* of, u64 by, u64 plus) {
    const u128 p0 = u128(by) * of[0];
    const u128 p1 = u128(by) * of[1];
    const u128 p2 = u128(by) * of[2];
    const u128 p3 = u128(by) * of[3];
    Carry carry = 0;
    Products p;
    p.w0 = add_carry(u64(p0), plus, carry);
    p.w1 = add_carry(u64(p1), upper(p0), carry);
    p.w2 = add_carry(u64(p2), upper(p1), carry);
    p.w3 = add_carry(u64(p3), upper(p2), carry);
    p.over = add_carry(upper(p3), 0, carry);
    return p;
}

// Writes of * by + plus to [to], which may be [of], and returns the word above.
static u64 multiply_row(u64* to, const u64* of, u64 n, u64 by, u64 plus) {
    u64 over = plus;
    for (u64 k = 0; k < n / block; ++k) {
        const Products p = products(of + k * block, by, over);
        u64* r = to + k * block;
        r[0] = p.w0;
        r[1] = p.w1;
        r[2] = p.w2;
        r[3] = p.w3;
        over = p.over;
    }
    for (u64 i = n / block * block; i < n; ++i) {
        const u128 part = u128(by) * of[i] + over;
        to[i] = u64(part);
        over = upper(part);
    }
    return over;
}

static u64 add_row(u64* to, const u64* of, u64 n, u64 by) {
    u64 over = 0;
    for (u64 k = 0; k < n / block; ++k) {
        const u64* p = of + k * block;
        u64* r = to + k * block;
        const u128 p0 = u128(by) * p[0];
        const u128 p1 = u128(by) * p[1];
        const u128 p2 = u128(by) * p[2];
        const u128 p3 = u128(by) * p[3];
        Carry low = 0, high = 0;
        const u64 s0 = add_carry(u64(p0), r[0], low);
        const u64 s1 = add_carry(u64(p1), r[1], low);
        const u64 s2 = add_carry(u64(p2), r[2], low);
        const u64 s3 = add_carry(u64(p3), r[3], low);
        const u64 s4 = add_carry(upper(p3), 0, low);
        const u64 t0 = add_carry(s0, over, high);
        const u64 t1 = add_carry(s1, upper(p0), high);
        const u64 t2 = add_carry(s2, upper(p1), high);
        const u64 t3 = add_carry(s3, upper(p2), high);
        over = add_carry(s4, 0, high);
        r[0] = t0;
        r[1] = t1;
        r[2] = t2;
        r[3] = t3;
    }
    for (u64 i = n / block * block; i < n; ++i) {
        const u128 part = u128(by) * of[i] + to[i] + over;
        to[i] = u64(part);
        over = upper(part);
    }
    return over;
}

static u64 subtract_row(u64* to, const u64* of, u64 n, u64 by) {
    u64 over = 0;
    for (u64 k = 0; k < n / block; ++k) {
        const Products p = products(of + k * block, by, over);
        u64* r = to + k * block;
        Carry borrow = 0;
        const u64 t0 = sub_borrow(r[0], p.w0, borrow);
        const u64 t1 = sub_borrow(r[1], p.w1, borrow);
        const u64 t2 = sub_borrow(r[2], p.w2, borrow);
        const u64 t3 = sub_borrow(r[3], p.w3, borrow);
        r[0] = t0;
        r[1] = t1;
        r[2] = t2;
        r[3] = t3;
        over = add_carry(p.over, 0, borrow);
    }
    for (u64 i = n / block * block; i < n; ++i) {
        const u128 part = u128(by) * of[i] + over;
        Carry borrow = 0;
        to[i] = sub_borrow(to[i], u64(part), borrow);
        over = add_carry(upper(part), 0, borrow);
    }
    return over;
}

// ---- The product: rows four or six at a time, and halves of Karatsuba from [least_halved] words on

// The lowest word of a sum that is done, and the words above it, to which [Rows] more products are added.
template <u64 Rows> struct Window {
    u64 done;
    u64 w[Rows];
};

template <u64 Rows> static inline Window<Rows> moved(const Window<Rows>& w, const u64* x, u64 by, u64 plus) {
    u64 a[Rows + 1], high[Rows];
    Carry low_carry = 0;
#pragma clang loop unroll(full)
    for (u64 i = 0; i < Rows; ++i) {
        const u128 p = u128(by) * x[i];
        a[i] = add_carry(w.w[i], u64(p), low_carry);
        high[i] = upper(p);
    }
    a[Rows] = add_carry(high[Rows - 1], 0, low_carry);
    Window<Rows> next;
    Carry high_carry = 0;
    next.done = add_carry(a[0], plus, high_carry);
#pragma clang loop unroll(full)
    for (u64 i = 1; i < Rows; ++i) next.w[i - 1] = add_carry(a[i], high[i - 1], high_carry);
    next.w[Rows - 1] = add_carry(a[Rows], 0, high_carry);
    return next;
}

// Writes of * x to [to], plus what stands there if it [keeps] that, and the words above to [over].
template <u64 Rows, bool keeps> static void strip(u64* to, const u64* of, u64 n, const u64* x, u64* over) {
    Window<Rows> w{};
    for (u64 k = 0; k < n / block; ++k) {
        const u64* y = of + k * block;
        u64* z = to + k * block;
        w = moved<Rows>(w, x, y[0], keeps ? z[0] : 0);
        z[0] = w.done;
        w = moved<Rows>(w, x, y[1], keeps ? z[1] : 0);
        z[1] = w.done;
        w = moved<Rows>(w, x, y[2], keeps ? z[2] : 0);
        z[2] = w.done;
        w = moved<Rows>(w, x, y[3], keeps ? z[3] : 0);
        z[3] = w.done;
    }
    for (u64 i = n / block * block; i < n; ++i) {
        w = moved<Rows>(w, x, of[i], keeps ? to[i] : 0);
        to[i] = w.done;
    }
    if (over)
        for (u64 i = 0; i < Rows; ++i) over[i] = w.w[i];
}

static void multiply_plainly(const u64* x, u64 rows_of_x, const u64* y, u64 wide, u64* out) {
    const u64 n = rows_of_x;
    if (n == 0) {
        for (u64 i = 0; i < wide; ++i) out[i] = 0;
        return;
    }
    if (n < block) {
        out[wide] = multiply_row(out, y, wide, x[0], 0);
        for (u64 i = 1; i < n; ++i) out[i + wide] = add_row(out + i, y, wide, x[i]);
        return;
    }
    u64 done = block;
    if (n >= wide_block && n / 2 != block) {
        strip<wide_block, false>(out, y, wide, x, out + wide);
        done = wide_block;
    } else {
        strip<block, false>(out, y, wide, x, out + wide);
    }
    while (done + block <= n) {
        u64* to = out + done;
        if (done + wide_block <= n && (n - done) / 2 != block) {
            strip<wide_block, true>(to, y, wide, x + done, to + wide);
            done += wide_block;
        } else {
            strip<block, true>(to, y, wide, x + done, to + wide);
            done += block;
        }
    }
    for (u64 i = done; i < n; ++i) out[i + wide] = add_row(out + i, y, wide, x[i]);
}

constexpr u64 least_halved = 32;
constexpr u32 most_halvings = 5;

static u64 half_of(u64 wide) { return (wide + 2 * block - 1) / (2 * block) * block; }

static bool write_distance(u64* to, u64 n, const u64* a, u64 an, const u64* b, u64 bn) {
    const bool is_less = compare(a, an, b, bn) < 0;
    if (is_less)
        subtract(b, bn, a, an, to, n);
    else
        subtract(a, an, b, bn, to, n);
    return is_less;
}

// Adds [by], or subtracts 1 if [by] has only ones, from the word at [from] on.
static void nudge(u64* to, u64 n, u64 from, u64 by) {
    const bool is_less = by == ~u64(0);
    u64 more = by;
    for (u64 i = from; i < n; ++i) {
        Carry carry = 0;
        to[i] = add_carry(to[i], more, carry);
        if (bool(carry) == is_less) return;
        if (!is_less) more = 1;
    }
}

static void join(u64* out, u64 n, const u64* middle, u64 h, bool takes) {
    u64 *second = out + h, *third = out + 2 * h;
    const u64 both = add_blocks(third, second, third, h);
    const u64 low = add_blocks(second, third, out, h);
    const u64 high = add(third, h, out + 3 * h, n - 3 * h, third, h) ? 0 : 1;
    const Carry more = takes ? subtract_blocks(second, second, middle, 2 * h) : add_blocks(second, second, middle, 2 * h);
    nudge(out, n, 2 * h, both + low);
    nudge(out, n, 3 * h, both + high + (!more ? 0 : takes ? ~u64(0) : 1));
}

static void multiply_halves(const u64* x, u64 xn, const u64* y, u64 yn, u64* out, u64* room, u64 room_n, u32 left) {
    const u64 h = half_of(yn);
    if (left == 0 || xn < least_halved || xn + yn < 3 * h || xn < h || room_n < 2 * h) {
        multiply_plainly(x, xn, y, yn, out);
        return;
    }
    u64* more = room + 2 * h;
    const u64 more_n = room_n - 2 * h;
    const bool is_less = write_distance(out, h, x, h, x + h, xn - h);
    const bool other = write_distance(out + h, h, y, h, y + h, yn - h);
    multiply_halves(out, h, out + h, h, room, more, more_n, left - 1);
    multiply_halves(x, h, y, h, out, more, more_n, left - 1);
    multiply_halves(x + h, xn - h, y + h, yn - h, out + 2 * h, more, more_n, left - 1);
    join(out, xn + yn, room, h, is_less == other);
}

// Writes a * b to [out], which has room for as many words as both have.
static bool multiply(const u64* a, u64 an, const u64* b, u64 bn, u64* out, u64 n) {
    if (n > most_words || an + bn > n) return false;
    an = significant(a, an);
    bn = significant(b, bn);
    const u64 *x = an <= bn ? a : b, *y = an <= bn ? b : a;
    const u64 xn = std::min(an, bn), yn = std::max(an, bn);
    if (xn == 1 && yn == 1 && n > 1) {
        const u128 product = u128(x[0]) * y[0];
        out[0] = u64(product);
        out[1] = upper(product);
        for (u64 i = 2; i < n; ++i) out[i] = 0;
        return true;
    }
    if (xn > 0 && yn == 2 && n > 3) {
        const u64 x1 = xn > 1 ? x[1] : 0;
        const u128 p = u128(x[0]) * y[0], q = u128(x[0]) * y[1], r = u128(x1) * y[0], s = u128(x1) * y[1];
        Carry first = 0, second = 0;
        const u64 a1 = add_carry(upper(p), u64(q), first);
        const u64 a2 = add_carry(upper(q), u64(s), first);
        const u64 a3 = add_carry(upper(s), 0, first);
        out[0] = u64(p);
        out[1] = add_carry(a1, u64(r), second);
        out[2] = add_carry(a2, upper(r), second);
        out[3] = add_carry(a3, 0, second);
        for (u64 i = 4; i < n; ++i) out[i] = 0;
        return true;
    }
    if (xn < block && yn <= block) {
        for (u64 i = 0; i < n; ++i) out[i] = 0;
        for (u64 i = 0; i < xn; ++i) {
            u64 over = 0;
            for (u64 j = 0; j < yn; ++j) {
                const u128 part = u128(x[i]) * y[j] + out[i + j] + over;
                out[i + j] = u64(part);
                over = upper(part);
            }
            out[i + yn] = over;
        }
        return true;
    }
    for (u64 i = xn + yn; i < n; ++i) out[i] = 0;
    if (xn < least_halved) {
        multiply_plainly(x, xn, y, yn, out);
    } else {
        u64 room[2 * most_words];
        multiply_halves(x, xn, y, yn, out, room, 2 * most_words, most_halvings);
    }
    return true;
}

// ---- The quotient: algorithm D with the reciprocals of Möller and Granlund

static u64 divide_two(u64 high, u64 low, u64 by) {
    u64 quotient, rest;
    asm("divq %4" : "=a"(quotient), "=d"(rest) : "a"(low), "d"(high), "rm"(by) : "cc");
    return quotient;
}

static u64 reciprocal(u64 d) { return divide_two(~d, ~u64(0), d); }

static u64 reciprocal_of_two(u64 d1, u64 d0) {
    u64 v = reciprocal(d1);
    u64 p = d1 * v + d0;
    if (p < d0) {
        --v;
        if (p >= d1) {
            --v;
            p -= d1;
        }
        p -= d1;
    }
    const u128 t = u128(v) * d0;
    p += upper(t);
    if (p < upper(t)) {
        --v;
        if (pair(p, u64(t)) >= pair(d1, d0)) --v;
    }
    return v;
}

static inline u64 guessed(u64 n2, u64 n1, u64 n0, u64 d1, u64 d0, u64 v) {
    const u128 d = pair(d1, d0);
    const u128 guess = u128(v) * n2 + pair(n2, n1);
    const u64 below = u64(guess), q = upper(guess);
    const u64 r1 = n1 - q * d1;
    const u128 r = pair(r1, n0) - u128(d0) * q - d;
    const bool over = upper(r) >= below;
    const u64 q1 = over ? q : q + 1;
    const u128 r2 = over ? r + d : r;
    return r2 >= d ? q1 + 1 : q1;
}

// Divides by a number of two words or more, as every divisor here is. Returns false for a shorter one.
static bool divide(const u64* n, u64 un, const u64* by, u64 dn, u64* quotient, u64 qn, u64* remainder, u64 rn) {
    un = significant(n, un);
    dn = significant(by, dn);
    if (dn < 2 || qn > most_words || rn > most_words || rn < un) return false;
    if (un >= dn && qn < un - dn + 1) return false;
    for (u64 i = 0; i < un; ++i) remainder[i] = n[i];
    const u64 first = un < dn ? 0 : un - dn + 1;
    for (u64 i = first; i < qn; ++i) quotient[i] = 0;
    if (first == 0) {
        for (u64 i = un; i < rn; ++i) remainder[i] = 0;
        return true;
    }
    const u64 shift = u64(std::countl_zero(by[dn - 1]));
    const u64 d0 = shifted_left(by[dn - 2], dn > 2 ? by[dn - 3] : 0, shift);
    const u64 d1 = shifted_left(by[dn - 1], by[dn - 2], shift);
    const u64 v = reciprocal_of_two(d1, d0);
    u64 u3 = 0;
    for (u64 j = first; j-- > 0;) {
        u64* rest = remainder + j;
        const u64 u2 = rest[dn - 1], u1 = rest[dn - 2], u0 = dn > 2 ? rest[dn - 3] : 0;
        const u64 n2 = shifted_left(u3, u2, shift), n1 = shifted_left(u2, u1, shift);
        u64 guess = ~u64(0);
        if (n2 < d1 || (n2 == d1 && n1 < d0)) guess = guessed(n2, n1, shifted_left(u1, u0, shift), d1, d0, v);
        if (subtract_row(rest, by, dn, guess) > u3) {
            --guess;
            add(rest, dn, by, dn, rest, dn);
        }
        quotient[j] = guess;
        u3 = rest[dn - 1];
    }
    for (u64 i = dn; i < rn; ++i) remainder[i] = 0;
    return true;
}

// ---- Decimal digits: long numbers in halves, by products alone

constexpr u64 leaf = 8, longest_fraction = 64, longest_power = 32;

// 2^(128 m) / 10^(19 m), rounded up, for m groups of 19 digits.
static const u64 inverse_4[5] = {
    0x51959A92C83877B, 0xF953486D99661175, 0x808E40E8D5B3E69B, 0x94470938FA89BCEF, 0xB,
};
static const u64 inverse_8[9] = {
    0x773D598982FC59FC, 0xC9F055D5FF68E7DC, 0xC119629280D32A96, 0xDD01CDF2023B2E8B, 0xF1CA29781A552F98,
    0x48FA82AAA3716A6C, 0x6742CE95F5F36A4, 0x13FD0145877585BD, 0x86,
};
static const u64 inverse_16[17] = {
    0x9535088442AD51CA, 0xB3AD76FCC2CA5DE5, 0xDC5D451223069229, 0x2603323AF4484ED2, 0xB0EFABEE30182D14,
    0xA250B32006A1A8ED, 0x1210DD5B4C8C4784, 0x85762416B3F296E9, 0xA1E0613CCEB9B839, 0x49320346E36A59A,
    0x95548922AFE77963, 0x9A3A0659FE091382, 0xCCCA6F0B8B6824BB, 0x5FD5037CA4AD52DC, 0x6045BF8E858A42AD,
    0xEE6CDD05A492CFF8, 0x4638,
};
static const u64 inverse_32[33] = {
    0x1C5F596764AE253D, 0xDDD9EB5C8F8B5BF4, 0x7785E0951CA07FEB, 0x8E648A5AB0512C8B, 0x3328DC95ADA4B63F,
    0xDBFC1C5271DBE197, 0xE37681C93347A8F7, 0x43B130A5C0877C80, 0x8A60DFA26ABDB0CB, 0x836A9E58BA138E7,
    0xB2ED98B089039521, 0x9AAAC1BFC2D8096, 0xA723753A051DC2AD, 0xE243679662DA210B, 0x8947D4D0FAE23AD1,
    0x89B06ACE92A0A9D4, 0xB00B7213300DC8FB, 0x29BE7F02106DC80D, 0xAAD0C8AD7635763D, 0x3A97D1D3A6404CF7,
    0x6F2A2B664DF06789, 0xE87B444CA0BD5C43, 0x74351B2BD37CA24B, 0x298AA1DEFE2F5AD7, 0x11C147FF3ED20092,
    0xFEECA5AA38CE219A, 0xD5307EDFB5986FB7, 0x3E97A575937B16B4, 0xFD99D52F065DE997, 0x8AE20AEF496B0594,
    0xE2740EFCF49214AF, 0xB68E61BA038D6626, 0x13432F0C,
};
static const u64 inverse_64[65] = {
    0x42021145189DAB01, 0xD03C29E1CBC24554, 0x9A322D61B0E82F24, 0x4F4DA04FF5C3B8A6, 0x1A661132B57CD4C5,
    0x8B8574EC081E8B68, 0x69389F0BAA59BE24, 0xA550B82FF5FCD167, 0x58512ACF76AAB93, 0x654695BA4809802B,
    0x46B387B40137239C, 0x509D3D14DB569D8E, 0xBFB6E8E6A8871D06, 0x3D66403674AFBAA4, 0xC23242736EA6C814,
    0xA023F745BFCAD942, 0x9FB652513B9EA1B1, 0x4B0FB27F6CF21B77, 0xB209C33DF4D2DEDE, 0x9B6BB94E12FCE798,
    0xA096ADF6EE3B4481, 0xADE90D9418855B07, 0x827FF9BF0394B85C, 0xE8F027972B7C0858, 0x92751AE5192C4C43,
    0xA4261F6574A2BB93, 0xE7336001C7EBF2B7, 0x445A451DC0A25CCE, 0xAABA44B694A1E225, 0xF53264595DFF3233,
    0xB59007ED55DAD652, 0xCFFB9F1457294183, 0x4D739419BA1661F9, 0xFBFE9AA58EB98198, 0xD420890FC9956DAB,
    0x5824970233B1D17C, 0x96CA41330B81DE4F, 0xF630FD1AFCD63154, 0xACBB6C042AFD4926, 0x53D9D49CDD60DBE7,
    0xA7E3CEC50ACA937A, 0x32C78C616CDC035, 0x71A34ABF7FBA99E7, 0xF3B2B59C9D2E2CDE, 0x29A829582153F737,
    0xDE17607242FB0AB6, 0x7834464A078B1A9F, 0x5EEE872159D7137, 0xCCA14218EF52CB19, 0x11E7B3A60A0646FA,
    0xCE22CCBE3CCE329, 0xDF5E02A318523713, 0xDD04096A1280B94, 0xD2D3DBC785890BF6, 0x96570F0492BA772D,
    0xC656462EE77BE79A, 0x92F129B2B10908A, 0x6F845859ECF521EC, 0xDE0F405A0CB3ACDE, 0x8142893B0ADC48F9,
    0xBED29C57C0FA7811, 0xD69DBF5AD2BC2CEA, 0x2B26C1B95D125456, 0xAB4F12108B7319BC, 0x1730A9D8C665CB2,
};
// 10^(19 h) without its [zeros_of] words of zero, for h groups.
static const u64 power_8[6] = {
    0xD3AD0EEBA1000000, 0x3E21F7954FE4A741, 0x5F1E32BFFBDC5D1C, 0xD2D8AF57D5D929CB, 0xA2FD64B0CCBF84BA,
    0x1E8CA3185DEB719,
};
static const u64 power_16[12] = {
    0xFB41000000000000, 0x6174834B58BC387C, 0x50C038EA88265F88, 0x355E3BED6D2E729C, 0xA879BDD799C4488F,
    0x51BACAB484A08216, 0xC9F326D45CC68E49, 0x44F2A6A7B2F7FCBD, 0xDAE730AF9E224C74, 0x81A5B7F53B009592,
    0xFF51F1AE0BBCCA8, 0x3A5437C8091F2,
};
static const u64 power_32[23] = {
    0xCD90868100000000, 0xD995E880AEDAA268, 0xB784B43DA5A9AEF0, 0xF263079A4188C2BA, 0x6A5C49B340A88EE5,
    0x6D2D81B712A80DBF, 0x5CE6B1B1CA05CE6B, 0xD965D5BF0075D6F, 0x2C26118C407F1C58, 0x1675EDAB10C46EFD,
    0x8707615CD6A6E601, 0x4C81799C5B0B2EDA, 0xC2D8E74C447413E7, 0x4EC34714FEC04AA7, 0xCD8318510A8695CF,
    0xE84CC7CBA6A67297, 0x2C901FA7302978DE, 0xDF9990CC0A0D3514, 0x6B3DD5319C42EA3D, 0xE35F08BAA089C0DF,
    0x8251F105062F7A80, 0x8FA79AF9D3C1B861, 0xD4A44FB4B,
};

struct Words {
    const u64* at;
    u64 n;
};

static u64 zeros_of(u64 h) { return h * digits / 64; }
static Words power_of(u64 h) {
    return h == 8 ? Words{power_8, 6} : h == 16 ? Words{power_16, 12} : Words{power_32, 23};
}
static Words inverse_of(u64 m) {
    return m == 4    ? Words{inverse_4, 5}
           : m == 8  ? Words{inverse_8, 9}
           : m == 16 ? Words{inverse_16, 17}
           : m == 32 ? Words{inverse_32, 33}
                     : Words{inverse_64, 65};
}

// Adds the words of x * y from the one at [from] on to [to], as many as that has.
static void add_upper(u64* to, u64 n, Words x, Words y, u64 from) {
    u64 i = 0;
    while (i < x.n) {
        const u64 many_rows = x.n - i < block ? 1 : block;
        const u64 skipped = sat(from, i), at = sat(i, from);
        if (skipped < y.n && at < n) {
            const u64* own = y.at + skipped;
            const u64 many = std::min(y.n - skipped, n - at);
            u64* z = to + at;
            if (many_rows == block) {
                strip<block, true>(z, own, many, x.at + i, at + many + block <= n ? z + many : nullptr);
            } else {
                const u64 over = add_row(z, own, many, x.at[i]);
                if (at + many < n) z[many] = over;
            }
        }
        i += many_rows;
    }
}

constexpr u64 eight = 100000000, ones = 0x0101010101010101, half_ones = 0x0000000100000001;
constexpr u64 quarter_ones = 0x0001000100010001, tops = ones * 0x80;

// The eight decimal digits of [number], the first one lowest.
static inline u64 digits_of(u32 number) {
    const u64 four = u64(number / 10000) | u64(number % 10000) << 32;
    const u64 hundreds = ((four * 10486) >> 20) & (half_ones * 127);
    const u64 two = hundreds | (four - hundreds * 100) << 16;
    const u64 above = ((two * 103) >> 10) & (quarter_ones * 15);
    return above | (two - above * 10) << 8 | ones * '0';
}

static void write_group(u8* to, u64 n) {
    const u64 upper_part = n / (eight * eight), rest = n % (eight * eight);
    const u32 head = u32(digits_of(u32(upper_part)) >> 40);
    const u64 middle = digits_of(u32(rest / eight)), last = digits_of(u32(rest % eight));
    std::memcpy(to, &head, 4);
    std::memcpy(to + 3, &middle, 8);
    std::memcpy(to + 11, &last, 8);
}

// Writes the digits of the number that [f] is as a fraction of 10^(19 m). [f] has m + 1 words, which are used up.
static void write_groups(u64* f, u64 m, u8* to, u32 left) {
    if (m <= leaf || left == 0) {
        for (u64 k = 0; k < m; ++k) write_group(to + k * digits, multiply_row(f + k, f + k, m + 1 - k, tens, 0));
        return;
    }
    const u64 h = m / 2;
    u64 t[longest_power + 1 + block] = {};
    add_upper(t, h + 1 + block, power_of(h), {f, m + 1}, sat(h - zeros_of(h), block));
    u64* upper_half = f + h;
    if (t[h + block] < top_bit) nudge(upper_half, h + 1, 0, u64(1) << 62);
    write_groups(upper_half, h, to, left - 1);
    write_groups(t + block, h, to + digits * h, left - 1);
}

static u64 groups_for(u64 n) { return n <= 4 ? 4 : n <= 8 ? 8 : n <= 16 ? 16 : n <= 32 ? 32 : 64; }

// Writes [a] with zeros in front, as m + 1 groups.
static void write_whole(const u64* a, u64 n, u64 m, u8* to) {
    const u64 from = sat(m - 1, block);
    u64 t[2 * longest_fraction + 1] = {};
    add_upper(t, 2 * m + 1 - from, inverse_of(m), {a, n}, from);
    u64* f = t + (m - 1 - from);
    nudge(f, m + 2, 0, u64(1) << 62);
    write_group(to, f[m + 1]);
    write_groups(f, m, to + digits, 3);
}

static u64 write_shown(const u8* text, u64 length, u8* out) {
    u64 zeros = 0;
    while (text[zeros] == '0') ++zeros;
    std::memcpy(out, text + zeros, length - zeros);
    return length - zeros;
}

// Writes the decimal digits of [a] to [out], which has room for them, and returns their count.
static u64 write_decimal(const u64* a, u64 n, u8* out) {
    n = significant(a, n);
    if (n == 0) {
        out[0] = '0';
        return 1;
    }
    if (n == 1) {
        u8 text[2 * digits];
        write_group(text, a[0] / tens);
        write_group(text + digits, a[0] % tens);
        return write_shown(text, 2 * digits, out);
    }
    if (n <= longest_fraction) {
        const u64 m = groups_for(n);
        u8 text[digits * (longest_fraction + 1)];
        write_whole(a, n, m, text);
        return write_shown(text, digits * (m + 1), out);
    }
    u8 text[2 * digits * most_words];
    const u64 length = 2 * digits * n;
    u64 end = length;
    u64 rest[most_words], quotient[most_words], remainder[most_words], power[longest_power] = {};
    std::copy(a, a + n, rest);
    std::copy(power_32, power_32 + 23, power + zeros_of(longest_power));
    while (n > longest_fraction) {
        divide(rest, n, power, longest_power, quotient, most_words, remainder, most_words);
        const u64 from = end - digits * (longest_power + 1);
        write_whole(remainder, longest_power, longest_power, text + from);
        end = from + digits;
        std::copy(quotient, quotient + n, rest);
        n = significant(quotient, n);
    }
    const u64 m = groups_for(n);
    const u64 from = end - digits * (m + 1);
    write_whole(rest, n, m, text + from);
    return write_shown(text + from, length - from, out);
}

// The number that eight digits are, the first one lowest. Returns false if one is no digit.
static inline bool eight_digits(u64 word, u64& number) {
    const u64 one = word ^ (ones * '0');
    if (((one + ones * (0x80 - 10)) | one) & tops) return false;
    const u64 two = one * 10 + (one >> 8);
    const u64 odd = (two & (half_ones * 0xFF)) * (u64(1000000) << 32 | 100);
    const u64 even = ((two >> 16) & (half_ones * 0xFF)) * (u64(10000) << 32 | 1);
    number = (odd + even) >> 32;
    return true;
}

static bool read_group(const u8* text, u64 length, u64& number) {
    if (length == digits) {
        u64 word[3], a, b, c;
        std::memcpy(&word[0], text, 8);
        std::memcpy(&word[1], text + 3, 8);
        std::memcpy(&word[2], text + 11, 8);
        // The first three behind zeros.
        const u64 front = word[0] << 40 | (ones * '0') >> 24;
        if (!eight_digits(front, a) || !eight_digits(word[1], b) || !eight_digits(word[2], c)) return false;
        number = (a * eight + b) * eight + c;
        return true;
    }
    number = 0;
    for (u64 i = 0; i < length; ++i) {
        const u8 digit = u8(text[i] - '0');
        if (digit > 9) return false;
        number = number * 10 + digit;
    }
    return true;
}

// Writes the number to [to], which has a word for each group of 19 digits, of which the first can be shorter.
static bool read_groups(const u8* text, u64 count, u64* to, u64 m) {
    if (m <= leaf) {
        for (u64 used = 0; used < m; ++used) {
            const u64 end = count - (m - 1 - used) * digits, from = sat(end, digits);
            u64 group;
            if (!read_group(text + from, end - from, group)) return false;
            to[used] = multiply_row(to, to, used, tens, group);
        }
        return true;
    }
    const u64 h = m > 32 ? 32 : m > 16 ? 16 : 8;
    const u64 first = count - h * digits;
    if (!read_groups(text + first, count - first, to, h)) return false;
    u64 front[most_words * (digits + 1) / digits + 1];
    if (!read_groups(text, first, front, m - h)) return false;
    for (u64 i = h; i < m; ++i) to[i] = 0;
    const u64 zeros = zeros_of(h);
    add_upper(to + zeros, m - zeros, {front, m - h}, power_of(h), 0);
    return true;
}

static bool read_decimal(const u8* text, u64 count, u64* out, u64 n) {
    if (n > most_words || count == 0 || count > most_words * (digits + 1)) return false;
    const u64 m = (count - 1) / digits + 1;
    u64 all[most_words * (digits + 1) / digits + 1];
    if (!read_groups(text, count, all, m)) return false;
    for (u64 i = 0; i < n; ++i) out[i] = i < m ? all[i] : 0;
    return is_clear(all, m, n);
}

}  // namespace like_puck
