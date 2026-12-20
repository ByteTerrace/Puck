using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Random programs, run by the reference interpreter and as emitted code over the same memory (differential testing,
// McKeeman 1998): structured control, calls, tables, vectors in lanes and in one register, more values alive than there are
// registers; and, in the half that is node code, floats beside the rest, buffers of a byte to several pages, read and written in
// place and by the functions they are given to, addresses by index, words that threads share, memory in the other byte order and calls
// through an address. A quarter is the shapes a back end makes something of (Generator.Shape). Each program runs once as it is
// and once with every call watched for a register it loses.
public static class X64Programs {
    sealed class Generator(Random rng) {
        static readonly string[] Scalars = ["i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64", "i128", "u128", "fixed64", "fixed32", "bool", "fixed64x2", "i32x3", "i128x2", "u32x4", "u32x4", "u64x4", "u64x4"];
        // Simulation has no floats.
        static readonly string[] Floats = ["float32", "float32", "float32x2"];
        static readonly string[] Tables = ["i8", "u16", "i32", "u64", "i128", "fixed64", "fixed32", "bool", "u32"];
        readonly StringBuilder sb = new();
        readonly List<(string Name, string Type)> scope = [];
        readonly List<(string Name, string[] Params, string[] Results)> helpers = [];
        // What was computed and may be computed again, and the greatest value of each counter; both where they are visible.
        readonly List<(string Type, string Text)> written = [];
        readonly List<(string Name, string Type, int Most)> counters = [];
        int next, depth, budget;
        // Whether the program is node code, and whether the function being written has %self.
        readonly bool node = rng.Next(2) == 0;
        bool memory;
        readonly HashSet<string> used = [];

        string Fresh() => $"v{next++}";
        void Line(string s) => sb.Append(' ', 2 * (depth + 1)).Append(s).Append('\n');
        string Scalar() => node && rng.Next(6) == 0 ? Floats[rng.Next(Floats.Length)] : Scalars[rng.Next(Scalars.Length)];

        string Def(string type, string rhs) {
            var n = Fresh();
            Line($"%{n} = {rhs}");
            scope.Add((n, type));
            if (!rhs.StartsWith("load", StringComparison.Ordinal) && !rhs.StartsWith("stack", StringComparison.Ordinal)) written.Add((type, rhs));
            return n;
        }

        string Literal(string type) {
            if (Lanes(type) > 1) return "(" + string.Join(", ", Enumerable.Range(0, Lanes(type)).Select(_ => Literal(Element(type)))) + ")";
            return type switch {
                "bool" => rng.Next(2) == 0 ? "true" : "false",
                "float32" => Literals.Print(PType.Float32, BitConverter.SingleToUInt32Bits(rng.Next(3) == 0 ? rng.Next(-3, 4) : MathF.ScaleB((float)rng.NextDouble() - 0.5f, rng.Next(-20, 40)))),
                "fixed64" => Fixed.Shortest(Kind.Fixed64, rng.Next(4) == 0 ? Fixed.Max(Kind.Fixed64) - rng.Next(3) : rng.NextInt64(-(1L << rng.Next(1, 62)), 1L << rng.Next(1, 62))),
                "fixed32" => Fixed.Shortest(Kind.Fixed32, rng.NextInt64(-(1L << rng.Next(1, 31)) + 1, 1L << rng.Next(1, 31))),
                _ => Kinds.Named(type)!.Value is var t && rng.Next(3) == 0 ? (rng.Next(2) == 0 ? Int.MinOf(t) : Int.MaxOf(t)).ToString() : BigInteger.Clamp(rng.Next(-300, 300), Int.MinOf(Kinds.Named(type)!.Value), Int.MaxOf(Kinds.Named(type)!.Value)).ToString(),
            };
        }
        // A buffer's type here is its size, "stack72"; PIR sees an address.
        static int Buffer(string type) => type.StartsWith("stack", StringComparison.Ordinal) ? int.Parse(type[5..]) : 0;
        static string Spelled(string type) => Buffer(type) > 0 ? "ptr" : type;

        static int Bytes(string type) => Element(type) switch { "bool" or "i8" or "u8" => 1, "i16" or "u16" => 2, "i32" or "u32" or "fixed32" or "float32" => 4, "i128" or "u128" => 16, _ => 8 } * Lanes(type);

        string Value(string type) {
            if (Buffer(type) is > 0 and var least) {
                var large = scope.Where(v => Buffer(v.Type) >= least).ToList();
                return large.Count > 0 ? large[rng.Next(large.Count)].Name : Def(type, $"stack {least}");
            }
            // What nothing reads yet comes first, for a wrong value that nothing reads is never seen; and a constant serves one use, for an
            // operation on two of them, or an if on one, tests little.
            var have = scope.Where(v => v.Type == type).ToList();
            if (have.Count > 0 && rng.Next(12) != 0) {
                var idle = have.Where(v => !used.Contains(v.Name)).ToList();
                var one = idle.Count > 0 && rng.Next(2) == 0 ? idle[^1] : have[rng.Next(have.Count)];
                used.Add(one.Name);
                return one.Name;
            }
            var whole = scope.Where(v => v.Type != type && IsInt(v.Type) && IsScalar(v.Type)).ToList();
            if (whole.Count > 0 && rng.Next(8) != 0) {
                var (from, of) = whole[rng.Next(whole.Count)];
                if (type == "bool") return Def(type, $"{Pick("lt", "gt", "eq", "ne")} %{from}, %{Value(of)}");
                if (IsScalar(type)) return Def(type, $"{(IsInt(type) ? "wrap" : "convert")} {type}, %{from}");
                return Def(type, $"vec {type}, {string.Join(", ", Enumerable.Range(0, Lanes(type)).Select(_ => "%" + Value(Element(type))).ToArray())}");
            }
            var n = Fresh();
            Line($"%{n} = const {type} {Literal(type)}");
            return n;
        }

        static string Element(string type) => Kinds.Parse(type)?.Kind.Name ?? type;
        static int Lanes(string type) => Kinds.Parse(type)?.Lanes ?? 1;
        static bool IsInt(string t) => Element(t)[0] is 'i' or 'u';
        static bool IsFixed(string t) => Element(t) is "fixed64" or "fixed32";
        static bool IsFloat(string t) => Element(t) == "float32";
        static bool IsScalar(string t) => t == Element(t) && Buffer(t) == 0;

        // A value that memory may keep: a NaN's bits are the processor's own, so a float is first made sure to have none.
        string Kept(string t) {
            var v = Value(t);
            if (t != "float32") return v;
            var ordered = Def("bool", $"eq %{v}, %{v}");
            return Def(t, $"select %{ordered}, %{v}, %{Def(t, "const float32 1")}");
        }

        // A u32 proved to be from 0 to most, one less than a power of two.
        string Index(int most) {
            var low = Def("u32", $"and %{Value("u32")}, %{Def("u32", $"const u32 {most}")}");
            return Def("u32", $"prove %{low}, 0, {most}");
        }

        // What code is mostly made of, and random operations seldom make: an address of a base, a scaled count and a constant; the same
        // thing computed again; a word of memory that one operation takes, with a write in between that may be of the same place, and
        // the result put back; constants that are powers of two or all ones; a loop that walks; two arms that read alike and their condition asked
        // again; an arm that must never run, with memory that nothing may reach; and a number of few values, asked about near an end of them.
        void Shape() {
            switch (rng.Next(17)) {
                case 0 or 1: Address(); break;
                case 15 or 16: Few(); break;
                case 9: Twins(); break;
                case 10 when memory && depth < 4: Guarded(); break;
                case 11 when depth < 3: Walk(); break;
                case 12 when node: Distance(); break;
                case 13: Widened(); break;
                case 14 when depth < 3: Ways(); break;
                case 2 when written.Count > 0: {
                    var (type, text) = written[rng.Next(written.Count)];
                    var w = text.Split(' ');
                    Def(type, w is ["add.wrap" or "mul.wrap" or "and" or "or" or "xor" or "add" or "mul", _, _] && rng.Next(2) == 0 ? $"{w[0]} {w[2]}, {w[1].TrimEnd(',')}" : text);
                    break;
                }
                case 3 or 4: Taken(); break;
                case 5 or 6: Power(); break;
                case 7 when depth < 3: Walk(); break;
                default: Tested(); break;
            }
        }

        // An address inside memory there is, its count made as the front end makes them; null where no memory is at hand.
        string? Address() {
            var have = scope.Where(v => Buffer(v.Type) >= 16).ToList();
            if (have.Count == 0) return null;
            var (p, room) = have[rng.Next(have.Count)] is var chosen ? (chosen.Name, Buffer(chosen.Type)) : default;
            var stride = new[] { 1, 2, 3, 4, 5, 8, 12, 16, 20, 24, 40, 64 }.Where(x => x < room).ToArray() is var fit ? fit[rng.Next(fit.Length)] : 1;
            string count;
            int most;
            string type;
            var near = counters.Where(c => c.Most * stride < room).ToList();
            if (near.Count > 0 && rng.Next(4) != 0) {
                (count, type, most) = near[^(1 + rng.Next(Math.Min(2, near.Count)))];
            } else {
                most = new[] { 0, 1, 3, 7, 15, 31 }.Where(m => m * stride < room).ToArray() is var masks ? masks[rng.Next(masks.Length)] : 0;
                type = Pick("u8", "i32", "u32", "u64", "i64", "i16");
                count = Def(type, $"and %{Value(type)}, %{Def(type, $"const {type} {most}")}");
            }
            switch (rng.Next(8)) {
                case 6 when type is "u64" or "i64": {
                    // Nothing, as the compiler can see and as it cannot: a count less itself, and one with no bits times any scale.
                    var none = rng.Next(2) == 0 ? Def(type, $"sub.wrap %{count}, %{count}") : Def(type, $"shl %{Def(type, $"and %{count}, %{Def(type, $"const {type} 0")}")}, %{Def(type, $"const {type} {rng.Next(20, 63)}")}");
                    count = rng.Next(2) == 0 ? Def(type, $"add.wrap %{count}, %{none}") : none;
                    break;
                }
                case 0: {
                    // Wraps past its type and back: only what is the width of an address may be carried past the wrap.
                    var t = Pick("u8", "u64", "i64");
                    var narrow = type == t ? count : Def(t, $"wrap {t}, %{count}");
                    var (least, by) = (Int.Signed(Kinds.Named(t)!.Value) ? Int.MinOf(Kinds.Named(t)!.Value) : Int.MaxOf(Kinds.Named(t)!.Value), rng.Next(1, 6));
                    var far = Def(t, $"add.wrap %{narrow}, %{Def(t, $"const {t} {(least < 0 ? least : least - by + 1)}")}");
                    (count, type) = (Def(t, $"add.wrap %{far}, %{Def(t, $"const {t} {(least < 0 ? least : by)}")}"), t);
                    break;
                }
                case 1 when (most + 3) * stride < room: {
                    var by = rng.Next(1, 4);
                    var more = Def(type, $"{Pick("add", "add.wrap")} %{count}, %{Def(type, $"const {type} {by}")}");
                    (count, most) = rng.Next(2) == 0 ? (more, most + by) : (Def(type, $"sub %{more}, %{Def(type, $"const {type} {by}")}"), most);
                    break;
                }
                case 2 when Int.Signed(Kinds.Named(type)!.Value): {
                    // Counts back from the last one.
                    p = Def($"stack{room - most * stride}", $"offset %{p} + {most * stride}");
                    count = Def(type, $"sub %{count}, %{Def(type, $"const {type} {most}")}");
                    room -= most * stride;
                    most = 0;
                    break;
                }
                default: break;
            }
            if (type is not ("u64" or "i64") && rng.Next(2) == 0) {
                var wide = type[0] == 'u' ? "u64" : "i64";
                (count, type) = (Def(wide, $"convert {wide}, %{count}"), wide);
            }
            var step = stride;
            if (type is "u64" or "i64" or "u32" && rng.Next(2) == 0) {
                // As the source writes it: the count times the size, and an address that many bytes on.
                step = stride % 4 == 0 && rng.Next(2) == 0 ? 4 : 1;
                var by = stride / step;
                count = BitOperations.IsPow2(by) && rng.Next(2) == 0
                    ? Def(type, $"shl %{count}, %{Def(type, $"const {type} {BitOperations.Log2((uint)by)}")}") : Def(type, $"{Pick("mul", "mul.wrap")} %{count}, %{Def(type, $"const {type} {by}")}");
            }
            var rest = room - most * stride;
            var at = Def($"stack{rest}", $"index %{p}, %{count}, {step}");
            if (rest > 8 && rng.Next(3) == 0) {
                var past = rng.Next(1, Math.Min(rest, 17));
                at = Def($"stack{rest - past}", $"offset %{at} + {past}");
            }
            return at;
        }

        // How far apart two addresses are, as numbers: the one far from any memory, or made from a count and a scale of any size.
        void Distance() {
            var have = scope.Where(v => Buffer(v.Type) >= 16).ToList();
            if (have.Count == 0) return;
            var from = have[rng.Next(have.Count)].Name;
            var to = from;
            for (var n = rng.Next(1, 4); n > 0; n--) {
                to = rng.Next(3) == 0 ? Def("address", $"offset %{to} + {rng.Next(int.MinValue, int.MaxValue)}")
                    : rng.Next(2) == 0 ? Def("address", $"offset %{to} + {rng.Next(-64, 64)}") : Def("address", $"index %{to}, %{Value(Pick("u8", "i32", "u32", "u64", "i64"))}, {Pick("1", "2", "3", "8", "24", "64", "4096")}");
            }
            // Only the difference is any other code's: an address is not the same in two runs.
            var (x, y) = (Fresh(), Fresh());
            Line($"%{x} = convert u64, %{to}");
            Line($"%{y} = convert u64, %{from}");
            var apart = Fresh();
            Line($"%{apart} = sub.wrap %{x}, %{y}");
            scope.Add((apart, "u64"));
        }
        // How many times Ways was written.
        public int Crossings { get; private set; }

        // An address that is one thing on one way and another on the other, a buffer of the frame or one in a register, and steps on from it: near, past
        // 2^30, where Compiler.Values no longer makes one of two, and to the ends of what a displacement holds. Often the if ends a
        // loop's turn and says whether it goes on, so that what follows is selected once for each arm.
        void Ways() {
            if (!node) return;
            Crossings++;
            var buffer = Def("stack64", "stack 64");
            var have = scope.Where(v => Buffer(v.Type) >= 64 && v.Name != buffer).Select(v => v.Name).ToList();
            var other = have.Count > 0 && rng.Next(4) != 0 ? have[rng.Next(have.Count)] : Def("stack64", "stack 64");
            if (rng.Next(3) != 0) {
                // In a register for certain: a count that is zero, though the compiler cannot know.
                other = Def("stack64", $"index %{other}, %{Def("u64", $"and %{Value("u64")}, %{Def("u64", "const u64 0")}")}, 8");
            }
            var (one, two) = rng.Next(2) == 0 ? (buffer, other) : (other, buffer);
            var (from, apart, ends) = (Fresh(), Fresh(), rng.Next(3) != 0);
            var c = Value("bool");
            (string Name, long Past) Steps() {
                var steps = rng.Next(2, 5);
                var (at, past) = (from, 0L);
                for (var n = 0; n < steps; n++) {
                    long by = (n == 0 && rng.Next(2) == 0 ? 4 : rng.Next(5)) switch { 0 => (1L << 30) + rng.Next(1 << 20), 1 => -(1L << 30) - rng.Next(1 << 20), 2 => int.MaxValue - rng.Next(64), 3 => int.MinValue + rng.Next(64), _ => rng.Next(-64, 64) };
                    var next = Fresh();
                    Line($"%{next} = offset %{at} + {by}");
                    (at, past) = (next, past + by);
                }
                return (at, past);
            }
            // Only how far apart two addresses are is any other code's.
            void Apart(string far, string near) {
                var (x, y) = (Fresh(), Fresh());
                Line($"%{x} = convert u64, %{far}");
                Line($"%{y} = convert u64, %{near}");
                Line($"%{apart} = sub.wrap %{x}, %{y}");
                scope.Add((apart, "u64"));
                // Put where the law looks, or a wrong one is seldom seen.
                if (memory) {
                    Line($"store %{apart}, %self + {8 * rng.Next(64)}");
                } else if (Place("u64") is { } to) {
                    Line($"store %{apart}, %{to.Name} + {to.At}");
                }
            }
            if (!ends) {
                Line($"%{from} = if %{c} -> (ptr) {{\n yield %{one}\n }} else {{\n yield %{two}\n }}");
                var (far, past) = Steps();
                Apart(far, from);
                if (rng.Next(2) == 0) {
                    // All the way back, to where there is memory.
                    for (var left = (8 * rng.Next(8)) - past; left != 0;) {
                        var by = Math.Clamp(left, int.MinValue, int.MaxValue);
                        var next = Fresh();
                        Line($"%{next} = offset %{far} + {by}");
                        (far, left) = (next, left - by);
                    }
                    Def("u64", $"load u64, %{far} + 0");
                }
                return;
            }
            // What follows the if is little, or the selector leaves it one: both addresses go out of the loop and are measured there.
            var (last, begun, index) = (Fresh(), Fresh(), Fresh());
            Line($"%{last}, %{begun} = loop %{index} bound {rng.Next(1, 5)} carry(%{Fresh()}: ptr = %{one}, %{Fresh()}: ptr = %{one}) -> (ptr, ptr) {{");
            Nested(() => {
                var (go, yes, no) = (Fresh(), Fresh(), Fresh());
                var turn = Def("bool", $"lt %{index}, %{Def("u32", $"const u32 {rng.Next(4)}")}");
                Line($"%{from}, %{go} = if %{(rng.Next(3) == 0 ? c : turn)} -> (ptr, bool) {{\n %{yes} = const bool {(rng.Next(4) != 0 ? "true" : "false")}\n yield %{one}, %{yes}\n }} else {{\n %{no} = const bool {(rng.Next(4) == 0 ? "true" : "false")}\n yield %{two}, %{no}\n }}");
                Line($"next %{Steps().Name}, %{from} while %{go}");
            });
            Line("}");
            Apart(last, begun);
        }

        // A word of memory made wider, or taken as the bits of another, before one operation uses it: memory holds less than the operation reads.
        void Widened() {
            var (narrow, wide) = rng.Next(5) switch { 0 => ("u8", "u32"), 1 => ("i8", "i64"), 2 => ("u32", "u64"), 3 => ("i32", "i64"), _ => ("u16", "u64") };
            if (Place(narrow) is not { } at) return;
            var v = Def(wide, $"convert {wide}, %{Def(narrow, $"load {narrow}, %{at.Name} + {at.At}")}");
            var r = Def(wide, $"{Pick("add.wrap", "sub.wrap", "mul.wrap", "and", "xor")} {(rng.Next(2) == 0 ? $"%{v}, %{Value(wide)}" : $"%{Value(wide)}, %{v}")}");
            if (rng.Next(2) == 0 && Place(wide) is { } to) Line($"store %{r}, %{to.Name} + {to.At}");
        }

        // A place in memory for a value of this type, in few enough spots that two often overlap.
        (string Name, int At)? Place(string t) {
            var have = scope.Where(v => Buffer(v.Type) >= Bytes(t)).ToList();
            if (have.Count == 0) return null;
            var (name, type) = have[^(1 + rng.Next(Math.Min(5, have.Count)))];
            return (name, Math.Min(Buffer(type) - Bytes(t), 4 * rng.Next(4)));
        }

        void Taken() {
            var t = Pick("u32", "u64", "i64", "u32", "u64", "i32", "u8", "u128", "i128", "u16");
            if (rng.Next(3) == 0) Address();
            if (Place(t) is not { } from) return;
            var v = Def(t, $"load {t}, %{from.Name} + {from.At}");
            var u = rng.Next(3) == 0 && Place(t) is { } second ? Def(t, $"load {t}, %{second.Name} + {second.At}") : Value(t);
            switch (rng.Next(5)) {
                case 0 when Pick("u32", "u8", "i64") is var other && Place(other) is { } to: Line($"store %{Value(other)}, %{to.Name} + {to.At}"); break;
                case 1: Instruction(); break;
                default: break;
            }
            string r;
            if (t == "u64" && rng.Next(4) == 0) {
                r = Def("u128", $"{Pick("mul.wide", "clmul")} %{(rng.Next(2) == 0 ? v : u)}, %{v}");
                r = Def("u128", $"add.wrap %{r}, %{Def("u128", $"convert u128, %{(rng.Next(2) == 0 ? v : u)}")}");
                r = Def("u64", $"wrap u64, %{r}");
            } else if (rng.Next(5) == 0) {
                var c = Def("bool", $"{Pick("eq", "ne", "lt", "le", "gt", "ge")} {(rng.Next(2) == 0 ? $"%{v}, %{u}" : $"%{u}, %{v}")}");
                r = Def(t, $"select %{c}, %{u}, %{Value(t)}");
            } else {
                var op = Pick("add.wrap", "sub.wrap", "mul.wrap", "and", "or", "xor", "add.wrap", "min");
                r = Def(t, $"{op} {(rng.Next(2) == 0 ? $"%{v}, %{u}" : $"%{u}, %{v}")}");
            }
            if (rng.Next(2) == 0) {
                var to = rng.Next(3) == 0 && Place(t) is { } other ? other : from;
                Line($"store %{r}, %{to.Name} + {to.At}");
            }
        }

        void Power() {
            var t = Pick("u32", "u64", "i32", "i64", "u8", "i8", "u16", "u128", "i128", "u64", "u32");
            var kind = Kinds.Named(t)!.Value;
            var one = BigInteger.One << rng.Next(Int.Width(kind));
            var c = (rng.Next(5), Int.Signed(kind)) switch { (0, _) => one - 1, (1, _) => one + (one >> rng.Next(1, 4)), (2, true) => -one, (3, _) => (BigInteger.One << Math.Min(32, Int.Width(kind) - 1)) - 1, _ => one };
            if (c > Int.MaxOf(kind)) c = Int.MinOf(kind) < 0 ? Int.MinOf(kind) : Int.MaxOf(kind);
            var by = Def(t, $"const {t} {c}");
            var op = Pick("mul.wrap", "mul.wrap", "mul.sat", "and", "div", "rem", "div", "rem", "add.wrap");
            if (op is "div" or "rem" && (c.IsZero || c == -1)) op = "mul.wrap";
            Def(t, op is "div" or "rem" || rng.Next(2) == 0 ? $"{op} %{Value(t)}, %{by}" : $"{op} %{by}, %{Value(t)}");
        }

        // A branch on bits or a bound of a word, which is in memory when there is any.
        void Tested() {
            var t = Pick("u32", "u64", "u8", "i32", "i64");
            var v = Place(t) is { } from ? Def(t, $"load {t}, %{from.Name} + {from.At}") : Value(t);
            if (rng.Next(3) == 0) Instruction();
            var mask = Def(t, $"const {t} {(rng.Next(2) == 0 ? 1 << rng.Next(7) : rng.Next(128))}");
            string Float() => Def("bool", $"{Pick("eq", "ne", "lt", "le", "gt", "ge")} %{Value("float32")}, %{Value("float32")}");
            var c = rng.Next(node ? 7 : 5) switch {
                3 when Place(t) is { } other => Def("bool", $"{Pick("eq", "ne")} %{Def(t, $"and %{v}, %{Def(t, $"load {t}, %{other.Name} + {other.At}")}")}, %{Def(t, $"const {t} 0")}"),
                4 => Def("bool", $"{Pick("eq", "ne")} %{Def(t, $"select %{Value("bool")}, %{mask}, %{Def(t, $"const {t} {rng.Next(3)}")}")}, %{(rng.Next(2) == 0 ? mask : Def(t, $"const {t} {rng.Next(3)}"))}"),
                5 => Def("bool", $"{Pick("or", "and")} %{Float()}, %{Float()}"),
                6 => Def("bool", $"not %{Float()}"),
                0 => Def("bool", $"{Pick("eq", "ne", "lt", "ge", "gt")} %{v}, %{mask}"),
                1 => Def("bool", $"{Pick("eq", "ne", "gt")} %{Def(t, $"and %{v}, %{mask}")}, %{Def(t, $"const {t} 0")}"),
                _ => Def("bool", $"{Pick("or", "and")} %{Def("bool", $"lt %{v}, %{mask}")}, %{Def("bool", $"{Pick("eq", "gt")} %{Value(t)}, %{v}")}"),
            };
            if (depth < 4) If(c);
        }
        // A loop's bound: few, or where no loop is around it at times enough that it is taken two turns at once.
        int Turns(int least, int past) => depth == 0 && rng.Next(5) == 0 ? rng.Next(15, 33) : rng.Next(least, past);

        // An if whose arms have the same text, and often another that asks the same, with something between that may read and write.
        void Twins() {
            var (c, give) = (Value("bool"), Value("u32"));
            var arm = rng.Next(3) != 0 && Place("u32") is { } at ? $"store %{Value("u32")}, %{at.Name} + {at.At}" : null;
            var result = rng.Next(2) == 0 ? Fresh() : null;
            void Arm() => Nested(() => {
                if (arm is not null) Line(arm);
                Line(result is null ? "yield" : $"yield %{give}");
            });
            Line(result is null ? $"if %{c} {{" : $"%{result} = if %{c} -> (u32) {{");
            Arm();
            Line("} else {");
            Arm();
            Line("}");
            if (result is not null) scope.Add((result, "u32"));
            if (rng.Next(2) == 0) Taken();
            if (depth < 4 && rng.Next(4) != 0) If(c);
        }

        // An arm whose condition never holds, though the compiler cannot know, and whose memory is a page that nothing may reach (Untouched).
        void Guarded() {
            var never = Def("bool", $"eq %far, %{Def("i64", "const i64 0")}");
            if (rng.Next(3) == 0) never = Def("bool", rng.Next(2) == 0 ? $"and %{never}, %{Value("bool")}" : $"and %{Value("bool")}, %{never}");
            var (otherwise, result) = (Value("u64"), Fresh());
            Line($"%{result} = if %{never} -> (u64) {{");
            Nested(() => {
                Def("stack64", "index %self, %far, 1");
                for (var n = rng.Next(1, 4); n > 0; n--) Taken();
                Line($"yield %{Def("u64", $"load u64, %{scope.Last(v => v.Type == "stack64").Name} + {8 * rng.Next(8)}")}");
            });
            Line("} else {");
            Nested(() => Line($"yield %{otherwise}"));
            Line("}");
            scope.Add((result, "u64"));
        }

        // What a mask leaves of a number, what it takes away, and its sum with a constant and its shift, which may pass the type's end; each is compared
        // near an end.
        void Few() {
            var t = Pick("u8", "u16", "u32", "u64", "i16", "i32", "i64");
            var it = Kinds.Named(t)!.Value;
            var (x, most) = (Value(t), (BigInteger.One << rng.Next(1, Int.Width(it) - 1)) - 1);
            var (mask, edge) = (Def(t, $"const {t} {most}"), Int.MaxOf(it) - (rng.Next(3) == 0 ? most / 2 : most) + rng.Next(-1, 2));
            var low = Def(t, $"and %{x}, %{mask}");
            if (rng.Next(2) == 0) low = Def(t, $"prove %{low}, 0, {most}");
            string[] all = [low, Def(t, $"{Pick("sub", "sub.wrap")} %{x}, %{low}"), Def(t, $"add.wrap %{low}, %{Def(t, $"const {t} {BigInteger.Min(edge, Int.MaxOf(it))}")}"),
                Def(t, $"shl %{low}, %{Def(t, $"const {t} {rng.Next(1, Int.Width(it))}")}")];
            for (var n = rng.Next(1, 4); n > 0; n--) {
                var near = BigInteger.Clamp((rng.Next(3) switch { 0 => 0, 1 => most, _ => edge }) + rng.Next(-1, 2), Int.MinOf(it), Int.MaxOf(it));
                var (a, b) = (Pick(all), Def(t, $"const {t} {near}"));
                if (rng.Next(3) == 0) {
                    Def(t, $"{Pick("min", "max")} %{a}, %{b}");
                } else {
                    Def(t, $"select %{Def("bool", $"{Pick("lt", "le", "gt", "ge", "eq", "ne")} %{a}, %{b}")}, %{Pick(all)}, %{Value(t)}");
                }
            }
        }

        // A loop that reaches memory by its counter: the index, or a value it carries and steps.
        void Walk() {
            var (bound, name, result) = (Turns(1, 9), Fresh(), Fresh());
            var type = Pick("u32", "u64", "i64", "u32", "u64", "i64", "u8", "i16");
            var (carries, step, start) = (rng.Next(2) == 0, rng.Next(1, 3), rng.Next(0, 3));
            // How far before zero it begins: an unsigned one then passes the end of its type.
            var back = carries && rng.Next(3) == 0 ? rng.Next(1, 5) : 0;
            var ends = carries && back == 0 && rng.Next(2) == 0;
            if (carries) {
                var first = Def(type, $"const {type} {(back > 0 ? type[0] == 'i' ? -back : Int.MaxOf(Kinds.Named(type)!.Value) - back + 1 : start)}");
                Line($"%{result} = loop bound {bound}{(ends ? " ends" : "")} carry(%{name}: {type} = %{first}) -> ({type}) {{");
            } else {
                (type, step, start) = ("u32", 1, 0);
                Line($"loop %{name} bound {bound} {{");
            }
            Nested(() => {
                scope.Add((name, type));
                if (back > 0) {
                    counters.Add((Def(type, $"add.wrap %{name}, %{Def(type, $"const {type} {back}")}"), type, (bound - 1) * step));
                } else {
                    counters.Add((name, type, start + ((bound - 1) * step)));
                }
                // One thing a turn where the turns are many: only a short turn is taken twice at once.
                for (var n = bound < 15 ? rng.Next(1, 5) : 1; n > 0 && budget > 0; n--) {
                    if (rng.Next(3) != 0 && bound < 15) Address();
                    Taken();
                    budget--;
                }
                var go = rng.Next(3) == 0 ? $" while %{Value("bool")}" : "";
                if (carries) {
                    var next = Def(type, $"{(back > 0 ? "add.wrap" : Pick("add", "add.wrap"))} %{name}, %{Def(type, $"const {type} {step}")}");
                    if (ends || rng.Next(3) == 0) {
                        var limit = ends ? start + step * rng.Next(1, bound + 1) : rng.Next(1, 12);
                        go = $" while %{Def("bool", $"lt %{next}, %{Def(type, $"const {type} {limit}")}")}";
                    }
                    Line($"next %{next}{go}");
                } else {
                    Line($"next{go}");
                }
            });
            Line("}");
            if (carries) scope.Add((result, type));
        }

        void Instruction() {
            budget--;
            if (rng.Next(4) == 0) {
                Shape();
                return;
            }
            var t = Scalar();
            switch (rng.Next(node ? 28 : 22) is var which && which >= (node ? 26 : 20) ? 26 : which) {
                case < 5 when IsFloat(t):
                    Def(t, $"{Pick("add", "sub", "mul", "div", "min", "max")} %{Value(t)}, %{Value(rng.Next(4) == 0 ? "float32" : t)}");
                    break;
                case < 5 when IsFixed(t):
                    Def(t, $"{Pick("add", "sub", "mul", "min", "max")} %{Value(t)}, %{Value(rng.Next(4) == 0 ? Element(t) : t)}");
                    break;
                case < 5 when IsInt(t): {
                    var op = Pick("add.wrap", "sub.wrap", "mul.wrap", "add.sat", "sub.sat", "mul.sat", "and", "or", "xor", "min", "max");
                    Def(t, $"{op} %{Value(t)}, %{Value(t)}");
                    break;
                }
                case 5 when IsFixed(t) && t == Element(t): {
                    var most = t == "fixed64" ? "140737488355327.99998" : "32767.99998";
                    var c = Def(t, $"const {t} {(rng.Next(2) == 0 ? "0.00002" : "2.5")}");
                    var d = Def(t, $"max %{Value(t)}, %{c}");
                    var p = Def(t, $"prove %{d}, 0.00002, {most}");
                    Def(t, $"div %{Value(t)}, %{p}");
                    break;
                }
                case 5 or 6 when IsInt(t) && t == Element(t): {
                    var it = Kinds.Named(t)!.Value;
                    var one = Def(t, $"const {t} 1");
                    var odd = Def(t, $"or %{Value(t)}, %{one}");
                    var d = Def(t, $"prove %{odd}, {Int.MinOf(it)}, {Int.MaxOf(it)}, nonzero");
                    var least = Def(t, $"const {t} {(Int.Signed(it) ? Int.MinOf(it) + 1 : 0)}");
                    var m = Def(t, $"max %{Value(t)}, %{least}");
                    var n = Def(t, $"prove %{m}, {(Int.Signed(it) ? Int.MinOf(it) + 1 : 0)}, {Int.MaxOf(it)}");
                    Def(t, $"{Pick("div", "rem")} %{n}, %{d}");
                    break;
                }
                case 7 when IsInt(t) && t == Element(t): {
                    var width = Int.Width(Kinds.Named(t)!.Value);
                    var mask = Def(t, $"const {t} {width - 1}");
                    var low = Def(t, $"and %{Value(t)}, %{mask}");
                    var n = Def(t, $"prove %{low}, 0, {width - 1}");
                    Def(t, $"{Pick("shl", "shr")} %{Value(t)}, %{n}");
                    break;
                }
                case 8: Def(t, $"select %{Value("bool")}, %{Value(t)}, %{Value(t)}"); break;
                case 16 when !IsFloat(t) || rng.Next(2) == 0: {
                    if (Element(t) == "bool") break;
                    // A fixed clamp's bounds are in order; any other's may be crossed.
                    var (lo, hi) = (Value(t), Value(t));
                    if (IsFixed(t)) (lo, hi) = (Def(t, $"min %{lo}, %{hi}"), Def(t, $"max %{lo}, %{hi}"));
                    Def(t, $"clamp %{Value(t)}, %{lo}, %{hi}");
                    break;
                }
                case 17: {
                    var of = Tables[rng.Next(Tables.Length)];
                    var at = rng.Next(4) == 0 ? Def("u32", $"const u32 {rng.Next(8)}") : Index(7);
                    Def(of, $"lookup {of}, @{of}s, %{at}");
                    break;
                }
                case 18: {
                    // Four lanes of one or two vectors, which is a shuffle where the processor has one.
                    var (of, v) = Pick("u32", "u64") is var e ? (e, e + "x4") : default;
                    var (x, y) = (Value(v), Value(v));
                    var lanes = Enumerable.Range(0, 4).Select(_ => Def(of, $"extract %{(rng.Next(3) == 0 ? y : x)}, {rng.Next(4)}")).ToArray();
                    if (rng.Next(4) == 0) lanes[rng.Next(4)] = Value(of);
                    if (rng.Next(3) == 0) lanes = [.. (int[])(rng.Next(2) == 0 ? [1, 0, 3, 2] : [0, 0, 2, 2]) is var order ? order.Select(k => Def(of, $"extract %{x}, {k}")) : []];
                    Def(v, $"vec {v}, {string.Join(", ", lanes.Select(l => "%" + l))}");
                    break;
                }
                case 19: {
                    const string v = "u32x4";
                    switch (rng.Next(5)) {
                        case 4: {
                            var other = $"{Pick("u8", "i32", "u64", "i128")}x4";
                            Def(v, $"wrap {v}, %{Def(other, $"{(Element(other) is "u8" or "i32" ? "wrap" : Element(other) == "u64" ? "convert" : "wrap")} {other}, %{Value(v)}")}");
                            break;
                        }
                        case 0: Def(v, $"{Pick("shl", "shr")} %{Value(v)}, %{Def("u32", $"const u32 {rng.Next(32)}")}"); break;
                        case 1: Def(v, $"{Pick("bswap", "not")} %{Value(v)}"); break;
                        case 2: Def(v, $"insert %{Value(v)}, {rng.Next(4)}, %{Value("u32")}"); break;
                        default: Def(v, $"{Pick("add.wrap", "sub.wrap", "mul.wrap", "and", "xor", "min")} %{Value(rng.Next(2) == 0 ? v : "u32")}, %{Value(v)}"); break;
                    }
                    break;
                }
                case 26: {
                    // Four u64: a product of halves however each comes to be one, with the mask or the shift that something else may read too.
                    const string v = "u64x4";
                    string Half(string type) => rng.Next(5) switch {
                        0 => Def(type, $"const {type} {(type == v ? $"({rng.NextInt64(1L << 32)}, 4294967295, {rng.Next(9)}, {rng.NextInt64(1L << 32)})" : rng.NextInt64(1L << 32))}"),
                        1 => Def(type, $"shr %{Value(type)}, %{Def("u64", $"const u64 {(rng.Next(3) == 0 ? rng.Next(33, 64) : rng.Next(31, 33))}")}"),
                        var n => Def(type, $"and %{Value(type)}, %{Def("u64", $"const u64 {(n == 2 ? Pick("4294967296", "65535") : "4294967295")}")}"),
                    };
                    switch (rng.Next(4)) {
                        case 0: Def(v, $"{Pick("shl", "shr")} %{Value(v)}, %{Def("u64", $"const u64 {rng.Next(64)}")}"); break;
                        case 1: Def(v, $"{Pick("add.wrap", "and", "xor")} %{Value(Pick(v, v, "u64"))}, %{Value(v)}"); break;
                        default: Def(v, $"mul.wrap %{Half(Pick(v, v, "u64"))}, %{Half(v)}"); break;
                    }
                    break;
                }
                case 23: {
                    var from = Pick("i8", "u16", "i32", "u32", "i64", "u64", "i128", "u128", "fixed64", "fixed32");
                    Def("float32", $"convert float32, %{Value(from)}");
                    if (memory) {
                        Def(Pick("float32", "fixed64") is var to ? to : "", $"convert {to}, %{Def("snorm16", $"load snorm16, %self + {2 * rng.Next(128)}")}");
                    }
                    break;
                }
                case 24 when memory: {
                    var word = Pick("u32", "u64");
                    switch (rng.Next(4)) {
                        case 0:
                            Def(word, rng.Next(2) == 0 ? $"atomic.swap_if {word}, %self + {8 * rng.Next(32)}, %{Value(word)}, %{Value(word)}" : $"atomic.{Pick("add", "exchange")} {word}, %self + {8 * rng.Next(32)}, %{Value(word)}");
                            break;
                        case 1:
                            Def(word, $"bswap %{Def(word, $"load {word}, %self + {8 * rng.Next(32)}")}");  // one movbe, where nothing else reads the word
                            break;
                        case 2: Line($"store %{Def(word, $"bswap %{Value(word)}")}, %self + {8 * rng.Next(32)}"); break;
                        default: {
                            var stride = Pick("1", "2", "4", "8", "3", "12", "24");
                            var p = Def("address", rng.Next(3) == 0 ? $"offset %self + {rng.Next(168)}" : $"index %self, %{(rng.Next(4) == 0 ? Def("u32", $"const u32 {rng.Next(8)}") : Index(7))}, {stride}");
                            Line($"store %{Kept(t)}, %{p} + {8 * rng.Next(16)}");
                            Def(word, $"load {word}, %{p} + {rng.Next(128)}");
                            break;
                        }
                    }
                    break;
                }
                case 25 when helpers.Count > 0: {
                    var h = helpers[0];  // node code's first takes and gives single values, as a function called by its address does
                    var at = Def("address", $"address @{h.Name}");
                    Def(h.Results[0], $"callptr puck %{at}({string.Join(", ", h.Params.Select(p => "%" + Value(p)).ToArray())}) -> ({h.Results[0]})");
                    break;
                }
                case 9 when t == Element(t):
                    Def("bool", $"{(t == "bool" ? Pick("eq", "ne") : Pick("eq", "ne", "lt", "le", "gt", "ge"))} %{Value(t)}, %{Value(t)}");
                    break;
                case 10: {
                    var (from, to, op) = rng.Next(9) switch {
                        6 => (Pick("i8", "i32", "i64", "u64", "u16"), Pick("i128", "u128"), "wrap"), 7 => (Pick("i128", "u128"), Pick("i8", "u8", "i64", "u32", "u64"), Pick("wrap", "narrow")),
                        8 => (Pick("i128", "u128"), Pick("fixed64", "fixed32"), "convert"),
                        0 => ("fixed64", "fixed32", "narrow"), 1 => ("fixed32", "fixed64", "convert"), 2 => (Pick("i8", "i32", "i64", "u64", "u16"), Pick("fixed64", "fixed32"), "convert"),
                        3 => (Pick("fixed64", "fixed32"), "i64", Pick("round", "floor")), 4 => ("i64", Pick("i8", "u8", "i16", "u32", "u64"), Pick("wrap", "narrow")), _ => ("u64", Pick("i8", "u8", "i64", "u32"), Pick("wrap", "narrow")),
                    };
                    Def(to, $"{op} {to}, %{Value(from)}");
                    break;
                }
                case 11: {
                    var v = Def("fixed64x2", $"vec fixed64x2, %{Value("fixed64")}, %{Value("fixed64")}");
                    Def("fixed64", $"extract %{v}, {rng.Next(2)}");
                    Def("fixed64x2", $"insert %{Value("fixed64x2")}, {rng.Next(2)}, %{Value("fixed64")}");
                    break;
                }
                // Only integers are read back: other bytes need not be a bool or a fixed value.
                case 12 when memory:
                    if (rng.Next(2) == 0 && (IsInt(t) || IsFloat(t))) {
                        Def(t, $"load {t}, %self + {8 * rng.Next(32)}");
                    } else {
                        Line($"store %{Kept(t)}, %self + {8 * rng.Next(32)}");
                    }
                    break;
                case 14: {
                    if (rng.Next(3) == 0) {
                        Def("u32", $"crc32 %{Value("u32")}, %{(memory && rng.Next(2) == 0 ? Def("u64", $"load u64, %self + {8 * rng.Next(32)}") : Value("u64"))}");
                        break;
                    }
                    var word = Pick("u64", "i64");
                    Def(word == "u64" ? "u128" : "i128", $"{(word == "u64" && rng.Next(2) == 0 ? "clmul" : "mul.wide")} %{Value(word)}, %{Value(word)}");
                    break;
                }
                case 15: {
                    // A chain, as long arithmetic is written; each word may come from anywhere, and each carry may be used again.
                    var op = Pick("add.carry", "sub.borrow");
                    var carried = Value("bool");
                    for (var n = rng.Next(1, 5); n > 0; n--) {
                        var (x, y) = (Value("u64"), Value("u64"));
                        var (word, over) = (Fresh(), Fresh());
                        Line($"%{word}, %{over} = {op} %{x}, %{y}, %{carried}");
                        scope.AddRange([(word, "u64"), (over, "bool")]);
                        carried = over;
                        if (rng.Next(3) == 0) {
                            Instruction();  // some leave the flags alone, and some do not
                        }
                    }
                    break;
                }
                case 20 or 21 or 22: {
                    var have = scope.Where(v => Buffer(v.Type) >= Bytes(t)).ToList();
                    if (have.Count == 0 || rng.Next(4) == 0) {
                        var size = rng.Next(24) == 0 ? rng.Next(4000, 40_000) : rng.Next(1, 257);  // at times past a page, or past eight
                        Def($"stack{size}", $"stack {size}");
                        break;
                    }
                    var (name, type) = have[rng.Next(have.Count)];
                    var at = rng.Next(Buffer(type) - Bytes(t) + 1);
                    if (rng.Next(2) == 0 && IsInt(t)) {
                        Def(t, $"load {t}, %{name} + {at}");
                    } else {
                        Line($"store %{Kept(t)}, %{name} + {at}");
                    }
                    break;
                }
                case 13 when helpers.Count > 0: {
                    var h = helpers[rng.Next(helpers.Count)];
                    var args = string.Join(", ", h.Params.Select(p => "%" + Value(p)));
                    var names = h.Results.Select(_ => Fresh()).ToArray();
                    Line($"{string.Join(", ", names.Select(n => "%" + n))} = call @{h.Name}({args}) -> ({string.Join(", ", h.Results)})");
                    scope.AddRange(names.Zip(h.Results));
                    break;
                }
                default:
                    if (IsFixed(t) || IsFloat(t)) {
                        Def(t, $"{Pick("neg", "abs")} %{Value(t)}");
                    } else if (t == "bool") {
                        Def(t, $"not %{Value(t)}");
                    } else if (IsInt(t) && IsScalar(t) && t[0] == 'i' && rng.Next(2) == 0) {
                        // The least value has no twin, so it is proved out as the front end does it.
                        var least = Def(t, $"const {t} {Int.MinOf(Kinds.Named(t)!.Value) + 1}");
                        Def(t, $"{Pick("neg", "abs")} %{Def(t, $"max %{Value(t)}, %{least}")}");
                    } else if (IsInt(t)) {
                        Def(t, t == "u16" ? $"bswap %{Value(t)}" : t is not ("u32" or "u64") || rng.Next(3) == 0 ? $"not %{Value(t)}" : rng.Next(2) == 0 ? $"{Pick("rotl", "rotr")} %{Value(t)}, %{Value(t)}" : $"{Pick("bswap", "popcount", "lzcnt", "tzcnt")} %{Value(t)}");
                    }
                    break;
            }
        }

        string Pick(params string[] options) => options[rng.Next(options.Length)];

        void Block(int instructions) {
            for (var i = 0; i < instructions && budget > 0; i++) {
                if (depth < 4 && rng.Next(7) == 0) {
                    If();
                } else if (depth < 3 && rng.Next(10) == 0) {
                    Loop();
                } else {
                    Instruction();
                }
            }
        }

        string[] Types(int most) => [.. Enumerable.Range(0, rng.Next(0, most)).Select(_ => Scalar())];

        void Nested(Action body) {
            var (kept, again, steps) = (scope.Count, written.Count, counters.Count);
            depth++;
            body();
            depth--;
            scope.RemoveRange(kept, scope.Count - kept);
            written.RemoveRange(again, written.Count - again);
            counters.RemoveRange(steps, counters.Count - steps);
        }

        string End(string word, string[] types) => types.Length == 0 ? word : $"{word} {string.Join(", ", types.Select(t => "%" + Value(t)))}";

        void If(string? on = null) {
            var c = on ?? Value("bool");
            var types = Types(4);
            var names = types.Select(_ => Fresh()).ToArray();
            Line($"{(names.Length == 0 ? "" : string.Join(", ", names.Select(n => "%" + n)) + " = ")}if %{c}{(names.Length == 0 ? "" : $" -> ({string.Join(", ", types)})")} {{");
            Nested(() => { Block(rng.Next(1, 8)); Line(End("yield", types)); });
            if (types.Length > 0 || rng.Next(2) == 0) {
                Line("} else {");
                Nested(() => { Block(rng.Next(1, 8)); Line(End("yield", types)); });
            }
            Line("}");
            scope.AddRange(names.Zip(types));
        }

        // Whether a loop goes on, as an if that ends its turn says it: either arm may do something first, know the answer, or ask again.
        string Asked() {
            var (c, goes) = (Value("bool"), Fresh());
            void Arm() => Nested(() => {
                Block(rng.Next(0, 3));
                var answer = rng.Next(3) switch { 0 => Def("bool", $"const bool {(rng.Next(2) == 0 ? "true" : "false")}"), 1 when depth < 4 => Asked(), _ => Value("bool") };
                Line($"yield %{answer}");
            });
            Line($"%{goes} = if %{c} -> (bool) {{");
            Arm();
            Line("} else {");
            Arm();
            Line("}");
            return goes;
        }

        void Loop() {
            var types = Types(5);
            var inits = types.Select(Value).ToArray();
            var (names, inner) = (types.Select(_ => Fresh()).ToArray(), types.Select(_ => Fresh()).ToArray());
            var (index, bound) = (rng.Next(2) == 0 ? Fresh() : null, Turns(1, 7));
            // An index whose own comparison ends the loop, under a limit that does not fit in 32 bits, or none.
            var limit = index is null || rng.Next(4) != 0 ? null : node && rng.Next(2) == 0 ? "unbounded" : "bound 4294967296 ends";
            var head = names.Length == 0 ? "" : string.Join(", ", names.Select(n => "%" + n)) + " = ";
            var carry = names.Length == 0 ? "" : $" carry({string.Join(", ", inner.Select((n, i) => $"%{n}: {types[i]} = %{inits[i]}"))}) -> ({string.Join(", ", types)})";
            Line($"{head}loop {(index is null ? "" : $"%{index} ")}{limit ?? $"bound {bound}"}{carry} {{");
            Nested(() => {
                scope.AddRange(inner.Zip(types));
                if (index is not null) {
                    scope.Add((index, "u32"));
                    counters.Add((index, "u32", bound - 1));
                }
                Block(rng.Next(1, 8));
                var next = End("next", types);
                Line(next + (limit is not null ? $" while %{Def("bool", $"lt %{index}, %{Def("u32", $"const u32 {bound - 1}")}")}" : rng.Next(2) == 0 ? $" while %{(rng.Next(3) == 0 ? Asked() : Value("bool"))}" : ""));
            });
            Line("}");
            scope.AddRange(names.Zip(types));
        }

        public string Program() {
            sb.Append("module fuzz\n");
            foreach (var of in Tables) {
                sb.Append($"\ntable @{of}s {of} [{string.Join(", ", Enumerable.Range(0, 8).Select(_ => Literal(of)).ToArray())}]\n");
            }
            if (node) {
                string One() => Scalar() is var t && IsScalar(t) && t is not ("i128" or "u128") ? t : "u32";
                var (ps, r) = (Enumerable.Range(0, rng.Next(1, 7)).Select(_ => One()).ToArray(), One());
                Function("by", ps, [r], "node", false);
                helpers.Add(("by", ps, [r]));
            }
            for (var h = 0; h < 3; h++) {
                string[] given = node ? [$"stack{rng.Next(1, 65)}"] : [];
                var (ps, rs) = (Types(9).Concat(given).Append("i64").ToArray(), Types(4).Append("fixed64").ToArray());
                Function($"h{h}", ps, rs, node ? "node" : "pure", false);
                helpers.Add(($"h{h}", ps, rs));
            }
            Function("main", ["i64", "u32", "fixed64"], ["i64"], node ? "node" : "sim", true);
            return sb.ToString();
        }

        void Function(string name, string[] ps, string[] rs, string effect, bool self) {
            (next, budget, memory) = (0, 60, self);
            scope.Clear();
            written.Clear();
            counters.Clear();
            if (self) scope.Add(("self", "stack512"));
            used.Clear();
            var names = ps.Select(_ => Fresh()).ToArray();
            sb.Append($"\nfn @{name}({(memory ? "%self: ptr, " : "")}{string.Join(", ", names.Select((n, i) => $"%{n}: {Spelled(ps[i])}"))}{(memory ? ", %far: i64" : "")}) -> ({string.Join(", ", rs)}) effect {effect} {{\n");
            scope.AddRange(names.Zip(ps));
            Block(40);
            if (self) {
                // Both signs, at the limits of the biased product and of the rounded result.
                var by = new long[] { 1, 2, 32768, 65535, 65536, 65537 }[rng.Next(6)];
                var limit = by <= 2 ? (BigInteger)long.MaxValue - 32768 : (BigInteger)long.MaxValue * Fixed.One + 32767;
                var edge = (long)BigInteger.Min(long.MaxValue, limit / by + rng.Next(-1, 2));
                string Real(long x) => Fixed.Shortest(Kind.Fixed64, x);
                var sign = Def("bool", $"lt %{names[0]}, %{Def("i64", "const i64 0")}");
                var x = Def("fixed64", $"select %{sign}, %{Def("fixed64", $"const fixed64 {Real(-edge)}")}, %{Def("fixed64", $"const fixed64 {Real(edge)}")}");
                var proved = Def("fixed64", $"prove %{x}, {Real(-edge)}, {Real(edge)}");
                var product = Def("fixed64", $"mul %{proved}, %{Def("fixed64", $"const fixed64 {Real(by)}")}");
                Line($"store %{product}, %self + 496");

                // Exercise ordinary and 65-bit reciprocals, both signs and the ends of a word.
                var t = Pick("i64", "u64");
                var d = t == "u64" ? Pick("1", "7", "10", "4294967296", "9223372036854775809", "18446744073709551615", ((ulong)rng.NextInt64(1, long.MaxValue) * 2 + 1).ToString())
                    : Pick("2", "3", "-7", "-8", "-9223372036854775808", "9223372036854775807", rng.NextInt64(2, long.MaxValue).ToString());
                var divisor = Def(t, $"const {t} {d}");
                var extreme = t == "u64" ? "18446744073709551615" : "-9223372036854775808";
                var dividend = Def(t, $"select %{sign}, %{Def(t, $"const {t} {extreme}")}, %{Def(t, $"load {t}, %self + 480")}");
                Line($"store %{Def(t, $"div %{dividend}, %{divisor}")}, %self + 480");
                Line($"store %{Def(t, $"rem %{dividend}, %{divisor}")}, %self + 488");
            }
            Line(End("return", rs));
            sb.Append("}\n");
        }
    }

    public static unsafe void Programs() => Console.WriteLine($"x86/programs: {Differ(200, 7)} addresses of two ways, with steps past 2^30");

    // The law's body with a count and a seed, so a longer run is one argument away. It says how many addresses were one of two, the shape that showed a miscompile and that few programs would have.
    public static int Differ(int programs, int seed) {
        var crossings = 0;
        for (var p = 0; p < programs; p++) {
            var made = new Generator(new Random(seed * 100_003 + p));
            var text = made.Program();
            crossings += made.Crossings;
            if (Differs(text, p, true) is { } how) {
                var least = Reduce(text, t => Differs(t, p, false) is not null);
                throw new LawFailure($"program {p} of seed {seed}: {how}\n{least}\n{Differs(least, p, false)}");
            }
        }
        return crossings;
    }

    // How the machine's run differs from the interpreter's, or null. A whole program must run; one cut
    // down may be refused, and then does not differ.
    // What no program may reach: each is given the distance to it, and reaches for it only in arms that never run.
    static readonly Lazy<Untouched> Far = new(() => new Untouched());

    static unsafe string? Differs(string text, int seed, bool whole) {
        Module module;
        try {
            module = Parser.Parse(text);
            Verifier.Verify(module);
        } catch (Refusal r) {
            return whole ? $"it is no program, so it proves nothing: {r.Message}" : null;
        }
        if (module.Functions.All(f => f.Name != "main" || f.Params.Count != 5)) return null;
        using var native = Native.Load(module, ["main"]);
        using var inlined = Native.Load(Compiler.Inliner.Run(module, ["main"]), ["main"]);
        using var watched = Native.Watched(module, "main");
        var rng = new Random(seed);
        for (var run = 0; run < 4; run++) {
            var memory = new byte[512];
            rng.NextBytes(memory);
            var (before, machine) = ((byte[])memory.Clone(), (byte[])memory.Clone());
            var args = new[] { rng.NextInt64(-5, 5), rng.Next(), rng.NextInt64(-(1L << 40), 1L << 40) };
            long want, got;
            try {
                want = (long)new Interpreter(module, memory).Call("main", [0], [args[0]], [args[1]], [args[2]], [1])[0][0];
            } catch (Refusal r) {
                return whole ? $"the interpreter refuses it, so it proves nothing: {r.Message}" : null;
            }
            // First, since it survives a lost register, and says whose.
            var second = (byte[])before.Clone();
            try {
                fixed (byte* m = second) {
                    if (watched.CallWatched((long)m, args[0], args[1], args[2], Far.Value.At - (nint)m) is var again && again != want) {
                        return $"main({string.Join(", ", args)}) is {want}, and the watched code gives {again}";
                    }
                }
            } catch (LawFailure lost) {
                return lost.Message;
            }
            foreach (var (code, how) in new[] { (native, "the code"), (inlined, "the inlined code") }) {
                before.CopyTo(machine, 0);
                fixed (byte* m = machine) {
                    got = code.Call("main", (long)m, args[0], args[1], args[2], Far.Value.At - (nint)m);
                }
                if (Far.Value.IsReached) {
                    Far.Value.Renew();
                    return $"main({string.Join(", ", args)}), as {how}, reaches memory in an arm that does not run";
                }
                if (want != got) return $"main({string.Join(", ", args)}) is {want}, and {how} gives {got}";
                var at = memory.AsSpan().CommonPrefixLength(machine);
                if (at < memory.Length) return $"main({string.Join(", ", args)}) leaves byte {at} {memory[at]}, and {how} {machine[at]}";
            }
        }
        return null;
    }

    // Cuts lines while the failure stays (Zeller and Hildebrandt's delta debugging, 2002).
    internal static string Reduce(string text, Func<string, bool> fails) {
        var lines = text.Split('\n').ToList();
        for (var shrunk = true; shrunk;) {
            shrunk = false;
            for (var size = lines.Count / 2; size > 0; size = size > 8 ? size / 2 : size - 1) {
                for (var i = 0; i + size <= lines.Count;) {
                    var fewer = lines.Take(i).Concat(lines.Skip(i + size)).ToList();
                    if (fails(string.Join('\n', fewer))) {
                        lines = fewer;
                        shrunk = true;
                    } else {
                        i++;
                    }
                }
            }
        }
        return string.Join('\n', lines);
    }
}
