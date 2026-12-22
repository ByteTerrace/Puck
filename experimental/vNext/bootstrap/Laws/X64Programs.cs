using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Compare random PIR with x86-64 (McKeeman 1998). By default generate 200 modules, each equally likely
// to use sim/pure or node code. Instruction chooses Shape with probability 1/4. Node cases can include
// float32, stack buffers, atomic operations and indirect calls. No OS calls, unit64 or float16.
// For four inputs compare returns and 512 bytes of memory with ordinary and inlined code. The watched run
// checks returns and register preservation only. Reduce drops lines while any mismatch persists.
public static class X64Programs {
    sealed class Generator(Random rng) {
        static readonly string[] Scalars = ["i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64", "i128", "u128", "fixed64", "fixed32", "bool", "fixed64x2", "i32x3", "i128x2", "u32x4", "u32x4", "u64x4", "u64x4"];
        // Simulation forbids floats.
        static readonly string[] Floats = ["float32", "float32", "float32x2"];
        static readonly string[] Tables = ["i8", "u16", "i32", "u64", "i128", "fixed64", "fixed32", "bool", "u32"];
        readonly StringBuilder sb = new();
        readonly List<(string Name, string Type)> scope = [];
        readonly List<(string Name, string[] Params, string[] Results)> helpers = [];
        // Previously emitted expressions (for CSE) and visible loop counters with their upper bounds.
        readonly List<(string Type, string Text)> written = [];
        readonly List<(string Name, string Type, int Most)> counters = [];
        int next, depth, budget;
        // True for node-effect modules; memory is true when %self is in scope.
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
        // Encode stack buffer size in the generator type name ("stack72"); PIR uses ptr.
        static int Buffer(string type) => type.StartsWith("stack", StringComparison.Ordinal) ? int.Parse(type[5..]) : 0;
        static string Spelled(string type) => Buffer(type) > 0 ? "ptr" : type;

        static int Bytes(string type) => Element(type) switch { "bool" or "i8" or "u8" => 1, "i16" or "u16" => 2, "i32" or "u32" or "fixed32" or "float32" => 4, "i128" or "u128" => 16, _ => 8 } * Lanes(type);

        string Value(string type) {
            if (Buffer(type) is > 0 and var least) {
                var large = scope.Where(v => Buffer(v.Type) >= least).ToList();
                return large.Count > 0 ? large[rng.Next(large.Count)].Name : Def(type, $"stack {least}");
            }
            // Prefer unread values to expose bugs and avoid reusing constants that fold away.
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

        // Replace scalar float32 NaNs with 1 before storing because hardware NaN bit patterns vary.
        string Kept(string t) {
            var v = Value(t);
            if (t != "float32") return v;
            var ordered = Def("bool", $"eq %{v}, %{v}");
            return Def(t, $"select %{ordered}, %{v}, %{Def(t, "const float32 1")}");
        }

        // Returns a u32 proved to lie in 0..=most (most = 2^k - 1).
        string Index(int most) {
            var low = Def("u32", $"and %{Value("u32")}, %{Def("u32", $"const u32 {most}")}");
            return Def("u32", $"prove %{low}, 0, {most}");
        }

        // Exercise scaled addresses, repeated expressions, reads separated from use by a possibly aliasing store,
        // powers of two, counted loops, identical branches, dead-arm loads and comparisons near range endpoints.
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

        // Build an in-bounds address from a buffer of at least 16 bytes, or return null if none is in scope.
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
                    // Zero offsets: self-subtraction and masked-zero shift.
                    var none = rng.Next(2) == 0 ? Def(type, $"sub.wrap %{count}, %{count}") : Def(type, $"shl %{Def(type, $"and %{count}, %{Def(type, $"const {type} 0")}")}, %{Def(type, $"const {type} {rng.Next(20, 63)}")}");
                    count = rng.Next(2) == 0 ? Def(type, $"add.wrap %{count}, %{none}") : none;
                    break;
                }
                case 0: {
                    // Wrap past type bounds and back; only pointer-width arithmetic preserves wrap across address lowering.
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
                    // Shift the base to the last possible index, then use a nonpositive offset from there.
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
                // Multiply index by scale factor as lowered from source indexing.
                step = stride % 4 == 0 && rng.Next(2) == 0 ? 4 : 1;
                var by = stride / step;
                count = BitOperations.IsPow2(by) && rng.Next(2) == 0
                    ? Def(type, $"{Pick("shl", "shl.wrap")} %{count}, %{Def(type, $"const {type} {BitOperations.Log2((uint)by)}")}") : Def(type, $"{Pick("mul", "mul.wrap")} %{count}, %{Def(type, $"const {type} {by}")}");
            }
            var rest = room - most * stride;
            var at = Def($"stack{rest}", $"index %{p}, %{count}, {step}");
            if (rest > 8 && rng.Next(3) == 0) {
                var past = rng.Next(1, Math.Min(rest, 17));
                at = Def($"stack{rest - past}", $"offset %{at} + {past}");
            }
            return at;
        }

        // Computes the wrapping byte difference between two derived addresses.
        void Distance() {
            var have = scope.Where(v => Buffer(v.Type) >= 16).ToList();
            if (have.Count == 0) return;
            var from = have[rng.Next(have.Count)].Name;
            var to = from;
            for (var n = rng.Next(1, 4); n > 0; n--) {
                to = rng.Next(3) == 0 ? Def("address", $"offset %{to} + {rng.Next(int.MinValue, int.MaxValue)}")
                    : rng.Next(2) == 0 ? Def("address", $"offset %{to} + {rng.Next(-64, 64)}") : Def("address", $"index %{to}, %{Value(Pick("u8", "i32", "u32", "u64", "i64"))}, {Pick("1", "2", "3", "8", "24", "64", "4096")}");
            }
            // Only the relative difference is run-independent; raw addresses vary across runs.
            var (x, y) = (Fresh(), Fresh());
            Line($"%{x} = convert u64, %{to}");
            Line($"%{y} = convert u64, %{from}");
            var apart = Fresh();
            Line($"%{apart} = sub.wrap %{x}, %{y}");
            scope.Add((apart, "u64"));
        }
        // Count of Ways patterns emitted.
        public int Crossings { get; private set; }

        // Merge two pointers. Include small offsets, both i32 limits and steps just beyond ±2^30, where
        // Compiler.Values stops combining offsets. In loops the same branch also decides whether to continue.
        void Ways() {
            if (!node) return;
            Crossings++;
            var buffer = Def("stack64", "stack 64");
            var have = scope.Where(v => Buffer(v.Type) >= 64 && v.Name != buffer).Select(v => v.Name).ToList();
            var other = have.Count > 0 && rng.Next(4) != 0 ? have[rng.Next(have.Count)] : Def("stack64", "stack 64");
            if (rng.Next(3) != 0) {
                // Add a masked-zero index to exercise register-based addressing.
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
            // Store only the relative difference, which is independent of base address.
            void Apart(string far, string near) {
                var (x, y) = (Fresh(), Fresh());
                Line($"%{x} = convert u64, %{far}");
                Line($"%{y} = convert u64, %{near}");
                Line($"%{apart} = sub.wrap %{x}, %{y}");
                scope.Add((apart, "u64"));
                // Store the difference so a wrong displacement can affect observable memory.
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
                    // Walk back into valid buffer memory before reading.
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
            // Keep the continuation short so the selector can duplicate it. Compare the chosen pointer and its offset after the loop.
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

        // Loads a narrower integer from memory, widens it, and combines it in a wider operation.
        void Widened() {
            var (narrow, wide) = rng.Next(5) switch { 0 => ("u8", "u32"), 1 => ("i8", "i64"), 2 => ("u32", "u64"), 3 => ("i32", "i64"), _ => ("u16", "u64") };
            if (Place(narrow) is not { } at) return;
            var v = Def(wide, $"convert {wide}, %{Def(narrow, $"load {narrow}, %{at.Name} + {at.At}")}");
            var r = Def(wide, $"{Pick("add.wrap", "sub.wrap", "mul.wrap", "and", "xor")} {(rng.Next(2) == 0 ? $"%{v}, %{Value(wide)}" : $"%{Value(wide)}, %{v}")}");
            if (rng.Next(2) == 0 && Place(wide) is { } to) Line($"store %{r}, %{to.Name} + {to.At}");
        }

        // Returns a small buffer offset chosen to create frequent aliasing.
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

        // Conditional branch over bit tests or bounds, loaded from memory when available.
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
        // Allow larger bounds on outer loops to exercise two-iteration unrolling.
        int Turns(int least, int past) => depth == 0 && rng.Next(5) == 0 ? rng.Next(15, 33) : rng.Next(least, past);

        // Emit identical arms, then sometimes retest the condition after a possible memory operation.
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

        // Guard the load with %far == 0. Native runs pass the nonzero distance to the page checked for residency.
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

        // Masked low bits, high bits, wrapping add, and shift compared against constants near endpoints.
        void Few() {
            var t = Pick("u8", "u16", "u32", "u64", "i16", "i32", "i64");
            var it = Kinds.Named(t)!.Value;
            var (x, most) = (Value(t), (BigInteger.One << rng.Next(1, Int.Width(it) - 1)) - 1);
            var (mask, edge) = (Def(t, $"const {t} {most}"), Int.MaxOf(it) - (rng.Next(3) == 0 ? most / 2 : most) + rng.Next(-1, 2));
            var low = Def(t, $"and %{x}, %{mask}");
            if (rng.Next(2) == 0) low = Def(t, $"prove %{low}, 0, {most}");
            // Claim a proof only where the mask leaves room for the shift.
            var up = rng.Next(1, Int.Width(it));
            string[] all = [low, Def(t, $"{Pick("sub", "sub.wrap")} %{x}, %{low}"), Def(t, $"add.wrap %{low}, %{Def(t, $"const {t} {BigInteger.Min(edge, Int.MaxOf(it))}")}"),
                Def(t, $"{(most << up <= Int.MaxOf(it) ? Pick("shl", "shl", "shl.wrap") : "shl.wrap")} %{low}, %{Def(t, $"const {t} {up}")}")];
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

        // Make a loop index or a stepping variable available for address generation.
        void Walk() {
            var (bound, name, result) = (Turns(1, 9), Fresh(), Fresh());
            var type = Pick("u32", "u64", "i64", "u32", "u64", "i64", "u8", "i16");
            var (carries, step, start) = (rng.Next(2) == 0, rng.Next(1, 3), rng.Next(0, 3));
            // A carried unsigned counter can start just below wraparound.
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
                // Keep large loop bodies short to match the unrolling threshold.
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
                    Def(t, $"{Pick("shl.wrap", "shr")} %{Value(t)}, %{n}");
                    break;
                }
                case 8: Def(t, $"select %{Value("bool")}, %{Value(t)}, %{Value(t)}"); break;
                case 16 when !IsFloat(t) || rng.Next(2) == 0: {
                    if (Element(t) == "bool") break;
                    // Fixed-point clamp bounds must be ordered; integer clamps may cross.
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
                    // Exercise shuffles of two vectors, sometimes replacing a lane with an independent scalar.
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
                        case 0: Def(v, $"{Pick("shl.wrap", "shr")} %{Value(v)}, %{Def("u32", $"const u32 {rng.Next(32)}")}"); break;
                        case 1: Def(v, $"{Pick("bswap", "not")} %{Value(v)}"); break;
                        case 2: Def(v, $"insert %{Value(v)}, {rng.Next(4)}, %{Value("u32")}"); break;
                        default: Def(v, $"{Pick("add.wrap", "sub.wrap", "mul.wrap", "and", "xor", "min")} %{Value(rng.Next(2) == 0 ? v : "u32")}, %{Value(v)}"); break;
                    }
                    break;
                }
                case 26: {
                    // Include u64x4 products with operands just inside or outside 32 bits. Masks and shifts may be reused.
                    const string v = "u64x4";
                    string Half(string type) => rng.Next(5) switch {
                        0 => Def(type, $"const {type} {(type == v ? $"({rng.NextInt64(1L << 32)}, 4294967295, {rng.Next(9)}, {rng.NextInt64(1L << 32)})" : rng.NextInt64(1L << 32))}"),
                        1 => Def(type, $"shr %{Value(type)}, %{Def("u64", $"const u64 {(rng.Next(3) == 0 ? rng.Next(33, 64) : rng.Next(31, 33))}")}"),
                        var n => Def(type, $"and %{Value(type)}, %{Def("u64", $"const u64 {(n == 2 ? Pick("4294967296", "65535") : "4294967295")}")}"),
                    };
                    switch (rng.Next(4)) {
                        case 0: Def(v, $"{Pick("shl.wrap", "shr")} %{Value(v)}, %{Def("u64", $"const u64 {rng.Next(64)}")}"); break;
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
                            Def(word, $"bswap %{Def(word, $"load {word}, %self + {8 * rng.Next(32)}")}");  // candidate for movbe if the load has one use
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
                    var h = helpers[0];  // scalar-only helper for indirect callptr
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
                // Load only integers or float32; arbitrary bytes may be invalid bool or fixed-point values.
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
                    // Carry/borrow chain with optional interleaved instructions affecting flags.
                    var op = Pick("add.carry", "sub.borrow");
                    var carried = Value("bool");
                    for (var n = rng.Next(1, 5); n > 0; n--) {
                        var (x, y) = (Value("u64"), Value("u64"));
                        var (word, over) = (Fresh(), Fresh());
                        Line($"%{word}, %{over} = {op} %{x}, %{y}, %{carried}");
                        scope.AddRange([(word, "u64"), (over, "bool")]);
                        carried = over;
                        if (rng.Next(3) == 0) {
                            Instruction();  // mix flag-preserving and flag-clobbering instructions
                        }
                    }
                    break;
                }
                case 20 or 21 or 22: {
                    var have = scope.Where(v => Buffer(v.Type) >= Bytes(t)).ToList();
                    if (have.Count == 0 || rng.Next(4) == 0) {
                        var size = rng.Next(24) == 0 ? rng.Next(4000, 40_000) : rng.Next(1, 257);  // occasionally exceeds eight 4 KiB pages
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
                        // Exclude the signed minimum so neg/abs cannot overflow.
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

        // Loop condition computed inside an if (possibly nested) to exercise branch fusion.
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
                // Choose the sign from input and sample near the biased product or rounded result limit.
                var by = new long[] { 1, 2, 32768, 65535, 65536, 65537 }[rng.Next(6)];
                var limit = by <= 2 ? (BigInteger)long.MaxValue - 32768 : (BigInteger)long.MaxValue * Fixed.One + 32767;
                var edge = (long)BigInteger.Min(long.MaxValue, limit / by + rng.Next(-1, 2));
                string Real(long x) => Fixed.Shortest(Kind.Fixed64, x);
                var sign = Def("bool", $"lt %{names[0]}, %{Def("i64", "const i64 0")}");
                var x = Def("fixed64", $"select %{sign}, %{Def("fixed64", $"const fixed64 {Real(-edge)}")}, %{Def("fixed64", $"const fixed64 {Real(edge)}")}");
                var proved = Def("fixed64", $"prove %{x}, {Real(-edge)}, {Real(edge)}");
                var product = Def("fixed64", $"mul %{proved}, %{Def("fixed64", $"const fixed64 {Real(by)}")}");
                Line($"store %{product}, %self + 496");

                // Exercise standard and 65-bit reciprocal division across both signs and word limits.
                var t = Pick("i64", "u64");
                var d = t == "u64" ? Pick("1", "7", "10", "4294967296", "9223372036854775809", "18446744073709551615", ((ulong)rng.NextInt64(1, long.MaxValue) * 2 + 1).ToString())
                    : Pick("2", "3", "-7", "-8", "-9223372036854775808", "9223372036854775807", rng.NextInt64(2, long.MaxValue).ToString());
                var divisor = Def(t, $"const {t} {d}");
                var extreme = t == "u64" ? "18446744073709551615" : "-9223372036854775808";
                var dividend = Def(t, $"select %{sign}, %{Def(t, $"const {t} {extreme}")}, %{Def(t, $"load {t}, %self + 480")}");
                Line($"store %{Def(t, $"div %{dividend}, %{divisor}")}, %self + 480");
                Line($"store %{Def(t, $"rem %{dividend}, %{divisor}")}, %self + 488");

                // Wrapping multiply by a power of 2 can drop high bits and return less than `least << up`.
                var u = Pick("u8", "u16", "u32", "u64");
                var width = Int.Width(Kinds.Named(u)!.Value);
                var up = rng.Next(1, width);
                var least = (BigInteger.One << rng.Next(1, width - up + 1)) - 1;
                var some = Def(u, $"max %{Def(u, $"load {u}, %self + 456")}, %{Def(u, $"const {u} {least}")}");
                var moved = Def(u, $"mul.wrap %{some}, %{Def(u, $"const {u} {BigInteger.One << up}")}");
                var below = Def("bool", $"lt %{moved}, %{Def(u, $"const {u} {least << up}")}");
                Line($"store %{moved}, %self + 464");
                Line($"store %{Def("u32", $"select %{below}, %{Def("u32", "const u32 1")}, %{Def("u32", "const u32 2")}")}, %self + 472");
            }
            Line(End("return", rs));
            sb.Append("}\n");
        }
    }

    public static unsafe void Programs() {
        foreach (var type in new[] { "i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64" }) {
            var text = Wrapped(type);
            if (Differs(text, 1, true) is { } how) {
                var least = Reduce(text, t => Differs(t, 1, false) is not null);
                throw new LawFailure($"numbers beside a wrapping {type}: {how}\n{least}\n{Differs(least, 1, false)}");
            }
        }
        Console.WriteLine($"x86/programs: {Differ(40, 7)} two-way pointer merges generated");
    }

    // Each wrapping sum, difference and product of a loaded value with 0, 1 and the ends of its type on either side.
    // The result is widened to 64 bits, which shows a register whose upper bits are not those of the type.
    static string Wrapped(string type) {
        var kind = Kinds.Named(type)!.Value;
        var wide = Int.Signed(kind) ? "i64" : "u64";
        var sb = new StringBuilder($"module wrapped\n\nfn @main(%self: ptr, %a: i64, %b: u32, %c: fixed64, %far: i64) -> (i64) effect sim {{\n  %x = load {type}, %self + 456\n  %s0 = const {wide} 0\n");
        var n = 0;
        foreach (var number in new[] { 0, 1, Int.MinOf(kind), Int.MaxOf(kind) }) {
            foreach (var op in new[] { "add.wrap", "sub.wrap", "mul.wrap" }) {
                foreach (var turned in new[] { false, true }) {
                    sb.Append($"  %n{n} = const {type} {number}\n  %r{n} = {op} {(turned ? $"%n{n}, %x" : $"%x, %n{n}")}\n");
                    sb.Append($"  %w{n} = {(type == wide ? $"add.wrap %r{n}, %s0" : $"convert {wide}, %r{n}")}\n");
                    sb.Append($"  %m{n} = const {wide} 31\n  %t{n} = mul.wrap %s{n}, %m{n}\n  %s{n + 1} = add.wrap %t{n}, %w{n}\n");
                    n++;
                }
            }
        }
        sb.Append(wide == "i64" ? $"  return %s{n}\n" : $"  %out = wrap i64, %s{n}\n  return %out\n");
        return sb.Append("}\n").ToString();
    }

    // Counts generated `Ways` patterns (two-way pointer merges).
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

    // Native %far points from self to this page. Check residency after the ordinary and inlined calls.
    // Refused reductions do not count as mismatches. The original program must verify and run.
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
        var called = Compiler.Inliner.Run(module, ["main"]);
        using var inlined = Native.Load(called, ["main"]);
        using var watched = Native.Watched(module, "main");
        Passes[] passes = [new(module), new(called)];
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
            foreach (var made in passes) {
                if (made.Differs("main", before, [[0], [args[0]], [args[1]], [args[2]], [1]], memory, want) is { } wrong) return $"main({string.Join(", ", args)}): {wrong}";
            }
            // Run watched code first because it restores clobbered registers to report which callee failed.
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
                    return $"main({string.Join(", ", args)}), after {how}: expected the dead branch's page to stay nonresident, found it resident";
                }
                if (want != got) return $"main({string.Join(", ", args)}) is {want}, and {how} gives {got}";
                var at = memory.AsSpan().CommonPrefixLength(machine);
                if (at < memory.Length) return $"main({string.Join(", ", args)}) leaves byte {at} {memory[at]}, and {how} {machine[at]}";
            }
        }
        return null;
    }

    // Delta-debugs text by removing line chunks while fails remains true (Zeller & Hildebrandt 2002).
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
