// The C++ side of the comparison with Puck and C#. The rules and the commands are in ../README.md.
//
//     rivals [--quick] [--clock] [--only <start of a workload's name>]
//
// x86-64 only, with GCC or Clang: the division of the big integers and the barriers are written in their assembly.

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <string_view>
#include <type_traits>
#include <unordered_map>
#include <vector>

#include "like_puck.h"

using u8 = std::uint8_t;
using u32 = std::uint32_t;
using u64 = std::uint64_t;
using u128 = unsigned __int128;

// ---- What every row shares, the same in all three programs

static const u64 sizes[3] = {u64(1) << 14, u64(1) << 20, u64(1) << 26};
static const char* const size_names[3] = {"16KiB", "1MiB", "64MiB"};
static const u64 map_entries[3] = {512, 32768, 2097152};
static const char* const map_names[3] = {"512", "32768", "2097152"};

static const u64 second = 1000000000;
static const u64 least_repeat = second / 5;
static const u64 least_warm = second / 5;
static const int repeats = 7;

static const u64 digest_start = 0xcbf29ce484222325;
static const u64 digest_prime = 0x100000001b3;

static u64 folded(u64 digest, u64 value) { return (digest ^ value) * digest_prime; }

template <class Values> static u64 folded_all(u64 digest, const Values& of) {
    for (auto x : of) digest = folded(digest, x);
    return digest;
}

// SplitMix64. Each set of inputs has a stream of its own, a number that is the state before the first draw.
struct Draw {
    u64 state;
    u64 next() {
        state += 0x9E3779B97F4A7C15;
        u64 z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }
};

// ---- Measuring

static bool quick = false;
static bool with_clock = false;
static std::string only;

static u64 now() {
    return u64(std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch())
                   .count());
}

// Has the compiler make every call, with its result, and take memory as changed behind it.
static void keep(u64 value) { asm volatile("" : : "r"(value) : "memory"); }

// Lets the compiler assume that the barrier above can also change what [at] leads to, so that no work over it is done
// once for many calls.
static void escape(const void* at) { asm volatile("" : : "r"(at) : "memory"); }

static bool starts_with(std::string_view text, std::string_view front) { return text.substr(0, front.size()) == front; }

static bool wanted(std::string_view group) { return starts_with(group, only) || starts_with(only, group); }

static void print_row(const char* name, const char* behind, const char* size, u64* samples, int count, u64 digest) {
    std::sort(samples, samples + count);
    const u64 low = samples[0], middle = samples[count / 2];
    std::printf("%s%s %s %llu.%04llu %llu.%04llu %016llx\n", name, behind, size, (unsigned long long)(low / 10000),
                (unsigned long long)(low % 10000), (unsigned long long)(middle / 10000),
                (unsigned long long)(middle % 10000), (unsigned long long)digest);
    std::fflush(stdout);
}

// Stands for no restore: the operation leaves its input as it was.
struct Nothing {};

template <class Run, class Digest, class Restore = Nothing>
static void offer(const char* name, const char* size, u64 operations, Run run, Digest digest, Restore restore = {}) {
    if (!starts_with(name, only)) return;
    constexpr bool restores = !std::is_same_v<Restore, Nothing>;
    u64 last = 0;
    const u64 warm = quick ? 0 : least_warm;
    u64 warmed = 0;
    const u64 begun = now();
    while (warmed == 0 || now() - begun < warm) {
        if constexpr (restores) restore();
        last = run();
        keep(last);
        ++warmed;
    }
    const u64 chunk = quick ? 1 : warmed / 200 + 1;
    const u64 least = quick ? 0 : least_repeat;
    const int count = quick ? 1 : repeats;
    u64 samples[repeats] = {}, calls[repeats] = {};
    for (int r = 0; r < count; ++r) {
        u64 total = 0, done = 0;
        while (done == 0 || total < least) {
            if constexpr (restores) {
                restore();
                const u64 from = now();
                last = run();
                keep(last);
                total += now() - from;
                ++done;
            } else {
                const u64 from = now();
                for (u64 i = 0; i < chunk; ++i) {
                    last = run();
                    keep(last);
                }
                total += now() - from;
                done += chunk;
            }
        }
        // In ten-thousandths of a nanosecond for each operation.
        samples[r] = total * 10000 / (done * operations);
        calls[r] = done;
    }
    print_row(name, "", size, samples, count, digest(last));
    if constexpr (restores) {
        if (!with_clock) return;
        // The same calls again with nothing between the two readings of the clock.
        for (int r = 0; r < count; ++r) {
            u64 total = 0;
            for (u64 i = 0; i < calls[r]; ++i) {
                restore();
                const u64 from = now();
                keep(0);
                total += now() - from;
            }
            samples[r] = total * 10000 / (calls[r] * operations);
        }
        print_row(name, "_clock", size, samples, count, folded(digest_start, 0));
    }
}

// ---- SHA-256, written here: the plain algorithm of FIPS 180-4, without the SHA instructions

static u32 rotr(u32 x, int by) { return (x >> by) | (x << (32 - by)); }

static void compress(u32 state[8], const u8* block) {
    static const u32 k[64] = {
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2};
    u32 w[64];
    for (int i = 0; i < 16; ++i)
        w[i] = u32(block[4 * i]) << 24 | u32(block[4 * i + 1]) << 16 | u32(block[4 * i + 2]) << 8 |
               u32(block[4 * i + 3]);
    for (int i = 16; i < 64; ++i) {
        const u32 early = rotr(w[i - 15], 7) ^ rotr(w[i - 15], 18) ^ (w[i - 15] >> 3);
        const u32 late = rotr(w[i - 2], 17) ^ rotr(w[i - 2], 19) ^ (w[i - 2] >> 10);
        w[i] = w[i - 16] + early + w[i - 7] + late;
    }
    u32 a = state[0], b = state[1], c = state[2], d = state[3];
    u32 e = state[4], f = state[5], g = state[6], h = state[7];
    for (int i = 0; i < 64; ++i) {
        const u32 t1 = h + (rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25)) + ((e & f) ^ (~e & g)) + k[i] + w[i];
        const u32 t2 = (rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
        h = g;
        g = f;
        f = e;
        e = d + t1;
        d = c;
        c = b;
        b = a;
        a = t1 + t2;
    }
    state[0] += a;
    state[1] += b;
    state[2] += c;
    state[3] += d;
    state[4] += e;
    state[5] += f;
    state[6] += g;
    state[7] += h;
}

static void sha256(const u8* data, u64 length, u8 out[32]) {
    u32 state[8] = {0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19};
    u64 at = 0;
    for (; length - at >= 64; at += 64) compress(state, data + at);
    u8 last[128] = {};
    const u64 left = length - at;
    std::memcpy(last, data + at, left);
    last[left] = 0x80;
    const u64 end = left < 56 ? 64 : 128;
    const u64 bits = length * 8;
    for (int i = 0; i < 8; ++i) last[end - 1 - i] = u8(bits >> (8 * i));
    for (u64 i = 0; i < end; i += 64) compress(state, last + i);
    for (int i = 0; i < 8; ++i)
        for (int j = 0; j < 4; ++j) out[4 * i + j] = u8(state[i] >> (24 - 8 * j));
}

// ---- CRC-32 of IEEE 802.3, written here: the plain algorithm with one table, a byte at a time

struct CrcTable {
    u32 rows[256];
    CrcTable() {
        for (u32 i = 0; i < 256; ++i) {
            u32 crc = i;
            for (int bit = 0; bit < 8; ++bit) crc = (crc >> 1) ^ (crc & 1 ? 0xEDB88320u : 0);
            rows[i] = crc;
        }
    }
};
static const CrcTable crc_table;

static u32 crc32_of(const u8* data, u64 length) {
    u32 crc = 0xFFFFFFFFu;
    for (u64 i = 0; i < length; ++i) crc = (crc >> 8) ^ crc_table.rows[(crc ^ data[i]) & 0xFF];
    return ~crc;
}

// ---- Big integers, written here: the textbook algorithms over words of 64 bits with the lowest first

static const u64 ten_19 = 10000000000000000000u;

// The quotient and the remainder of a number of two words by one word. [high] has to be less than [by].
static u64 divide_two(u64 high, u64 low, u64 by, u64& rest) {
    u64 quotient;
    asm("divq %4" : "=a"(quotient), "=d"(rest) : "a"(low), "d"(high), "rm"(by) : "cc");
    return quotient;
}

static void multiply(const u64* a, const u64* b, u64 words, u64* out) {
    std::fill(out, out + 2 * words, 0);
    for (u64 i = 0; i < words; ++i) {
        u64 carry = 0;
        for (u64 j = 0; j < words; ++j) {
            const u128 part = u128(a[i]) * b[j] + out[i + j] + carry;
            out[i + j] = u64(part);
            carry = u64(part >> 64);
        }
        out[i + words] = carry;
    }
}

// Algorithm D of Knuth, The Art of Computer Programming, 4.3.1. [d] has at least two words and its top word is not 0.
// [q] has `un - dn + 1` words, [r] has [un], and [work] has `un + 1 + dn`.
static void divide(const u64* n, u64 un, const u64* d, u64 dn, u64* q, u64* r, u64* work) {
    const int shift = __builtin_clzll(d[dn - 1]);
    u64* u = work;
    u64* v = work + un + 1;
    for (u64 i = dn; i-- > 0;) v[i] = (d[i] << shift) | (shift && i ? d[i - 1] >> (64 - shift) : 0);
    u[un] = shift ? n[un - 1] >> (64 - shift) : 0;
    for (u64 i = un; i-- > 0;) u[i] = (n[i] << shift) | (shift && i ? n[i - 1] >> (64 - shift) : 0);
    for (u64 j = un - dn + 1; j-- > 0;) {
        u64 guess, rest;
        bool fits = false;  // whether [rest] has grown past a word, so that [guess] needs no more checks
        if (u[j + dn] >= v[dn - 1]) {
            guess = ~u64(0);
            const u128 wide = u128(u[j + dn - 1]) + v[dn - 1];
            rest = u64(wide);
            fits = (wide >> 64) != 0;
        } else {
            guess = divide_two(u[j + dn], u[j + dn - 1], v[dn - 1], rest);
        }
        while (!fits && u128(guess) * v[dn - 2] > ((u128(rest) << 64) | u[j + dn - 2])) {
            --guess;
            rest += v[dn - 1];
            fits = rest < v[dn - 1];
        }
        u64 carry = 0, borrow = 0;
        for (u64 i = 0; i < dn; ++i) {
            const u128 part = u128(guess) * v[i] + carry;
            carry = u64(part >> 64);
            const u128 left = u128(u[i + j]) - u64(part) - borrow;
            u[i + j] = u64(left);
            borrow = u64(left >> 64) & 1;
        }
        const u128 top = u128(u[j + dn]) - carry - borrow;
        u[j + dn] = u64(top);
        if (u64(top >> 64) & 1) {
            --guess;
            u64 over = 0;
            for (u64 i = 0; i < dn; ++i) {
                const u128 sum = u128(u[i + j]) + v[i] + over;
                u[i + j] = u64(sum);
                over = u64(sum >> 64);
            }
            u[j + dn] += over;
        }
        q[j] = guess;
    }
    for (u64 i = 0; i < un; ++i) r[i] = i < dn ? (u[i] >> shift) | (shift ? u[i + 1] << (64 - shift) : 0) : 0;
}

// Takes groups of 19 digits off by dividing by 10^19 until nothing is left. Returns how many digits it wrote.
static u64 to_text(const u64* a, u64 words, u8* out, u64* rest, u64* groups) {
    std::copy(a, a + words, rest);
    u64 n = words, count = 0;
    while (n > 0 && rest[n - 1] == 0) --n;
    while (n > 0) {
        u64 left = 0;
        for (u64 i = n; i-- > 0;) rest[i] = divide_two(left, rest[i], ten_19, left);
        groups[count++] = left;
        while (n > 0 && rest[n - 1] == 0) --n;
    }
    if (count == 0) {
        out[0] = '0';
        return 1;
    }
    u64 at = 0;
    for (u64 g = count; g-- > 0;) {
        u8 text[19];
        u64 value = groups[g];
        for (int i = 19; i-- > 0; value /= 10) text[i] = u8('0' + value % 10);
        int from = 0;
        if (g == count - 1)
            while (from < 18 && text[from] == '0') ++from;
        std::memcpy(out + at, text + from, 19 - from);
        at += 19 - from;
    }
    return at;
}

static bool from_text(const u8* text, u64 length, u64* out, u64 words) {
    std::fill(out, out + words, 0);
    u64 at = 0;
    while (at < length) {
        const u64 take = (length - at - 1) % 19 + 1;
        u64 group = 0, scale = 1;
        for (u64 i = 0; i < take; ++i) {
            const u8 digit = u8(text[at + i] - '0');
            if (digit > 9) return false;
            group = group * 10 + digit;
            scale *= 10;
        }
        u64 carry = group;
        for (u64 i = 0; i < words; ++i) {
            const u128 part = u128(out[i]) * scale + carry;
            out[i] = u64(part);
            carry = u64(part >> 64);
        }
        if (carry) return false;
        at += take;
    }
    return true;
}

// The two ways of the big integers, each with the calls that the rows below make: the textbook's from above, and those of
// Puck's library in like_puck.h.
struct Textbook {
    static constexpr const char* suffix = "_textbook";
    static void product(const u64* a, const u64* b, u64 words, u64* out) { multiply(a, b, words, out); }
    static void quotient(const u64* n, u64 un, const u64* d, u64 dn, u64* q, u64* r, u64* work) {
        divide(n, un, d, dn, q, r, work);
    }
    static u64 write(const u64* a, u64 words, u8* out, u64* rest, u64* groups) {
        return to_text(a, words, out, rest, groups);
    }
    static bool read(const u8* text, u64 length, u64* out, u64 words) { return from_text(text, length, out, words); }
};

struct LikePuck {
    static constexpr const char* suffix = "";
    static void product(const u64* a, const u64* b, u64 words, u64* out) {
        like_puck::multiply(a, words, b, words, out, 2 * words);
    }
    static void quotient(const u64* n, u64 un, const u64* d, u64 dn, u64* q, u64* r, u64*) {
        like_puck::divide(n, un, d, dn, q, un - dn + 1, r, un);
    }
    static u64 write(const u64* a, u64 words, u8* out, u64*, u64*) { return like_puck::write_decimal(a, words, out); }
    static bool read(const u8* text, u64 length, u64* out, u64 words) {
        return like_puck::read_decimal(text, length, out, words);
    }
};

// ---- Rows

static void bytes_rows(const char* name, u64 stream) {
    if (!wanted(name)) return;
    const std::string_view which = name;
    for (int s = 0; s < 3; ++s) {
        std::vector<u8> data(sizes[s]);
        u8 pattern[8] = {};
        if (which == "find") {
            Draw d{stream};
            for (auto& c : data) c = u8('a' + d.next() % 16);
            Draw p{stream + 1};
            for (auto& c : pattern) c = u8('a' + p.next() % 16);
            std::copy(pattern, pattern + 8, data.end() - 8);
        } else {
            Draw d{stream};
            u64 word = 0;
            for (u64 i = 0; i < data.size(); ++i) {
                if (i % 8 == 0) word = d.next();
                data[i] = u8(word >> (8 * (i % 8)));
            }
        }
        escape(data.data());
        escape(pattern);
        const auto last_alone = [](u64 last) { return folded(digest_start, last); };
        if (which == "sha256" || which == "sha256_software") {
            u8 out[32];
            offer(
                name, size_names[s], data.size(),
                [&] {
                    sha256(data.data(), data.size(), out);
                    u64 first;
                    std::memcpy(&first, out, 8);
                    return first;
                },
                [&](u64) { return folded_all(digest_start, out); });
        } else if (which == "crc32") {
            offer(name, size_names[s], data.size(), [&] { return u64(like_puck::crc32_of(data.data(), data.size())); },
                  last_alone);
        } else if (which == "crc32_textbook") {
            offer(name, size_names[s], data.size(), [&] { return u64(crc32_of(data.data(), data.size())); }, last_alone);
        } else {
            const std::string_view text(reinterpret_cast<const char*>(data.data()), data.size());
            const std::string_view part(reinterpret_cast<const char*>(pattern), 8);
            offer(
                name, size_names[s], data.size(),
                [&] {
                    const auto at = text.find(part);
                    return at == std::string_view::npos ? ~u64(0) : u64(at);
                },
                last_alone);
        }
    }
}

enum class Big { product, divide, to_text, from_text };

template <class Way> static void big_row(const char* row, const char* size, u64 words, u64 count, Big kind) {
    const std::string own_name = std::string(row) + Way::suffix;
    const char* const name = own_name.c_str();
    const u64 half = words / 2, width = words * 20;
    std::vector<u64> a(count * words), b(count * words), out(count * words * 2), quotients(count * (half + 1)),
        remainders(count * words), lengths(count), work(2 * words + 1), rest(words), groups(2 * words);
    std::vector<u8> texts(count * width);
    const auto fill = [words](std::vector<u64>& to, u64 stream) {
        Draw d{stream};
        for (u64 i = 0; i < to.size(); ++i) {
            const u64 x = d.next();
            to[i] = (i + 1) % words == 0 ? x | (u64(1) << 63) : x;
        }
    };
    escape(a.data());
    escape(b.data());
    escape(texts.data());
    fill(a, 100 + words);
    fill(b, 200 + words);
    if (kind == Big::divide)
        for (u64 i = 0; i < count; ++i) b[i * words + half - 1] |= u64(1) << 63;
    const auto write = [&] {
        u64 total = 0;
        for (u64 i = 0; i < count; ++i) {
            lengths[i] = Way::write(&a[i * words], words, &texts[i * width], rest.data(), groups.data());
            total += lengths[i];
        }
        return total;
    };
    switch (kind) {
    case Big::product:
        offer(
            name, size, count,
            [&] {
                for (u64 i = 0; i < count; ++i) Way::product(&a[i * words], &b[i * words], words, &out[i * 2 * words]);
                return count;
            },
            [&](u64 last) { return folded_all(folded(digest_start, last), out); });
        break;
    case Big::divide:
        offer(
            name, size, count,
            [&] {
                for (u64 i = 0; i < count; ++i)
                    Way::quotient(&a[i * words], words, &b[i * words], half, &quotients[i * (half + 1)],
                                  &remainders[i * words], work.data());
                return count;
            },
            [&](u64 last) { return folded_all(folded_all(folded(digest_start, last), quotients), remainders); });
        break;
    case Big::to_text:
        offer(name, size, count, write, [&](u64 last) {
            u64 digest = folded(digest_start, last);
            for (u64 i = 0; i < count; ++i)
                for (u64 j = 0; j < lengths[i]; ++j) digest = folded(digest, texts[i * width + j]);
            return digest;
        });
        break;
    case Big::from_text:
        write();
        offer(
            name, size, count,
            [&] {
                u64 good = 0;
                for (u64 i = 0; i < count; ++i)
                    good += Way::read(&texts[i * width], lengths[i], &remainders[i * words], words);
                return good;
            },
            [&](u64 last) { return folded_all(folded(digest_start, last), remainders); });
        break;
    }
}

template <class Way> static void big_rows() {
    static const u64 widths[3] = {4, 64, 256};
    static const u64 counts[3] = {64, 16, 4};
    static const char* const width_names[3] = {"256bit", "4096bit", "16384bit"};
    // The largest product is the largest that Puck's library takes.
    if (wanted("big_product")) {
        big_row<Way>("big_product", "256bit", 4, 64, Big::product);
        big_row<Way>("big_product", "4096bit", 64, 16, Big::product);
        big_row<Way>("big_product", "8192bit", 128, 8, Big::product);
    }
    if (wanted("big_divide"))
        for (int s = 0; s < 3; ++s) big_row<Way>("big_divide", width_names[s], widths[s], counts[s], Big::divide);
    if (wanted("big_to_text"))
        for (int s = 0; s < 3; ++s) big_row<Way>("big_to_text", width_names[s], widths[s], counts[s], Big::to_text);
    if (wanted("big_from_text"))
        for (int s = 0; s < 3; ++s) big_row<Way>("big_from_text", width_names[s], widths[s], counts[s], Big::from_text);
}

// The kinds of keys: drawn, in order already, and of 16 values.
template <class Key> static void sort_rows(const char* const names[3], int kind, u64 stream) {
    const char* name = names[kind];
    if (!wanted(name)) return;
    for (int s = 0; s < 3; ++s) {
        const u64 n = sizes[s] / sizeof(Key);
        std::vector<Key> input(n), keys(n);
        Draw d{stream + kind};
        const u64 step = sizeof(Key) == 4 ? (u64(1) << 32) / n : ~u64(0) / n;
        for (u64 i = 0; i < n; ++i) {
            const u64 x = d.next();
            const u64 drawn = kind == 0 ? (sizeof(Key) == 4 ? x >> 32 : x) : kind == 1 ? i * step + x % step : x % 16;
            input[i] = Key(drawn);
        }
        offer(
            name, size_names[s], n,
            [&] {
                std::stable_sort(keys.begin(), keys.end());
                return u64(1);
            },
            [&](u64 last) { return folded_all(folded(digest_start, last), keys); },
            [&] { std::copy(input.begin(), input.end(), keys.begin()); });
    }
}

static void list_rows() {
    if (!wanted("list_")) return;
    {
        // A list of one value, whose only push has to get room first.
        std::vector<u64> values(1, 500);
        std::vector<u64> list;
        escape(&values);
        escape(&list);
        offer(
            "list_first", "8B", 1,
            [&] {
                std::vector<u64>().swap(list);
                for (u64 x : values) list.push_back(x);
                return u64(list.size());
            },
            [&](u64 last) { return folded_all(folded(digest_start, last), list); });
    }
    for (int s = 0; s < 3; ++s) {
        const u64 n = sizes[s] / sizeof(u64);
        std::vector<u64> values(n);
        Draw d{500};
        for (auto& x : values) x = d.next();
        std::vector<u64> list;
        escape(&list);
        const auto append = [&] {
            std::vector<u64>().swap(list);
            for (u64 x : values) list.push_back(x);
            return u64(list.size());
        };
        offer("list_append", size_names[s], n, append,
              [&](u64 last) { return folded_all(folded(digest_start, last), list); });
        append();
        offer(
            "list_sum", size_names[s], n,
            [&] {
                u64 total = 0;
                for (u64 x : list) total += x;
                return total;
            },
            [](u64 last) { return folded(digest_start, last); });
        offer(
            "list_pop", size_names[s], n,
            [&] {
                u64 total = 0;
                while (!list.empty()) {
                    total += list.back();
                    list.pop_back();
                }
                return total;
            },
            [&](u64 last) { return folded(folded(digest_start, last), list.size()); },
            [&] {
                list.clear();
                list.insert(list.end(), values.begin(), values.end());
            });
    }
}

static void shuffle(std::vector<u64>& of, u64 stream) {
    Draw d{stream};
    for (u64 i = of.size(); i-- > 1;) std::swap(of[i], of[d.next() % (i + 1)]);
}

static void map_rows() {
    if (!wanted("map_")) return;
    for (int s = 0; s < 3; ++s) {
        const u64 n = map_entries[s];
        std::vector<u64> keys(n), values(n), absent(n);
        Draw key{600}, value{601}, other{602};
        for (u64 i = 0; i < n; ++i) {
            keys[i] = key.next();
            values[i] = value.next();
            absent[i] = other.next();
        }
        std::vector<u64> lookups = keys, victims = keys;
        shuffle(lookups, 603);
        shuffle(victims, 604);
        victims.resize(n / 2);
        std::unordered_map<u64, u64> map;
        escape(&map);
        escape(lookups.data());
        escape(absent.data());
        const auto fill = [&] {
            for (u64 i = 0; i < n; ++i) map.insert_or_assign(keys[i], values[i]);
        };
        const auto insert = [&] {
            std::unordered_map<u64, u64>().swap(map);
            fill();
            return u64(map.size());
        };
        const auto table = [&](u64 last) {
            u64 total = 0;
            for (const auto& entry : map) total += folded(folded(digest_start, entry.first), entry.second);
            return folded(folded(folded(digest_start, last), map.size()), total);
        };
        const auto last_alone = [](u64 last) { return folded(digest_start, last); };
        offer("map_insert", map_names[s], n, insert, table);
        insert();
        offer(
            "map_find", map_names[s], n,
            [&] {
                u64 total = 0;
                for (u64 k : lookups) {
                    const auto it = map.find(k);
                    if (it != map.end()) total += it->second;
                }
                return total;
            },
            last_alone);
        offer(
            "map_miss", map_names[s], n,
            [&] {
                u64 missed = 0;
                for (u64 k : absent) missed += map.find(k) == map.end();
                return missed;
            },
            last_alone);
        offer(
            "map_remove", map_names[s], n / 2,
            [&] {
                u64 removed = 0;
                for (u64 k : victims) removed += map.erase(k);
                return removed;
            },
            table,
            [&] {
                map.clear();
                fill();
            });
    }
}

int main(int argc, char** argv) {
    for (int i = 1; i < argc; ++i) {
        if (std::string_view(argv[i]) == "--quick") {
            quick = true;
        } else if (std::string_view(argv[i]) == "--clock") {
            with_clock = true;
        } else if (std::string_view(argv[i]) == "--only" && i + 1 < argc) {
            only = argv[++i];
        } else {
            std::fprintf(stderr, "rivals [--quick] [--clock] [--only <start of a name>]\n");
            return 2;
        }
    }
    bytes_rows("sha256", 1);
    // The same code again: it uses no SHA instructions, and stands beside the rows of the other two that use none.
    bytes_rows("sha256_software", 1);
    bytes_rows("crc32", 2);
    bytes_rows("crc32_textbook", 2);
    bytes_rows("find", 3);
    big_rows<LikePuck>();
    big_rows<Textbook>();
    static const char* const names32[3] = {"sort_u32_random", "sort_u32_sorted", "sort_u32_equal"};
    static const char* const names64[3] = {"sort_u64_random", "sort_u64_sorted", "sort_u64_equal"};
    for (int kind = 0; kind < 3; ++kind) sort_rows<u32>(names32, kind, 300);
    for (int kind = 0; kind < 3; ++kind) sort_rows<u64>(names64, kind, 400);
    list_rows();
    map_rows();
    return 0;
}
