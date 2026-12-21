using System.Numerics;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Checks that extracting an integer subexpression, call, or branch into a preceding <c>let</c> either preserves
/// the native result on every input or fails to check, never returning a different value. Uses the cases in
/// <c>Twins</c> and random integer functions from <see cref="WidthLaws.Maker"/>.
/// </summary>
static class ExtractionLaws {
    const int Runs = 12;
    const string TwinHeader = "fn f{0}(n: u32 in 0..=9, big: u32, far: u64, s: i32 in -9..=9, p: fixed64 in -2..=2) -> {1} {{ {2} }}";
    const string TwinHelpers = "const table: [u8; 12] = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]\nstruct S { m: u32 }\nfn take(v: u32) -> u32 { return v }\nfn half(v: T) -> T where T in integer { return v / 2 }\n";

    /// <summary>The one-piece bodies before extraction: name, result type, body with `;` between statements.</summary>
    static readonly (string Name, string Type, string Body)[] Twins = [
        ("divide by a decimal", "fixed64", "return (n - 9) / 10.0"),
        ("times a decimal", "fixed64", "return (n - 9) * 0.5"),
        ("times a fixed-point name", "fixed64", "return (n - 9) * p"),
        ("added to a fixed-point name", "fixed64", "return p + (n - 9)"),
        ("sum past the type", "fixed64", "return (big + big) * 0.5"),
        ("product past 64 bits", "bool", "return far * far > 5"),
        ("product past 128 bits", "bool", "return far * far * far > 5"),
        ("quotient in a formula", "fixed64", "return ((n - 9) / 4) * 0.5"),
        ("quotient taken out of a formula", "fixed64", "return fixed64((n - 9) / 4) * 0.5"),
        ("rest in a formula", "fixed64", "return ((n - 9) % 4) * 0.5"),
        ("right shift in a formula", "fixed64", "return ((n - 9) >> 2) * 0.5"),
        ("low bits in a formula", "fixed64", "return ((n - 9) & 7) * 0.5"),
        ("quotient compared", "bool", "return (n - 9) / 4 == -1"),
        ("rest compared", "bool", "return (n - 9) % 4 == -2"),
        ("right shift compared", "bool", "return (n - 9) >> 2 == -2"),
        ("low bits compared", "bool", "return (n - 9) & 7 == 2"),
        ("compared", "bool", "return n - 9 < -5"),
        ("compared with fixed point", "bool", "return n - 9 < p"),
        ("absolute value", "u32", "return abs(n - 9)"),
        ("smaller of two", "bool", "return min(n - 9, 4) == -6"),
        ("clamped into its place", "u32 in 0..=5", "return clamp(n - 9)"),
        ("branch", "bool", "return (if n < 5 then n - 9 else 4) == -6"),
        ("left shift", "bool", "return (n - 9) << 1 == -12"),
        ("or", "bool", "return ((n - 9) | 1) == -5"),
        ("complement", "bool", "return ~(n - 9) == 5"),
        ("wrap", "u32", "return wrap(n - 9)"),
        ("wrap of a product", "u32", "return wrap((n - 9) * (n - 9))"),
        ("wrap of a quotient", "u32", "return wrap((n - 9) / 2)"),
        ("wrap of a right shift", "u32", "return wrap((n - 9) >> 1)"),
        ("sat", "u32", "return sat(n - 9)"),
        ("sat of a product", "u32", "return sat((n - 9) * 2)"),
        ("conversion that fits", "i32", "return i32(n - 9)"),
        ("conversion that does not", "u64", "return u64(n - 9)"),
        ("conversion of a sum", "u64", "return u64(big + big)"),
        ("into its own type", "u32", "return n - 9"),
        ("back into its own type", "u32", "return n - 9 + 9"),
        ("into another type", "i32", "return n - 9"),
        ("index", "u8", "return table[n - 9 + 9]"),
        ("argument", "u32", "return take(v = n - 9)"),
        ("argument of a function for several types", "u32", "return half(v = n - 9)"),
        ("member of a struct", "u32", "let x = S(m = n - 9);return x.m"),
        ("end of a for", "u32", "var c: u32 = 0;for i in 0..n - 9 { c += 1 };return c"),
        ("start of a var", "fixed64", "var v = n - 9;return v * 0.5"),
        ("two types", "fixed64", "return (n - s) * 0.5"),
        ("with an else", "u32", "let d: u32 = n - 9 else { return 7 };return d"),
        ("wrap through a choice", "u32", "return wrap(if n - 9 < 0 then 1u32 else 2u32)"),
        ("wrap through an index", "u8", "return wrap(table[n - 9 + 9] + 1)"),
        ("wrap through min", "u32", "return wrap(min(n - 9, 5) + 9)"),
        ("wrap of a quotient plus one", "u32", "return wrap((n - 9) / 2 + 1)"),
        ("wrap of a rest", "u32", "return wrap((n - 9) % 4 + 0)"),
        ("negative one under wrap", "u32", "return wrap(n + (-1))"),
        ("bit count of a sum", "u32", "return lzcnt(n + 1)"),
        ("left shift of a sum", "bool", "return (n + 1) << 31 == 0"),
        ("mixed widths", "bool", "return n + far < 5"),
        ("a name of a name", "bool", "let d = n - 9;let q = d;return q == -6"),
        ("a var that changes", "bool", "var m = n;let d = m - 9;m = 0;return d < 0"),
        ("a sum past its type, compared", "bool", "return big + big > 4294967295"),
    ];

    /// <summary>Fault-injection selector for deferred <c>let</c> bindings (<c>Session.LetsPlant</c>); 0 disables injection.</summary>
    internal static int Plant { get; set; }

    const string Perhaps = "fn odd(v: u32 in 0..=9) -> u32 in 0..=9? { if v % 2 == 0 { return none } return v } fn third(v: u32 in 0..=9) -> u32? { if v % 3 > 0 { return none } return v * 10 } ";

    /// <summary>Programs with fixed expected outputs for <c>n = 0..=9</c>, or <see langword="null"/> if expected to fail checking.</summary>
    /// <summary>Functions that take behaviour, for the cases in <see cref="Fixed"/>: each value beside them is worked out by the loop written by hand.</summary>
    const string Handing = "fn each(count: u32 in 0..=9, do: fn(i: u32 in 0..9)) { for i in 0..count { do(i = i) } } "
        + "fn until(count: u32 in 0..=9, stop: fn(i: u32) -> bool) -> u32 { for i in 0..count { if stop(i = i) { return i } } return 50 } "
        + "fn both(count: u32 in 0..=9, first: fn(i: u32), second: fn(i: u32)) { for i in 0..count { if i % 2 == 0 { first(i = i) } else { second(i = i) } } } "
        + "fn grid(count: u32 in 0..=9, do: fn(x: u32, y: u32)) { each(count = count, do = (y) { each(count = count, do = (x) { do(x = x, y = y) }) }) } "
        + "fn on(count: u32 in 0..=9, do: fn(i: u32)) { var turns: u32 = 0 each(count = count, do = do) each(count = count, do = (i) { turns = wrap(turns + 1) do(i = turns) }) } "
        + "fn twice(v: u32, by: fn(v: u32) -> u32) -> u32 { return by(v = by(v = v)) } ";
    static long Turns(long n, Func<long, long, long> step, long from = 0) { for (long i = 0; i < n; i++) from = step(from, i) & uint.MaxValue; return from; }

    static readonly (string Text, Func<long, long>? Value)[] Fixed = [
        // Facts: proved at the call, known in the body, proved at `return`, known after the call.
        ("fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken } fn f(n: u32 in 0..=9) -> u32 { return left(bag = 9, taken = n) }", n => 9 - n),
        ("fn left(bag: u32, taken: u32) -> u32 where taken <= bag and result + taken == bag { return bag - taken } fn f(n: u32 in 0..=9) -> u32 { return left(bag = n, taken = n) + left(bag = n + 1, taken = n) }", n => 1),
        ("fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken } fn f(n: u32 in 0..=9) -> u32 { return left(bag = 8, taken = n) }", null),
        ("fn left(bag: u32, taken: u32) -> u32 where taken < bag { return bag - taken - 1 } fn f(n: u32 in 0..=9) -> u32 { return left(bag = 9, taken = n) }", null),
        ("fn left(bag: u32, taken: u32) -> u32 where taken < bag { return bag - taken - 1 } fn f(n: u32 in 0..=9) -> u32 { let a = left(bag = 5, taken = n) else { return 77 } return a }", n => n < 5 ? 4 - n : 77),
        ("fn left(bag: u32, taken: u32) -> u32 where taken < bag { return bag - taken - 2 } fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        ("fn inner(v: [u8], start: u64, count: u64) -> u64 where start + count <= length(v) { return length(v[start..start + count]) } fn f(n: u32 in 0..=9) -> u64 { let v = stack([u8; 9]) return inner(v = v, start = n, count = 9 - n) }", n => 9 - n),
        ("fn inner(v: [u8], start: u64, count: u64) -> u64 where start + count <= length(v) { return length(v[start..start + count]) } fn f(n: u32 in 0..=9) -> u64 { let v = stack([u8; 9]) return inner(v = v, start = n, count = 10 - n) }", null),
        ("fn three(x: i32, y: i32, z: i32) -> i32 where x - y == 3 and z == y + 4 { return z - x } fn f(n: u32 in 0..=9) -> i32 { let k: i32 = n return three(x = k + 3, y = k, z = k + 4) }", n => 1),
        ("fn some(n: u32) -> u32 where result < n { return clamp(n / 2) } fn f(n: u32 in 0..=9) -> u32 { return some(n = n) }", null),
        ("fn some(n: u32 in 1..) -> u32 where result < n { return n / 2 } fn f(n: u32 in 0..=9) -> u32 { let at = some(n = n + 1) return n - at }", n => n - (n + 1) / 2),
        ("fn some(n: u32) -> u32 where result < n + 1 { return n } fn f(n: u32 in 0..=9) -> u32 { return n - some(n = n) }", n => 0),
        ("fn some(n: u32) -> u32 where result < n + 1 { return n + 1 } fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        ("fn at(v: [u8], n: u8) -> u64? where result < length(v) { for i in 0..length(v) bound 99 { if v[i] == n { return i } } return none } fn f(n: u32 in 0..=9) -> u8 { let v = stack([u8; 5]) for i in 0..5 { v[i] = i + 3 } let k = at(v = v[0..5], n = u8(n)) else { return 0 } return v[k] }", n => n is >= 3 and <= 7 ? n : 0),
        ("fn left(bag: u32, taken: u32) -> u32 where taken <= bag { return bag - taken } const taken: u32 = 4 fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        ("fn left(room: u32, used: u32) -> u32 where used <= room { return room - used } fn f(n: u32 in 0..=9) -> u32 { return used }", null),
        ("struct In { x: u32 = 0 } struct Out { a: In = In() b: u32 = 0 } where a.x <= b fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        ("struct Some { n: u32 } fn g(s: &Some, i: u32) -> u32 where i < s.n { return i } fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        ("fn g(a: u64, b: u64) -> u64 where a * 18446744073709551615 <= b { return a } fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        ("struct Some { n: u32 } fn g(s: Some, i: u32) -> u32 where i < s.n { return s.n - i } fn f(n: u32 in 0..=9) -> u32 { return g(s = Some(n = 10), i = n) }", n => 10 - n),
        ("fn no(n: u32 in 0..=3) where n > 5 { } fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        // A name written from itself: in the value it means what it was, so nothing cancels.
        ("fn f(n: u32 in 0..=9) -> u32 { var v: u32 = 3 v = v + n let z: u32 in 0..=1 = n + 1 return z }", null),
        ("fn f(n: u32 in 0..=9) -> u32 { var v: u32 = 3 v = v + n return v - n }", n => 3),
        ("fn f(n: u32 in 0..=9) -> u32 { var v: u32 = 20 v = v - n let z: u32 in 0..=1 = n + 1 return z }", null),
        ("fn f(n: u32 in 0..=9) -> u32 { var v: u32 = 3 v = wrap(v + n) let z: u32 in 0..=1 = n + 1 return z }", null),
        ("fn f(n: u32 in 0..=9) -> u32 { var v = n v = v + v let z: u32 in 0..=1 = v + 1 return z }", null),
        ("fn f(n: u32 in 0..=9) -> u32 { var v = n + 1 v = v + v if v > 9 { return 0 } let z: u32 in 0..=10 = v + 1 return z }", n => n < 4 ? 2 * n + 3 : 0),
        ("fn less(a: u32, b: u32) -> u32 where a < b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var x = n var y = n + 1 let t = x x = y y = t return less(a = y, b = x) }", n => 1),
        ("fn less(a: u32, b: u32) -> u32 where a < b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var x = n var y = n + 1 let t = x x = y y = t return less(a = x, b = y) }", null),
        ("fn less(a: u32, b: u32) -> u32 where a < b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var x = n var y = n + 1 y = x return less(a = x, b = y) }", null),
        ("fn less(a: u32, b: u32) -> u32 where a < b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var x = n var y = n + 1 if n > 4 { y = x } return less(a = x, b = y) }", null),
        ("fn less(a: u32, b: u32) -> u32 where a < b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var x = n var y = n + 1 if n > 4 { x = y y = x + 1 } return less(a = x, b = y) }", n => 1),
        ("fn f(n: u32 in 0..=9) -> u32 { var a = n var b = n if a + b <= 9 { a = b + 1 b = a let z: u32 in 0..=9 = a + b return z } return 0 }", null),
        ("fn f(n: u32 in 0..=9) -> u32 { var a = n var b = n if a + b <= 9 { a = b let z: u32 in 0..=9 = b + b return z } return 0 }", null),
        ("fn less(a: u32, b: u32) -> u32 where a < b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var top = n if 3 < top { top = sat(top + 1) return less(a = 3, b = top) } return 0 }", n => n > 3 ? n - 2 : 0),
        ("fn less(a: u32, b: u32) -> u32 where a < b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var top = n if 3 < top { top = sat(top - 1) return less(a = 3, b = top) } return 0 }", null),
        ("fn most(a: u32, b: u32) -> u32 where a <= b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var i: u32 = 0 for _ in 0..5 { if i >= n { break } i += 1 } return most(a = i, b = n) }", n => n - Math.Min(n, 5)),
        ("fn most(a: u32, b: u32) -> u32 where a <= b { return b - a } fn f(n: u32 in 0..=9) -> u32 { var i: u32 = 0 for _ in 0..5 { if i > n { break } i += 1 } return most(a = i, b = n) }", null),
        // What a struct says of its members is proved where it is made and at each write, and known where a member is read.
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low <= high fn size_of(s: Span) -> u32 { return i64(s.high) - s.low } fn f(n: u32 in 0..=9) -> u32 { return size_of(s = Span(low = n, high = 9)) }", n => 9 - n),
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low <= high fn f(n: u32 in 0..=9) -> u32 { let s = Span(low = n, high = 8) return s.high - s.low }", null),
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low <= high fn f(n: u32 in 0..=9) -> i32 { let s = Span(low = n, high = 8) else { return -1 } return s.high - s.low }", n => n > 8 ? -1 : 8 - n),
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low <= high fn f(n: u32 in 0..=9) -> i32 { var s = Span(low = 0, high = 9) s.low = n s.high = 9 return s.high - s.low }", n => 9 - n),
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low <= high fn f(n: u32 in 0..=9) -> i32 { var s = Span(low = 0, high = 9) s.high = n s.low = n return s.high - s.low }", n => 0),
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low <= high fn f(n: u32 in 0..=9) -> i32 { var s = Span(low = 1, high = 9) s.high = n return s.high }", null),
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low <= high fn f(n: u32 in 0..=9) -> i32 { var s = Span(low = 1, high = 9) s = Span(low = n - 5, high = n) return s.high - s.low }", n => 5),
        ("struct Span { low: i32 = 1 high: i32 = 0 } where low <= high fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        ("struct Span { low: i32 = 0 high: i32 = 0 } where low < high fn f(n: u32 in 0..=9) -> u32 { return n }", null),
        // Fixed-point numbers in steps, lane by lane; what is stored stops at the ends of its type.
        ("struct Box { least: fixed64x2 greatest: fixed64x2 } where all(least <= greatest) fn wide(b: Box) -> fixed64 in 0.. { return b.greatest.x - b.least.x } fn f(n: u32 in 0..=9) -> i64 { return floor(wide(b = Box(least = (n, 0), greatest = (9, 1)))) }", n => 9 - n),
        ("struct Box { least: fixed64x2 greatest: fixed64x2 } where all(least <= greatest) fn wide(b: Box) -> fixed64 in 0.. { return b.greatest.x - b.least.x } fn f(n: u32 in 0..=9) -> i64 { return floor(wide(b = Box(least = (n, 0), greatest = (8, 1)))) }", null),
        ("struct Box { least: fixed64x2 greatest: fixed64x2 } where all(least <= greatest) fn wide(b: Box) -> fixed64 in 0.. { return b.greatest.x - b.least.x } fn f(n: u32 in 0..=9) -> i64 { let at: fixed64x2 = (n, n) let half: fixed64x2 = (0.5, 1) return floor(wide(b = Box(least = at - half, greatest = at + half))) }", n => 1),
        ("struct Box { least: fixed64x2 greatest: fixed64x2 } where all(least <= greatest) fn wide(b: Box) -> fixed64 in 0.. { return b.greatest.x - b.least.x } fn f(n: u32 in 0..=9) -> i64 { let at: fixed64x2 = (n, n) return floor(wide(b = Box(least = at, greatest = at - (0, 0.5)))) }", null),
        ("fn left(bag: fixed64, taken: fixed64) -> fixed64 where taken + 0.5 <= bag and result >= 0.5 { return bag - taken } fn f(n: u32 in 0..=9) -> i64 { return floor(left(bag = 9.5, taken = n)) }", n => 9 - n),
        ("fn left(bag: fixed64, taken: fixed64) -> fixed64 where taken + 0.5 <= bag { return bag - taken } fn f(n: u32 in 0..=9) -> i64 { return floor(left(bag = 9.25, taken = n)) }", null),
        // One span cut to another, by `clamp` and by `min` and `max`.
        ("struct Span { low: u32 in 0..=99 = 0 high: u32 in 0..=99 = 0 } where low <= high fn near(whole: Span, at: u32, reach: u32) -> Span { let low = clamp(sat(at - reach), whole.low, whole.high) let high = clamp(sat(at + reach), low, whole.high) return Span(low = low, high = high) } fn f(n: u32 in 0..=9) -> u32 { let s = near(whole = Span(low = 2, high = 6), at = n, reach = 1) return s.low * 10 + s.high }", n => Math.Clamp(Math.Max(n - 1, 0), 2, 6) * 10 + Math.Clamp(n + 1, Math.Clamp(Math.Max(n - 1, 0), 2, 6), 6)),
        ("struct Span { low: u32 in 0..=99 = 0 high: u32 in 0..=99 = 0 } where low <= high fn near(whole: Span, at: u32, reach: u32) -> Span { let low = clamp(sat(at - reach), whole.low, whole.high) let high = min(max(sat(at + reach), low), whole.high) return Span(low = low, high = high) } fn f(n: u32 in 0..=9) -> u32 { let s = near(whole = Span(low = 2, high = 6), at = n, reach = 1) return s.low * 10 + s.high }", n => Math.Clamp(Math.Max(n - 1, 0), 2, 6) * 10 + Math.Clamp(n + 1, Math.Clamp(Math.Max(n - 1, 0), 2, 6), 6)),
        ("struct Span { low: u32 in 0..=99 = 0 high: u32 in 0..=99 = 0 } where low <= high fn near(whole: Span, at: u32, reach: u32) -> Span { let low = clamp(sat(at - reach), whole.low, whole.high) let high = min(sat(at + reach), whole.high) return Span(low = low, high = high) } fn f(n: u32 in 0..=9) -> u32 { let s = near(whole = Span(low = 2, high = 6), at = n, reach = 1) return s.low * 10 + s.high }", null),
        ("struct Span { low: u32 in 0..=99 = 0 high: u32 in 0..=99 = 0 } where low <= high fn near(whole: Span, at: u32, reach: u32) -> Span { let low = max(sat(at - reach), whole.low) let high = min(max(sat(at + reach), low), whole.high) return Span(low = low, high = high) } fn f(n: u32 in 0..=9) -> u32 { let s = near(whole = Span(low = 2, high = 6), at = n, reach = 1) return s.low * 10 + s.high }", null),
        ("struct Part { low: fixed64 = 0 high: fixed64 = 0 } where low <= high fn near(whole: Part, at: fixed64) -> Part { let low = clamp(at - 1, whole.low, whole.high) let high = clamp(at + 1, low, whole.high) return Part(low = low, high = high) } fn f(n: u32 in 0..=9) -> i64 { let s = near(whole = Part(low = 2, high = 6), at = n) return floor(s.low) * 10 + floor(s.high) }", n => Math.Clamp(Math.Max(n - 1, 0), 2, 6) * 10 + Math.Clamp(n + 1, Math.Clamp(Math.Max(n - 1, 0), 2, 6), 6)),
        // Relations that one turn of a loop leaves standing hold in every turn, and after it; a middle lies below its upper end.
        ("fn first(keys: [u8], key: u8) -> u64 where result <= length(keys) { var low: u64 = 0 var high = length(keys) while low < high bound 64 { let middle = low + (high - low) / 2 if keys[middle] < key { low = middle + 1 } else { high = middle } } return low } fn f(n: u32 in 0..=9) -> u64 { let v = stack([u8; 7]) for i in 0..7 { v[i] = i + 1 } return first(keys = v, key = u8(n)) }", n => n == 0 ? 0 : Math.Min(n - 1, 7)),
        ("fn f(n: u32 in 0..=9) -> u32 { var low: u32 = 0 var high = n while low < high bound 64 { let middle = (low + high) / 2 if middle < 4 { low = middle + 1 } else { high = middle } } return high - low + low }", n => Math.Min(n, 4)),
        ("fn f(n: u32 in 0..=9) -> u32 { var a: u32 = 0 var b = n for i in 0..3 { if b > 0 { b -= 1 } a += 1 } return b - a }", null),
        ("fn f(n: u32 in 0..=9) -> u32 { var a = n var b = n for i in 0..3 { a = b b = b + 1 } return b - a }", n => 1),
        ("fn f(n: u32 in 0..=9) -> u32 { var a = n var b = n while a < 20 bound 30 { b += 2 a += 1 if b > 15 { break } } return b - a }", n => { long a = n, b = n; while (a < 20) { b += 2; a++; if (b > 15) break; } return b - a; }),
        ("fn f(n: u32 in 0..=9) -> u32 { var a = n var b = n while a < 20 bound 30 { a += 1 if b > 15 { break } b += 2 } return b - a }", null),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - 9 return wrap(if d < 0 then 1u32 else 2u32) }", n => n < 9 ? 1 : 2),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - 9 return wrap(d / 2) }", n => (uint)((n - 9) / 2)),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - 9 return wrap(wrap(d) / 2) }", n => (uint)(n - 9) / 2),
        // Only the result of `wrap` is cut: to the type of the place, or to the widest type in it. A `wrap` or a conversion inside cuts there.
        ("fn f(n: u32 in 0..=9) -> u32 { let small: u8 = 7 return wrap(n + small * 100) }", n => n + 700),
        ("fn f(n: u32 in 0..=9) -> u64 { let big: u32 = 4294967295 let s = wrap(big * n) let t: u64 = wrap(big * n) return t ^ s }", n => (4294967295L * n) ^ (uint)(4294967295L * n)),
        ("fn f(n: u32 in 0..=9) -> u32 { let big: u32 = 4294967295 return wrap((big + n) / 2) }", n => (4294967295L + n) / 2),
        ("fn f(n: u32 in 0..=9) -> u32 { let big: u32 = 4294967295 return wrap(u8(big + n) * 3 + (if n < 4 then big + n else n * big)) }", n => (uint)((byte)(4294967295L + n) * 3L + (n < 4 ? 4294967295L + n : n * 4294967295L))),
        ("fn f(n: u32 in 0..=9) -> u8 { return wrap(n * 100) }", n => (byte)(n * 100)),
        ("fn f(n: u32 in 0..=9) -> bool { let d = n - 9 let q = d return q < 0 }", n => n < 9 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> u32 { let e = (n - 9) / 2 + 1 return wrap(e) }", null),
        ("fn f(n: u32 in 0..=9, w: u64) -> u64 { let e = n + w return wrap(e) }", null),
        ("fn f(n: u32 in 0..=9) -> bool { var m = n let d = m - 9 m = 0 return d < 0 }", n => n < 9 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - 9 else { return 7 } return wrap(d) }", null),
        // Behaviour handed to a function: what a block writes, from both arms of a branch, from a block in a block, and by a behaviour that is handed on.
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var all: u32 = 1 each(count = n, do = (i) { all = wrap(all * 3 + i) }) return all }", n => Turns(n, (all, i) => all * 3 + i, 1)),
        // What one block of a call changes, another may not take for what it was before the call, in whatever order they stand.
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { let v = stack([u32; 2]) var at: u32 = 0 var got: u32 = 0 both(count = n, first = (i) { got = v[at] }, second = (i) { at = 2000000 }) return got }", null),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { let v = stack([u32; 2]) var at: u32 = 0 var got: u32 = 0 both(count = n, first = (i) { at = 2000000 }, second = (i) { got = v[at] }) return got }", null),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var at: u32 = 1 var got: u32 = 0 both(count = n, first = (i) { got = wrap(got * 7 + at) }, second = (i) { at = wrap(at * 3 + i) }) return got }", n => { long at = 1, got = 0; for (var i = 0; i < n; i++) { if (i % 2 == 0) got = (uint)(got * 7 + at); else at = (uint)(at * 3 + i); } return got; }),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var all: u32 = 1 both(count = n, first = (i) { all = wrap(all * 3 + i) }, second = (i) { all = wrap(all * 5 + i) }) return all }", n => Turns(n, (all, i) => all * (i % 2 == 0 ? 3 : 5) + i, 1)),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var all: u32 = 0 var rows: u32 = 0 each(count = n, do = (y) { rows = wrap(rows + 1) each(count = n, do = (x) { all = wrap(all + x * y + rows) }) }) return wrap(all * 7 + rows) }", n => Turns(n, (all, y) => all + n * (n - 1) / 2 * y + n * (y + 1)) * 7 + n),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var all: u32 = 0 grid(count = n, do = (x, y) { all = wrap(all * 3 + x * 10 + y) }) return all }", n => Turns(n * n, (all, i) => all * 3 + i % n * 10 + i / n)),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var all: u32 = 0 on(count = n, do = (i) { all = wrap(all * 3 + i) }) return all }", n => Turns(2 * n, (all, i) => all * 3 + (i < n ? i : i - n + 1))),
        // What a function says of its result beside an argument falls with a block that writes what the argument was read from, and stands with any other.
        ("fn halved(a: u32, do: fn(i: u32)) -> u32 where result <= a { do(i = 0) return a / 2 } fn f(n: u32 in 0..=9) -> u32 { var x: u32 in 0..=9 = n var y: u32 = 0 let r = halved(a = x, do = (i) { y = 3 }) return wrap(u32(x - r) + y) }", n => n - n / 2 + 3),
        ("fn halved(a: u32, do: fn(i: u32)) -> u32 where result <= a { do(i = 0) return a / 2 } fn f(n: u32 in 0..=9) -> u32 { var x: u32 in 0..=9 = n let r = halved(a = x, do = (i) { x = 0 }) return x - r }", null),
        // The arguments are proved before a block of the call runs.
        ("fn apart(a: u32, b: u32, do: fn(i: u32)) -> u32 where a <= b { do(i = 0) return b - a } fn f(n: u32 in 0..=9) -> u32 { var x: u32 in 0..=9 = n var r: u32 = 0 if x <= 5 { r = apart(a = x, b = 5, do = (i) { x = 9 }) } return wrap(r * 10 + x) }", n => n <= 5 ? (5 - n) * 10 + 9 : n),
        // A behaviour handed on beside a block with values of its own, on either side.
        (Handing + "fn mixed(count: u32 in 0..=9, step: u32, do: fn(i: u32)) -> u32 { var own: u32 = 1 both(count = count, first = do, second = (i) { own = wrap(own * step + i) }) both(count = count, first = (i) { own = wrap(own * 3 + i) do(i = own) }, second = do) return own } "
            + "fn f(n: u32 in 0..=9) -> u32 { var all: u32 = 7 let own = mixed(count = n, step = 2, do = (i) { all = wrap(all * 5 + i) }) return wrap(own * 31 + all) }", n => {
            var (all, own) = (7u, 1u);
            for (uint i = 0; i < n; i++) if (i % 2 == 0) all = all * 5 + i; else own = own * 2 + i;
            for (uint i = 0; i < n; i++) if (i % 2 == 0) all = all * 5 + (own = own * 3 + i); else all = all * 5 + i;
            return unchecked(own * 31 + all);
        }),
        // A `let` that stands for its expression keeps what it was when the block changes the name in it.
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var m: u32 in 0..=9 = n let d = m - 5 var all: u32 = 0 each(count = 3, do = (i) { if d < 0 { all = wrap(all + 1) } m = 9 - i if d < 0 { all = wrap(all + 10) } }) return if d < 0 then wrap(all + 100) else all }", n => n < 5 ? 133 : 0),
        // A block's own buffer ends with each run: no view of it may stay behind.
        ("struct Holder { v: [u32] } " + Handing + "fn f(n: u32 in 0..=9) -> u32 { let a = stack([u32; 4]) let h = stack([Holder; 1]) h[0] = Holder(v = a[..]) each(count = n, do = (i) { let s = stack([u32; 4]) h[0] = Holder(v = s[..]) }) return h[0].v[0] else 0 }", null),
        // A function that asks for a fact cannot stand by its name; a block that asks first may call it.
        (Handing + "fn less(v: u32) -> u32 where v > 0 { return v - 1 } fn f(n: u32 in 0..=9) -> u32 { return twice(v = n, by = less) }", null),
        (Handing + "fn less(v: u32) -> u32 where v > 0 { return v - 1 } fn f(n: u32 in 0..=9) -> u32 { return twice(v = n, by = (v) { if v > 0 { less(v = v) } else { 5 } }) }", n => n switch { 0 => 4, 1 => 5, _ => n - 2 }),
        // A function by its name, as a block that only calls it.
        (Handing + "fn thirds(v: u32) -> u32 { return v / 3 } fn f(n: u32 in 0..=9) -> u32 { return wrap(twice(v = n * 11, by = thirds) + 1) }", n => n * 11 / 3 / 3 + 1),
        (Handing + "fn thirds(v: u32 in 0..=9) -> u32 { return v / 3 } fn f(n: u32 in 0..=9) -> u32 { return twice(v = n, by = thirds) }", null),
        // A value of a block, a call that ends early, and the same call twice: a callee over plain values alone changes nothing, and its block does.
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var asked: u32 = 0 let at = until(count = n, stop = (i) { asked = wrap(asked + 1) i * i > 10 }) return at * 100 + wrap(asked) }", null),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var asked: u32 = 0 let at = until(count = n, stop = (i) { asked = wrap(asked + 1) i * i > 10 }) return wrap(at * 100 + asked) }", n => n > 4 ? 405 : 5000 + n),
        // The number they are given has no range of its own, so that both calls look the same to value numbering.
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var many: u32 = 0 let big = wrap(n * 3000000000) let a = twice(v = big, by = (v) { many = wrap(many + 1) v / 2 }) let b = twice(v = big, by = (v) { many = wrap(many + 1) v / 2 }) return wrap(a / 7 + b / 5 + many) }", n => (uint)(n * 3000000000) / 4 / 7 + (uint)(n * 3000000000) / 4 / 5 + 4),
        // A block changes memory, a struct, and a variable whose range an index trusts after the call. What it knew before the call is forgotten.
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { let list = stack([u32; 9]) var many: u32 in 0..=9 = 0 each(count = n, do = (i) { if i % 3 != 0 and many < 9 { list[many] = i many += 1 } }) var all: u32 = 0 for k in 0..many { all = wrap(all * 10 + list[k]) } return all }", n => Turns(n, (all, i) => i % 3 != 0 ? all * 10 + i : all)),
        ("struct Two { a: u32 b: bool } " + Handing + "fn f(n: u32 in 0..=9) -> u32 { var t = Two(a = 1, b = false) for k in 0..n { each(count = k, do = (i) { t.b = not t.b if t.b { t.a = wrap(t.a * 3 + i) } }) } return if t.b then t.a else wrap(t.a + 100) }", n => {
            var (a, b) = (1L, false);
            for (var k = 0; k < n; k++) for (var i = 0; i < k; i++) if (b = !b) a = (uint)(a * 3 + i);
            return b ? a : (uint)(a + 100);
        }),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { let v = stack([u32; 1]) var x: u32 in 0..=9 = 0 each(count = n, do = (i) { x = i }) return v[x] }", null),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { let v = stack([u32; 1]) var x: u32 in 0..=9 = 0 var y: u32 in 0..=9 = 0 each(count = n, do = (i) { x = i y = i }) if x > 0 { return 1 } return v[y] }", null),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { var many: u32 = 0 each(count = n, do = (i) { many += 1 }) return many }", null),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { each(count = n, do = (i) { if i == 3 { return } }) return n }", null),
        (Handing + "fn f(n: u32 in 0..=9) -> u32 { let v = stack([u32; 1]) v[0] = 7 let was = v[0] each(count = n, do = (i) { v[0] = wrap(v[0] + i) }) return wrap(was * 100 + v[0]) }", n => 707 + n * (n - 1) / 2),
        ("fn fill(count: u32 in 0..=9, v: &[u32], do: fn(i: u32)) { for i in 0..count { v[0] = i * 2 else { return } do(i = i) } } fn f(n: u32 in 0..=9) -> u32 { let v = stack([u32; 1]) var all: u32 = 0 v[0] = 5 let first = v[0] fill(count = n, v = v, do = (i) { all = wrap(all + v[0] + first) }) return all }", n => n * (n - 1) + 5 * n),
        // Rows of a constant, as numbers and as text, read cell by cell and a row at a time.
        ("const t: [[u8; 5]; 2] = [\"abcde\", [1, 2, 3, 4, 5]] fn f(n: u32 in 0..=9) -> u32 { return u32(t[n / 5][n % 5]) }", n => n < 5 ? 'a' + n : n - 4),
        ("const t: [[u16; 3]; 3] = [for y in 0..3 { [for x in 0..3 { u16(y * 300 + x) }] }] fn f(n: u32 in 0..=9) -> u32 { let v = t[n / 3][n % 3] else 7 return u32(v) }", n => n < 9 ? n / 3 * 300 + n % 3 : 7),
        ("const t: [[u8; 5]; 2] = [\"abcde\", \"fghij\"] fn row(v: [u8], i: u32) -> u8 { return v[i] else 0 } fn f(n: u32 in 0..=9) -> u32 { return u32(row(v = t[n / 5], i = n % 5)) }", n => 'a' + n),
        // A value after `else`: outside a table on either side, a difference below zero, and one after another.
        ("const t: [u8; 4] = [5, 6, 7, 8] fn f(n: u32 in 0..=9) -> u32 { let v = t[n - 3] else 90 return u32(v) }", n => n is >= 3 and < 7 ? n + 2 : 90),
        ("fn f(n: u32 in 0..=9) -> u32 { return n - 4 else 90 }", n => n >= 4 ? n - 4 : 90),
        ("const t: [u8; 4] = [5, 6, 7, 8] fn f(n: u32 in 0..=9) -> u32 { let v = t[n] else t[n - 5] else 90 return u32(v) }", n => n < 4 ? n + 5 : n is >= 5 and < 9 ? n : 90),
        // What fails inside an argument is a check of `a` too, whatever the argument is, and gives the next value, not the block; the last one may be `none`.
        (Perhaps + "fn f(n: u32 in 0..=9) -> u32 { return odd(v = odd(v = n)) else 90 }", n => n % 2 == 1 ? n : 90),
        (Perhaps + "fn f(n: u32 in 0..=9) -> u32 { return odd(v = n - 1) else 90 }", n => n > 0 && n % 2 == 0 ? n - 1 : 90),
        (Perhaps + "fn f(n: u32 in 0..=9) -> i32 { return odd(v = n) else third(v = n - 1) else n - 20 }", n => n % 2 == 1 ? n : n > 0 && (n - 1) % 3 == 0 ? (n - 1) * 10 : n - 20),
        (Perhaps + "fn f(n: u32 in 0..=9) -> u32 { let x: u32 = odd(v = odd(v = n)) else third(v = n) else { return 7 } return x }", n => n % 2 == 1 ? n : n % 3 == 0 ? n * 10 : 7),
        (Perhaps + "fn g(n: u32 in 0..=9) -> u32? { return odd(v = odd(v = n)) else third(v = n) } fn f(n: u32 in 0..=9) -> u32 { return g(n = n) else 95 }", n => n % 2 == 1 ? n : n % 3 == 0 ? n * 10 : 95),
        // A limit of `clamp` that fits only where the whole is exact gives the number beside it no type.
        ("const most: u32 = 3 fn f(n: u32 in 0..=9) -> u32 { return clamp(1, min(most, n - 1), n + 3) }", n => Math.Max(1, Math.Min(3, n - 1))),
        // A dividend that is negative only by a little, by a number and by a name: the machine may divide without a sign only what is never negative.
        ("fn f(n: u32 in 0..=9) -> i32 { let a: i32 = n - 9 return a / 4 }", n => (n - 9) / 4),
        ("fn f(n: u32 in 0..=9) -> i32 { let a: i32 = n - 9 let b: i32 in 1..=3 = n % 3 + 1 return a / b * 16 + a % b }", n => (n - 9) / (n % 3 + 1) * 16 + ((n - 9) % (n % 3 + 1))),
        ("fn f(n: u32 in 0..=9) -> i64 { let a: i64 = n - 9 let b: i64 in 1..=3 = n % 3 + 1 return a / b * 16 + a % b }", n => (n - 9) / (n % 3 + 1) * 16 + ((n - 9) % (n % 3 + 1))),
        ("fn f(n: u32 in 0..=9) -> i32 { let a: i8 = n - 9 let b: i8 in 1..=3 = n % 3 + 1 return a / b }", n => (n - 9) / (n % 3 + 1)),
        ("fn f(n: u32 in 0..=9) -> i32 { let a: i32 = n let b: i32 in 1..=3 = n % 3 + 1 return a / b * 16 + a % b }", n => n / (n % 3 + 1) * 16 + n % (n % 3 + 1)),
        // A constant part that overflows the operand type (`32 - 72` in `u32`) is exact in the whole, which is proved to fit.
        ("fn f(n: u32 in 0..=9) -> u32 { let split = (n + 17) * (n - (32 - 72)) let t: u32 = split return t }", n => (n + 17) * (n + 40)),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - (30 - 32) - 4 let t: u32 = d else { return 7 } return t }", n => n < 2 ? 7 : n - 2),
        // A typed place takes a whole number of any whole type that is proved to fit, and only the result has to: as a result, an argument, a member,
        // a typed `let`, an assignment, the ends of a loop and either side of a value's `else`.
        ("fn f(n: u32 in 0..=9) -> u8 { return max(n - 4, 0) }", n => Math.Max(n - 4, 0)),
        ("fn take(i: i32 in 0..=9) -> i32 in 0..=9 { return i } fn f(n: u32 in 0..=9) -> i32 { return take(i = n) + take(i = (n + 200) - 200) }", n => 2 * n),
        ("struct Pair { a: u8 b: i16 } fn f(n: u32 in 0..=9) -> i64 { let p = Pair(a = n * 20, b = n - 9) return p.a * p.b }", n => n * 20 * (n - 9)),
        ("fn f(n: u32 in 0..=9) -> i32 { let d: i32 = n - 9 var least: i8 = 0 least = d - 1 return least }", n => n - 10),
        ("fn f(n: u32 in 0..=9) -> u64 { var t: u64 = 0 for i: u8 in 0..n { t += i } return t }", n => n * (n - 1) / 2),
        ("fn f(n: u32 in 0..=9) -> u8 { return n * 50 - 100 else n - 1 else 90 }", n => n is >= 2 and <= 7 ? n * 50 - 100 : n > 0 ? n - 1 : 90),
        // What is taken from the room left fits into it, asked in a condition, returned by a function and through a `let`.
        ("fn f(n: u32 in 0..=9) -> u32 in 0..=9 { let more = n / 2 if more > 9 - n { return 0 } return n + more }", n => n + n / 2 <= 9 ? n + n / 2 : 0),
        ("fn most(room: u32 in 0..=9) -> u32 in 0..=room { return min(room, 4) } fn f(n: u32 in 0..=9) -> u32 in 0..=9 { var bag: u32 in 0..=9 = n bag += most(room = 9 - bag) return bag }", n => Math.Min(n + 4, 9)),
        // Room of a length known only here: clear each time it is made, as long as it says, and none of it past its end.
        ("fn f(n: u32 in 0..=9) -> u32 { var seen: u32 = 0 for turn in 0..3 { let room = stack([u32; n]) for i in 0..length(room) { if room[i] != 0 { seen = wrap(seen + 1) } } for i in 0..length(room) { room[i] = 7 } } return seen }", n => 0),
        ("fn f(n: u32 in 0..=9) -> u64 { let a = stack([u8; n]) let b = stack([u64; n + 1]) for i in 0..n { a[i] = i + 1 b[i + 1] = a[i] } return length(a) * 1000 + min(b[n], 99) * 10 + min(b[0], 9) }", n => n * 1010),
        ("fn f(n: u32 in 0..=9) -> u32 { let room = stack([u32; n]) return room[n] }", null),
        // A value with `else` in brackets stands wherever a value does: in an argument, a sum, a condition and a lane.
        ("const t: [u8; 4] = [5, 6, 7, 8] fn half(v: i32 in 0..=255) -> i32 in 0..=127 { return v / 2 } fn f(n: u32 in 0..=9) -> i32 { return half(v = (t[n] else 90)) + (t[n] else 1) }", n => n < 4 ? (n + 5) / 2 + n + 5 : 46),
        ("const t: [u8; 4] = [5, 6, 7, 8] fn f(n: u32 in 0..=9) -> u32 { if (t[n] else 0) > 6 and (t[n - 1] else 0) < 7 { return 1 } return 0 }", n => n == 2 ? 1 : 0),
        ("const t: [u8; 4] = [5, 6, 7, 8] fn f(n: u32 in 0..=9) -> i32 { let v: i32x2 = ((t[n] else 0), n) return v.x * v.y }", n => n < 4 ? (n + 5) * n : 0),
        // A parameter of one type whose lanes alone are open is a typed place.
        ("fn same(x: i32xN) -> i32xN where N in 1..=4 { return x } fn f(n: u32 in 0..=9) -> i32 { return same(x = n) }", n => n),
        // Of two whole types the one that holds every value of the other is the type of an untyped `let` over both, and a shift counts in any.
        ("fn f(n: u32 in 0..=9) -> u64 { let big: u64 = 4294967290 let s = big + n let x = s ^ n let y = (x >> n) << n return wrap(y * n + s) }", n => (long)(((((4294967290UL + (ulong)n) ^ (ulong)n) >> (int)n) << (int)n) * (ulong)n + 4294967290UL + (ulong)n)),
        ("fn f(n: u32 in 0..=9) -> i64 { let a: i64 = -5 let s = a * n - 7u8 return s }", n => -5 * n - 7),
        ("fn f(n: u32 in 0..=9) -> i64 { let a: i32 = -5 let s = a + n return s }", null),
        // An integer that `float32` holds exactly goes into it by itself, in a formula, an argument, a lane and an arm of an `if`.
        ("fn g(n: u32 in 0..=9) -> float32 { let half = n * 0.5 let two: float32x2 = (n, 0.25) return max(half, n) + two.x * two.y + (if n < 4.5 then n else 0.5) } fn f(n: u32 in 0..=9) -> bool { return g(n = n) == g(n = 9 - (9 - n)) and g(n = n) > 6 }", n => n * 1.25 + (n < 5 ? n : 0.5) > 6 ? 1 : 0),
        ("fn h(x: float32) -> float32 { return x * 2 } fn f(n: u32 in 0..=9) -> bool { return h(x = n) > 9 }", n => n * 2 > 9 ? 1 : 0),
        // A number that is proved to name a variant is the variant; any other gives none, one that wraps onto a variant's number too.
        ("enum Suit: u8 { clubs = 0 diamonds = 1 hearts = 2 spades = 3 } fn f(n: u32 in 0..=9) -> u32 { let s = Suit(n / 3) return if s == .hearts then 1 else 0 }", n => n / 3 == 2 ? 1 : 0),
        ("enum Suit: u8 { clubs = 0 diamonds = 1 hearts = 2 spades = 3 } fn f(n: u32 in 0..=9) -> u32 { let s = Suit(n * 64 + 1) else { return 9 } let t = Suit(n - 5) else { return u32(s) } return u32(t) * 10 + u32(s) }", n => n == 0 ? 1 : 9),
        ("enum Odd: u8 { one = 1 three = 3 five = 5 } fn f(n: u32 in 0..=9) -> u32 { let s = Odd(n) else { return 0 } return u32(s) }", n => n is 1 or 3 or 5 ? n : 0),
        // A hole between two variants names none, at the number itself, and beside numbers below zero.
        ("enum Gap: u8 { a = 0 b = 2 c = 3 } fn f(n: u32 in 0..=9) -> u32 { let g = Gap(n % 3) else { return 9 } return u32(g) }", n => n % 3 == 1 ? 9 : n % 3),
        ("enum Way: i8 { down = -1 flat = 0 up = 1 } fn f(n: u32 in 0..=9) -> i32 { let w = Way(n % 3 - 1) return i32(w) }", n => n % 3 - 1),
        ("enum Way: i8 { down = -1 flat = 0 up = 1 } fn f(n: u32 in 0..=9) -> i32 { let w = Way(n % 4 - 1) else { return 9 } return i32(w) }", n => n % 4 == 3 ? 9 : n % 4 - 1),
        ("enum Way: i8 { down = -1 flat = 0 up = 1 } fn f(n: u32 in 0..=9) -> i32 { let w = Way(n % 4 - 1) return i32(w) }", null),
        // Up to 2^24 either way `float32` holds every integer, the last one too; one past it is refused.
        ("fn g(n: u32 in 0..=16777216) -> float32 { return n } fn f(n: u32 in 0..=9) -> bool { return g(n = n + 16777207) - g(n = 16777207) == n }", _ => 1),
        ("fn g(n: i32 in -16777216..=0) -> float32 { return n } fn f(n: u32 in 0..=9) -> bool { return g(n = n - 16777216) - g(n = -16777216) == n }", _ => 1),
        ("fn g(n: i32 in -16777217..=0) -> float32 { return n } fn f(n: u32 in 0..=9) -> bool { return g(n = n - 16777217) < 0 }", null),
        // Room for structs starts each of them with its members' defaults.
        ("struct Card { suit: u32 = 7 rank: u32 in 1..=13 = 1 } struct Hand { a: Card b: Card = Card(suit = 2, rank = 5) n: i64 } fn f(n: u32 in 0..=9) -> u32 { var s: u32 = 0 for turn in 0..2 { let hands = stack([Hand; n]) for i in 0..n { s = wrap(s + hands[i].a.suit * 100 + hands[i].a.rank * 10 + hands[i].b.rank) hands[i].a.rank = 9 hands[i].n = 3 } } return s }", n => n * 2 * 715),
        // What is shifted takes the type of the place, not that of the count.
        ("fn f(n: u32 in 0..=9) -> u64 { let seen: u64 = 5 return seen | (1 << (n * 6)) }", n => 5 | 1L << (int)n * 6),
        // A `let` without a type is a place of the type of its operands: only its value has to fit there, however it is made.
        ("fn f(n: u32 in 0..=9) -> u32 { let apart = abs(n - 4) return apart }", n => Math.Abs(n - 4)),
        ("fn f(n: u32 in 0..=9) -> u8 { let heat: u8 = n * 20 let left = max(heat - 90, 0) var more = min(left - 5, 40) else { return 99 } more = more + 1 return more }", n => n * 20 - 95 < 0 ? 99 : Math.Min(n * 20 - 95, 40) + 1),
        ("fn f(n: u32 in 0..=9) -> i32 { let far: i32 = 2147483640 let more: i32 = n let mid = (far + more) / 2 return mid }", n => (2147483640L + n) / 2),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = max(n, 3) - 4 return d }", null),
        // The arms of an `if` meet so, and what `min`, `max` and `clamp` take.
        ("fn f(n: u32 in 0..=9) -> u64 { let big: u64 = 4294967296 let s = if n < 4 then big + n else n - 4 return s }", n => n < 4 ? 4294967296 + n : n - 4),
        ("fn f(n: u32 in 0..=9) -> u64 { let big: u64 = 4294967296 let few: u8 = 6 let m = min(few, big, n) let w = max(few, big * n) return wrap(w * 10 + m) }", n => Math.Max(6, 4294967296 * n) * 10 + Math.Min(6, n)),
        ("fn f(n: u32 in 0..=9) -> u64 { let x: u8 = 250 let top: u64 = 200 + n * 10 let m = clamp(x, n, top) return m }", n => Math.Min(250, 200 + n * 10)),
        ("fn f(n: u32 in 0..=9) -> i64 { let a: i32 = -5 let s = if n < 4 then a else n return s }", null),
        // It never chooses a version: that is left to the arguments of one type, the expected result and bare numbers.
        ("fn wide(a: T, b: T) -> u32 where T in integer { return bits(T) + (if a == b then 1 else 0) } fn f(n: u32 in 0..=9) -> u32 { let y: u64 = 1 return wide(a = n + y, b = 5u32) }", n => n == 4 ? 33 : 32),
        ("fn low(a: T, b: T) -> T where T in integer { return min(a, b) } fn f(n: u32 in 0..=9) -> u32 { let y: u64 = 1 let r: u32 = low(a = n + y, b = 5) return r }", n => Math.Min(n + 1, 5)),
        ("fn wide(a: T, b: T) -> u32 where T in integer { return bits(T) + (if a == b then 1 else 0) } fn f(n: u32 in 0..=9) -> u32 { let y: u64 = 1 return wide(a = n + y, b = 5) }", null),
        // `abs` over lanes is exact where it is compared or added, the least number of the type included.
        ("fn f(n: u32 in 0..=9) -> bool { let a: i32x2 = (if n == 3 then -2147483648 else -5, 4) let b: i32x2 = (n, n) return all(abs(a) + a >= b - 2) and sum(abs(a)) > 2147483650 }", n => 0),
        ("fn f(n: u32 in 0..=9) -> bool { let a: i32x2 = (if n == 3 then -2147483648 else -5, 4) return sum(abs(a)) > 2147483650 and any(abs(a) > 2147483647) }", n => n == 3 ? 1 : 0),
        // Two structs are equal if every member is, whatever kind of member differs, in a local and behind a reference.
        ("enum At { floor shelf(u8 in 0..=9) } struct Tile { kind: u8 at: i32x2 on: bool } struct Deep { tile: Tile place: At n: i64 } fn f(n: u32 in 0..=9) -> u32 { let a = Deep(tile = Tile(kind = 1, at = (2, 3), on = true), place = .shelf(4), n = 5) let b = Deep(tile = Tile(kind = if n == 1 then 0 else 1, at = (if n == 2 then 0 else 2, if n == 3 then 0 else 3), on = n != 4), place = if n == 5 then .floor else if n == 6 then .shelf(5) else .shelf(4), n = if n == 7 then 0 else 5) let d = stack(Deep) d = b if (a == b) == (a != b) or (a == b) != (d == a) { return 9 } return if a == b then 1 else 0 }", n => n is >= 1 and <= 7 ? 0 : 1),
        // A `let` over lanes, members and elements stands for its expression as one over names does, and keeps what it was when they change.
        ("fn f(n: u32 in 0..=9) -> bool { let d: u32x2 = (n, 4) let x = d.x - d.y return x < 0 }", n => n < 4 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> bool { var d: u32x2 = (n, 4) let x = d.x - d.y d.x = 9 return x < 0 }", n => n < 4 ? 1 : 0),
        ("struct Body { at: i32x2 heat: u32 } fn f(n: u32 in 0..=9) -> i32 { let b = Body(at = (n, 2147483647), heat = n) let x = b.at.y + b.at.x let y = b.heat - 5 if x > 2147483650 and y < 0 { return 1 } return 0 }", n => n == 4 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> bool { let v = stack([u32; 10]) v[n] = n let x = v[n] - 7 v[n] = 9 return x < 0 }", n => n < 7 ? 1 : 0),
        // The elements of a constant have the range of what is written there, each lane and each member its own.
        ("const t: [[i32x2; 5]; 2] = [for y in 0..2 { [for x in 0..5 { (x * 1000000, y - 1) }] }] fn f(n: u32 in 0..=9) -> i32 in 0..=1 { return -t[n / 5][n % 5].y }", n => 1 - n / 5),
        // Two vectors are equal if every lane is, exact as a sum of them is, and differ if any lane does.
        ("fn f(n: u32 in 0..=9) -> bool { let a: i32x2 = (n, 4) let b: i32x2 = (4, n) return a == b }", n => n == 4 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> bool { let a: i32x2 = (n, 2147483647) let b: i32x2 = (3, 2147483647) let differs = a + a != b + b return differs }", n => n != 3 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> bool { let v = i32x4(i32(n) - 5) return v == 0 or v != i32x4(v.x) or v == (2, 2, 2, 2) }", n => n is 5 or 7 ? 1 : 0),
        // Limits that move together keep their order, in whole numbers and in a formula.
        ("fn f(n: u32 in 0..=9) -> i32 { let mid = 12 - i32(n) return clamp(n * 3, mid - 4, mid + 4) }", n => Math.Clamp(n * 3, 8 - n, 16 - n)),
        ("fn f(n: u32 in 0..=9) -> i64 { let mid: fixed64 = n * 1.5 return raw(clamp(fixed64(n) * 4, mid - 4, mid + 4)) }", n => Math.Min(n * 8, 3 * n + 8) * 32768),
        // Versions are chosen by the types of the arguments, and bare numbers join them.
        ("fn low(a: T, b: T) -> T where T in integer { return min(a, b) } fn f(n: u32 in 0..=9) -> u32 { return low(a = n, b = 5) }", n => Math.Min(n, 5)),
        ("fn low(a: T, b: T) -> T where T in integer { return min(a, b) } fn f(n: u32 in 0..=9) -> u8 { return low(a = n, b = 5u8) }", null),
    ];

    /// <summary>Single-lane <c>sum(a)</c> equals that lane and defers like a scalar; multi-lane comparisons remain rejected.</summary>
    static readonly (string Text, bool Accepted)[] Lanes = [
        ("fn f(a: TxN, s: T) -> bool where T in i32, i64, N in 1..=1 { let q = (a + sum(a)) return all(q <= a) or s >= 0 }", true),
        ("fn f(a: TxN, b: TxN, s: T) -> bool where T in i32, i64, N in 1..=1 { let q = (a * sum(b)) return all(q <= a) or s >= 0 }", true),
        ("fn f(a: TxN, b: TxN, s: T) -> bool where T in i32, i64, N in 1..=1 { let q = (b - sum(a)) return all(q <= a) or s >= 0 }", true),
        ("fn f(a: T, b: T, s: T) -> bool where T in i32, i64 { let q = (a * b) return q <= a or s >= 0 }", true),
        ("fn f(a: TxN, s: T) -> bool where T in i32, i64, N in 2..=2 { let q = (a + sum(a)) return all(q <= a) or s >= 0 }", false),
        ("fn f(a: TxN, b: TxN, s: T) -> bool where T in i32, i64, N in 3..=3 { let q = (b - sum(a)) return all(q <= a) or s >= 0 }", false),
    ];

    public static void Check(Random rng, int seed, int modules) {
        foreach (var (text, accepted) in Lanes) {
            var made = new Session { LetsPlant = Plant }.Compile([new Source("lanes.puck", $"raw module X\n{text}\n")], false);
            Assert.True(made.Succeeded == accepted, $"seed {seed}: the rule {(accepted ? "accepts" : "refuses")} it, and the checker {(made.Succeeded ? "accepts" : "refuses")} it:\n{text}\n{string.Join('\n', made.All.Take(2))}");
        }
        foreach (var (text, value) in Fixed) {
            var made = new Session { LetsPlant = Plant }.Compile([new Source("fixed.puck", $"raw module X\n{text}\n")], false);
            Assert.True(made.Succeeded == value is not null, $"seed {seed}: the rule {(value is null ? "refuses" : "accepts")} it, and the checker {(made.Succeeded ? "accepts" : "refuses")} it:\n{text}\n{string.Join('\n', made.All.Take(2))}");
            if (value is null) continue;
            // A build kept on disk holds PIR as text.
            var said = Pir.Printer.Print(made.Modules["X"].Pir!);
            Assert.Equal(said, Pir.Printer.Print(Pir.Parser.Parse(said)), $"seed {seed}: the PIR read back from its text:\n{text}");
            using var native = Native.Load(Inliner.Run(made.Modules["X"].Pir!, ["f"]), ["f"]);
            for (long n = 0; n <= 9; n++) {
                Assert.True(native.Call("f", [n]) == value(n), $"seed {seed}: at n = {n} it gives {native.Call("f", [n])}, the rule {value(n)}:\n{text}");
            }
        }
        var (splits, same, refused, grown, whole, parted, worst) = (0, 0, 0, 0, 0, 0, 0);
        // The twins with cases over n's whole range.
        var twins = Twins.Select((t, i) => (Text: string.Format(TwinHeader, i, t.Type, t.Body.Replace(";", " ")), Cases: (Func<int, long[]>)(run => [run % 10, rng.NextInt64(0, 1L << 32), rng.NextInt64() ^ ((long)rng.Next(2) << 63), rng.Next(-9, 10), rng.NextInt64(-2L << 16, (2L << 16) + 1)]))).ToList();
        Judge(twins, TwinHelpers, "twins");
        for (var m = 0; m < modules; m++) {
            var maker = new WidthLaws.Maker(rng);
            var made = Enumerable.Range(0, 20).Select(maker.Function).ToList();
            Judge([.. made.Select((f, i) => (System.Text.RegularExpressions.Regex.Replace(f.Text, @"^export fn f\d+\(", $"fn f{i}("), (Func<int, long[]>)(run => [.. f.Ends.Select(e => (long)Any(rng, e, run))])))], "", "width");
        }
        // The dearest one is left out: alone it may be longer (`Dearer`), and among the few functions of a short run it would decide by itself.
        Assert.True(parted - worst <= whole * (1 + Dearer), $"seed {seed}: functions with a part moved into a `let` take {parted} instructions and stack accesses in total, and {whole} without");
        Assert.True(modules < 10 || splits > modules * 10 && same > modules, $"seed {seed}: {splits} splits and {same} matched; too few to verify");
        Console.WriteLine($"front/formulas: {splits} subexpressions moved into `let` ({same} matched, {refused} refused); {parted} instructions in total against {whole} without, at most {grown} more in one");

        void Judge(List<(string Text, Func<int, long[]> Cases)> functions, string helpers, string from) {
            var all = new List<(string Text, int Of, string Moved)>();
            foreach (var (text, _) in functions) {
                var of = all.Count;
                all.Add((text, -1, ""));
                foreach (var (split, moved) in Splits(text, of)) all.Add((split, of, moved));
            }
            // Name each function by its line, so that a refused one can be left out by its line.
            string[] lines = [.. all.Select((f, i) => System.Text.RegularExpressions.Regex.Replace(f.Text, @"^fn f\d+\(", $"fn g{i}("))];
            var fit = Enumerable.Range(0, lines.Length).ToHashSet();
            var why = new Dictionary<int, string>();
            Compiled c;
            Compiled Made(HashSet<int> of) {
                try {
                    return new Session { LetsPlant = Plant }.Compile([new Source("split.puck", $"raw module X\n{string.Join('\n', lines.Select((l, i) => of.Contains(i) ? l : ""))}\n{helpers}")], false);
                } catch (Exception e) when (e is not LawFailure) {
                    // Name the program: compile each line alone until one throws.
                    var bad = of.Order().FirstOrDefault(i => { try { new Session().Compile([new Source("one.puck", $"raw module X\n{lines[i]}\n{helpers}")], false); return false; } catch (Exception) { return true; } });
                    throw new LawFailure($"seed {seed}: the compiler throws ({e.Message}) on:\n{lines[bad]}");
                }
            }
            while (!(c = Made(fit)).Succeeded) {
                foreach (var d in c.All) {
                    var line = d.Source.Position(d.Span.Start).Line - 2;
                    Assert.True(line >= 0 && line < lines.Length, $"seed {seed}: a problem outside the {from} functions: {d}");
                    fit.Remove(line);
                    why.TryAdd(line, d.Code);
                }
            }
            string[] roots = [.. fit.Order().Select(i => $"g{i}")];
            if (roots.Length == 0) return;
            using var native = Native.Load(Inliner.Run(c.Modules["X"].Pir!, roots), roots);
            // A let that stands for its expression emits no store to the local. Check its cost against the inline form.
            var stored = c.Modules["X"].Symbol!.Functions.Where(f => f.Body.Any(s => s is Store { Place.Root.Name: "split" })).Select(f => f.Name).ToHashSet();
            var cases = new Dictionary<int, long[][]>();
            for (var i = 0; i < all.Count; i++) {
                if (all[i].Of < 0) continue;
                splits++;
                var of = all[i].Of;
                // Pure arithmetic expressions (+ - * over immutable names and literals) defer in a `let` and must remain accepted.
                var ring = Ring(all[i].Moved);
                // Moving the only fallible expression out of an `else` statement triggers T032 for the now-unused `else`.
                Assert.True(fit.Contains(i) || !fit.Contains(of) || !ring || why.GetValueOrDefault(i) == "T032", $"seed {seed}: moving arithmetic expression into `let` caused refusal ({why.GetValueOrDefault(i)}):\n{lines[of]}\n{lines[i]}");
                if (!fit.Contains(i)) { refused++; continue; }
                if (!fit.Contains(of)) continue;  // A split may pass where the unsplit expression fails; it cannot alter an accepted answer.
                if (ring && !stored.Contains($"g{i}") && native.Code is { } code && code.Functions.Any(f => f.Name == $"g{of}") && code.Functions.Any(f => f.Name == $"g{i}")) {
                    var (a, b) = (Size(code, $"g{of}"), Size(code, $"g{i}"));
                    // A stack access counts as an instruction more than it is.
                    (whole, parted, grown) = (whole + a.Count + a.Spills, parted + b.Count + b.Spills, Math.Max(grown, b.Count - a.Count));
                    worst = Math.Max(worst, b.Count + b.Spills - a.Count - a.Spills);
                }
                var function = functions[all.Take(of + 1).Count(f => f.Of < 0) - 1];
                var runs = cases.TryGetValue(of, out var known) ? known : cases[of] = [.. Enumerable.Range(0, Runs).Select(function.Cases)];
                foreach (var args in runs) {
                    var (one, two) = (native.Call($"g{of}", args), native.Call($"g{i}", args));
                    Assert.True(one == two, $"seed {seed}: extracted `let` changed result for ({string.Join(", ", args)}): {one} vs. {two}:\n{lines[of]}\n{lines[i]}");
                }
                same++;
            }
        }
    }

    /// <summary>The share by which functions with a standing `let` may be longer in all. One alone may be: a `let` names a value, which is worked out where
    /// it stands, before a branch that may not need it, and lives in a register until it is read, as a typed `let` does. Where registers run out it
    /// goes to the stack.</summary>
    const double Dearer = 0.02;

    /// <summary>Checks whether <paramref name="moved"/> is an arithmetic expression (<c>+ - *</c> and parentheses over names and numbers, no calls).</summary>
    static bool Ring(string moved) => System.Text.RegularExpressions.Regex.IsMatch(moved, @"^[\sA-Za-z0-9_()+\-*]+$")
        && !System.Text.RegularExpressions.Regex.IsMatch(moved, @"[A-Za-z0-9_]\s*\(") && System.Text.RegularExpressions.Regex.IsMatch(moved, @"[+\-*]")
        && System.Text.RegularExpressions.Regex.IsMatch(moved, @"\b[A-Za-z_]\w*\b")
        // Require a single operand type across all identifiers.
        && System.Text.RegularExpressions.Regex.Matches(moved, @"\b[A-Za-z_]\w*\b").Select(m => TwinTypes.GetValueOrDefault(m.Value, "one")).Distinct().Count() <= 1;

    static readonly Dictionary<string, string> TwinTypes = new() { ["n"] = "u32", ["big"] = "u32", ["far"] = "u64", ["s"] = "i32", ["p"] = "fixed64" };

    /// <summary>The instruction count of a function's code and its accesses to the stack (spills and reloads).</summary>
    static (int Count, int Spills) Size(Puck.Compiler.X64.MachineCode code, string name) {
        var at = code.Function(name);
        var (count, spills) = (0, 0);
        for (var p = at.Offset; p < at.Offset + at.Size;) {
            var i = Puck.Compiler.X64.Instruction.Read(code.Text, p);
            count++;
            spills += i.Memory && i.Base is 4 or 5 ? 1 : 0;
            p = i.Next;
        }
        return (count, spills);
    }

    /// <summary>Each whole-number part of each statement of <paramref name="text"/>, moved into a `let` of its own just before the statement.</summary>
    static IEnumerable<(string Text, string Moved)> Splits(string text, int n) {
        var tree = Parser.Parse(new Source("one.puck", text), new Diagnostics());
        var block = Descendants(tree.Root).FirstOrDefault(s => s.Kind == SyntaxKind.Block);
        if (block.Tree is null) yield break;
        foreach (var statement in block.Nodes) {
            foreach (var part in Descendants(statement).Where(Movable)) {
                if (part.Span == statement.Span || Within(part, statement)) continue;
                var (at, from, to) = (statement.Span.Start, part.Span.Start, part.Span.End);
                var moved = text[from..to];
                // Fixed point rounds at a `let` by design; only whole numbers are held to one answer.
                if (moved.Contains('.') || System.Text.RegularExpressions.Regex.IsMatch(moved, @"\bp\b")) continue;
                yield return ($"{text[..at]}let split = {moved} {text[at..from]}split{text[to..]}", moved);
            }
        }
    }

    static bool Movable(Syntax s) => s.Kind is SyntaxKind.Binary or SyntaxKind.Unary or SyntaxKind.Invoke or SyntaxKind.Conditional;
    // A part inside an `else` block, or in a type, stays where it is.
    static bool Within(Syntax part, Syntax statement) => Descendants(statement).Any(b => b.Kind is SyntaxKind.Block or SyntaxKind.NamedType or SyntaxKind.RangedType && b.Span.Start <= part.Span.Start && part.Span.End <= b.Span.End);
    static IEnumerable<Syntax> Descendants(Syntax s) => s.Nodes.SelectMany(n => (IEnumerable<Syntax>)[n, .. Descendants(n)]);
    static BigInteger Any(Random rng, (BigInteger Low, BigInteger High) e, int run) => run switch {
        0 => e.Low, 1 => e.High,
        _ => rng.Next(3) == 0 ? BigInteger.Min(BigInteger.Max(rng.Next(-9, 10), e.Low), e.High) : e.Low + ((e.High - e.Low) * rng.Next() / int.MaxValue),
    };
}
