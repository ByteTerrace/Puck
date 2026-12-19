using System.Numerics;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// What each pass between PIR and x86-64 rests on (bootstrap/Compiler/README.md, "What each pass assumes"), put to it by programs made for it.
/// <see cref="X64Programs"/> finds what nobody thought of; these hold what somebody did.
/// </summary>
public static unsafe class X64PassLaws {
    /// <summary>Compare a function's result and the memory it leaves with the reference interpreter.</summary>
    static void Alike(Module module, string function, byte[] memory, string what, params long[] args) {
        using var native = Native.Load(module, [function]);
        Alike(module, native, function, memory, what, args);
    }

    static void Alike(Module module, Native native, string function, byte[] memory, string what, params long[] args) {
        var (want, got) = ((byte[])memory.Clone(), (byte[])memory.Clone());
        var gives = new Interpreter(module, want).Call(function, [[0], .. args.Select(a => new BigInteger[] { a })]);
        long gave;
        fixed (byte* m = got) {
            gave = native.Call(function, [(nint)m, .. args]);
        }
        if (gives.Length > 0) {
            Assert.Equal((long)(ulong)(gives[0][0] & ulong.MaxValue), gave, $"{what}: what it gives");
        }
        Assert.Bytes(want, got, $"{what}: the memory it leaves");
    }

    static Module Read(string pir) {
        var module = Parser.Parse(pir);
        Verifier.Verify(module);
        return module;
    }

    /// <summary>
    /// Two arms with the same text are two arms. PIR's records compare by what they hold, so a pass that asks <c>arm == first.Then</c> takes
    /// the one for the other: the second <c>if</c> here then runs where its condition does not hold.
    /// </summary>
    [Law("x86/arms-that-read-alike")]
    public static void ArmsAlike() {
        foreach (var (arm, what) in new[] { ("", "empty"), ("store %one, %self + 0\n", "with one store"), ("%n = load u32, %self + 8\n store %n, %self + 12\n", "with a load and a store") }) {
            string Arm(int k) => arm.Replace("%n", $"%n{k}", StringComparison.Ordinal);
            foreach (var between in new[] { "", "%b = load u32, %self + 16\n store %b, %self + 20\n" }) {
                foreach (var (second, other) in new[] { ("store %x, %self + 4\n", ""), ("", "store %x, %self + 4\n"), ("store %x, %self + 4\n", "store %y, %self + 4\n") }) {
                    var module = Read($"module twins\nfn @main(%self: ptr, %v: u32) -> () effect sim {{\n %one = const u32 1\n %x = const u32 112\n %y = const u32 7\n %c = lt %v, %one\n" +
                        $" if %c {{\n {Arm(1)} yield\n }} else {{\n {Arm(2)} yield\n }}\n {between} if %c {{\n {second} yield\n }} else {{\n {other} yield\n }}\n return\n}}\n");
                    foreach (var v in new[] { 0, 1 }) {
                        Alike(module, "main", [.. Enumerable.Range(1, 24).Select(i => (byte)i)], $"arms {what}, {(between == "" ? "nothing" : "a read and a write")} between, asked of {v}", v);
                    }
                }
            }
        }
    }

    /// <summary>The source of functions that reach <c>p</c> only where n is not 0, or only then need to.</summary>
    static readonly (string Name, string Body)[] Asked = [
        ("an if", "if n > 0 { return u64(load(u32, p)) }\n  return 7"),
        ("an else", "if n == 0 { return 7 } else { return load(u64, p + 8) }"),
        ("a choice", "return if n > 0 then u64(load(u8, p)) else 7"),
        ("an and", "if n > 0 and load(u8, p) == 1 { return 1 }\n  return 0"),
        ("an or", "if n == 0 or load(u32, p) == 1 { return 1 }\n  return 0"),
        ("an and kept", "let both = n > 0 and load(u64, p) == 1\n  return if both then 1 else 0"),
        ("an index", "if n > 0 { return load(u64, p + wrap(n * 8)) }\n  return 0"),
        ("a sum", "var sum: u64 = n\n  if n > 0 { sum = wrap(sum + load(u64, p)) }\n  return sum"),
        ("a sum each way", "return if n > 0 then wrap(n + load(u64, p)) else wrap(n * 3)"),
        ("the same asked twice", "var sum: u64 = 0\n  if n > 0 { sum = load(u64, p) }\n  store(u64, q, sum)\n  if n > 0 { sum = wrap(sum + load(u64, p + 16)) }\n  return sum"),
        ("a for", "var sum: u64 = 0\n  for i in 0..n bound 9 { sum = wrap(sum + load(u64, p + i * 8)) }\n  return sum"),
        ("a for of records", "var sum: u64 = 0\n  for i in 0..n bound 9 { sum = wrap(sum + load(u64, p + i * 24)) }\n  return sum"),
        ("a while", "var at: u64 = 0\n  while at < n and load(u8, p + at) != 10 bound 64 { at = wrap(at + 1) }\n  return at"),
        ("a break", "for i in 0..8 {\n    if u64(i) >= n { break }\n    if load(u8, p + i) == 10 { return u64(i) }\n  }\n  return 0"),
        ("after a break", "var sum: u64 = 0\n  for i in 0..4 {\n    if n == 0 { break }\n    sum = wrap(sum + load(u64, p + i * 8))\n  }\n  return sum"),
        ("after a return", "if n == 0 { return 0 }\n  var sum: u64 = 0\n  for i in 0..8 { sum = wrap(sum + u64(load(u32, p + i * 4))) }\n  return sum"),
        ("a store", "if n > 0 { store(u64, p, n) }\n  return 0"),
        ("an update", "if n > 0 { store(u64, p, wrap(load(u64, p) + n)) }\n  return 0"),
        ("an atomic", "return if n > 0 then add(u64, p, n) else 0"),
        ("one of two", "let from = if n > 0 then p else q\n  return load(u64, from)"),
        ("a call", "return if n > 0 then first(p) else 0"),
    ];

    /// <summary>
    /// Nothing is read or written before the condition that allows it: no pass moves what reaches memory up, out of an arm, a loop or the right
    /// side of an <c>and</c>. The address may be no memory at all where the condition does not hold.
    /// </summary>
    [Law("x86/reach-waits-for-its-condition")]
    public static void ReachWaits() {
        using var page = new Untouched();
        var spare = new ulong[16];
        foreach (var (name, body) in Asked) {
            var c = FrontLaws.Compile($"module Asked\nfn first(p: ptr) -> u64 {{ return load(u64, p) }}\nexport fn ask(p: ptr, q: ptr, n: u64) -> u64 {{\n  {body}\n}}\n");
            Assert.True(c.Succeeded, $"{name}: {string.Join("\n", c.Diagnostics)}");
            var pir = c.Modules["Asked"].Pir!;
            foreach (var (module, how) in new[] { (pir, "as it is"), (Compiler.Inliner.Run(pir, ["ask"]), "inlined") }) {
                using var native = Native.Load(module, ["ask"]);
                fixed (ulong* q = spare) {
                    native.Call("ask", page.At, (nint)q, 0);
                    Assert.True(!page.IsReached, $"{name}, {how}: it reaches p where n is 0");
                    native.Call("ask", page.At, (nint)q, 1);
                    Assert.True(page.IsReached, $"{name}, {how}: it does not reach p where n is 1, so the law sees nothing");
                }
                page.Renew();
            }
        }
    }

    /// <summary>
    /// What follows the <c>if</c> that ends a loop's turn is selected once for each arm, so an address made there is each arm's own. One arm gives an
    /// address in a register and the other a buffer's, which takes none; the steps are too long together for <see cref="Compiler.Values"/> to make one
    /// of them, so the first stays an address that the second starts from.
    /// </summary>
    [Law("x86/addresses-of-each-arm")]
    public static void AddressesOfArms() {
        foreach (var (then, otherwise) in new[] { ("self", "room"), ("room", "self") }) {
            foreach (var step in new[] { 8, -8 }) {
                var module = Read($"module arms\nfn @main(%self: ptr, %most: i64) -> (i64) effect node {{\n %room = stack 64\n %m = wrap u32, %most\n %last = loop %i bound 4 carry(%p: ptr = %self) -> (ptr) {{\n"
                    + $"  %c = lt %i, %m\n  %from, %go = if %c -> (ptr, bool) {{\n   %yes = const bool true\n   yield %{then}, %yes\n  }} else {{\n   %no = const bool false\n   yield %{otherwise}, %no\n  }}\n"
                    + $"  %near = offset %from + {step}\n  %far = offset %near + 1500000000\n  next %far while %go\n }}\n"
                    + $" %x = convert u64, %last\n %y = convert u64, %{otherwise}\n %d = sub.wrap %x, %y\n %r = wrap i64, %d\n return %r\n}}\n");
                using var native = Native.Load(module, ["main"]);
                foreach (var most in new[] { 0, 1, 3 }) {
                    Alike(module, native, "main", new byte[64], $"{then}, then {otherwise} at turn {most}, {step} bytes on", most);
                }
            }
        }
    }

    /// <summary>
    /// An address far from a buffer of the frame, or from a table, is as far as it says. Either is a place and a displacement of 32 bits to the
    /// processor, and the buffer's own place in the frame is part of that: a step of nearly 2^31 and the two together pass its end.
    /// </summary>
    [Law("x86/far-from-a-buffer")]
    public static void FarFromBuffer() {
        long[] steps = [int.MinValue, int.MinValue + 1, int.MinValue + 33, -(1L << 30) - 8, -(1L << 20) - 8, -8, 8, 64, (1L << 20) + 8, (1L << 30) + 8, int.MaxValue - 33, int.MaxValue];
        var memory = stackalloc long[8];
        foreach (var (from, what) in new[] { ("stack 64", "a buffer"), ("address @primes", "a table"), ("offset %self + 0", "an address in a register") }) {
            foreach (var count in new[] { "", "3", "unknown" }) {
                var text = new StringBuilder("module far\ntable @primes u32 [2, 3, 5, 7]\n");
                var wanted = new List<long>();
                foreach (var first in steps) {
                    foreach (var second in steps) {
                        // Two steps, with or without a count between; more buffers than one, so that this one lies lower in the frame.
                        var index = count switch { "" => "%b = offset %a + 0", "3" => "%n = const u64 3\n %b = index %a, %n, 8", _ => "%n = wrap u64, %v\n %b = index %a, %n, 8" };
                        text.Append($"fn @f{wanted.Count}(%self: ptr, %v: i64) -> (i64) effect node {{\n %low = stack 200\n %from = {from}\n %one = const i64 1\n store %one, %low + 0\n"
                            + $" %a = offset %from + {first}\n {index}\n %c = offset %b + {second}\n %x = convert u64, %c\n %y = convert u64, %from\n %d = sub.wrap %x, %y\n %r = wrap i64, %d\n return %r\n}}\n");
                        wanted.Add(first + second + (count == "" ? 0 : 24));
                    }
                }
                var module = Read(text.ToString());
                using var native = Native.Load(module, [.. Enumerable.Range(0, wanted.Count).Select(i => $"f{i}")]);
                for (var i = 0; i < wanted.Count; i++) {
                    Assert.Equal(wanted[i], native.Call($"f{i}", (nint)memory, 3), $"{what}, {steps[i / steps.Length]} and then {steps[i % steps.Length]} bytes on{(count == "" ? "" : $", with a count {(count == "3" ? "of 3" : "from outside")} between")}");
                }
            }
        }
    }

    /// <summary>The first word fits a displacement. The last can be past 2^31, even past two displacements together.</summary>
    [Law("x86/last-word-over-the-edge")]
    public static void LastWord() {
        var bytes = Enumerable.Range(1, 64).Select(i => (byte)i).ToArray();
        foreach (var type in new[] { "u128", "vec4<u32>", "vec4<u64>", "vec4<u128>" }) {
            foreach (var step in new[] { int.MinValue, -1, 0, int.MaxValue }) {
                foreach (var offset in new[] { 0, int.MaxValue - 8, int.MaxValue - 7, int.MaxValue }) {
                    var before = step == -1 ? int.MinValue : 0;
                    var module = Read($$"""
                        module edge
                        fn @copy(%src: ptr, %dst: ptr) -> () effect node {
                          %p = offset %src + {{before}}
                          %q = offset %dst + {{before}}
                          %a = offset %p + {{step}}
                          %b = offset %q + {{step}}
                          %x = load {{type}}, %a + {{offset}}
                          store %x, %b + {{offset}}
                          return
                        }
                        """);
                    // Check the selected addresses before running either access. A wrapped store could be 4 GiB off.
                    var distance = (long)before + step + offset;
                    var offsets = new Dictionary<int, long>();
                    var (read, written) = (0, 0);
                    foreach (var op in Selector.Select(module, module.Functions.Single(), true, Native.Platform).Operations) {
                        if (op.Code is not (Code.Address or Code.Load or Code.Store or Code.Packed)) {
                            continue;
                        }
                        var m = op.Uses[0];
                        var at = offsets.GetValueOrDefault(op.Uses[m.From].Register) + m.Past;
                        if (op.Code == Code.Address) {
                            offsets.Add(op.Defines.Single(), at);
                        } else {
                            var loads = op.Code == Code.Load || op.PackedOp == PackedOp.Load;
                            Assert.Equal(distance + 8 * (loads ? read++ : written++), at, $"{type} {op.Code} at {distance}");
                        }
                    }
                    var target = new byte[bytes.Length];
                    using var native = Native.Load(module, ["copy"]);
                    fixed (byte* src = bytes, dst = target) {
                        native.Call("copy", (nint)src - distance, (nint)dst - distance);
                    }
                    var size = type switch { "vec4<u128>" => 64, "vec4<u64>" => 32, _ => 16 };
                    Assert.Bytes(bytes[..size], target[..size], $"{type} at {step} + {offset}");
                }
            }
        }
        RecordsAtEnds();
        AddressesAcrossCall();
        FrameAtEnds();
    }

    static void RecordsAtEnds() {
        foreach (var distance in new long[] { int.MinValue - 1L, int.MinValue, int.MaxValue - 7, int.MaxValue, int.MaxValue + 1L }) {
            var c = FrontLaws.Compile($$"""
                module Edge
                struct Row { first: u64 last: u64 }
                export fn copy(src: ptr, dst: ptr) {
                  Row(dst + i64({{distance}})) = Row(src + i64({{distance}}))
                }
                """);
            Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
            using var native = Native.Load(c.Modules["Edge"].Pir!, ["copy"]);
            var bytes = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            var target = new byte[16];
            fixed (byte* src = bytes, dst = target) {
                native.Call("copy", (nint)src - distance, (nint)dst - distance);
            }
            Assert.Bytes(bytes, target, $"a struct at {distance}");
        }
    }

    // Pass and return addresses on the stack. Keep them and a packed vector live across the call.
    static void AddressesAcrossCall() {
        int[] scales = [1, 2, 4, 8, 9, int.MaxValue];
        var places = (from step in new[] { int.MinValue, int.MaxValue } from scale in scales select (step, scale)).ToArray();
        var ids = Enumerable.Range(0, places.Length);
        string List(string prefix) => string.Join(", ", ids.Select(i => $"%{prefix}{i}"));
        var types = string.Join(", ", ids.Select(_ => "ptr"));
        var parameters = string.Join(", ", ids.Select(i => $"%a{i}: ptr"));
        var text = new StringBuilder($"module across\nfn @back({parameters}) -> ({types}) effect node {{\n return {List("a")}\n}}\n"
            + "fn @main(%self: ptr, %n: i64) -> () effect node {\n %v = load vec4<u32>, %self + 0\n");
        foreach (var i in ids) {
            text.Append($" %p{i} = index %self, %n, {places[i].scale}\n %q{i} = offset %p{i} + {places[i].step}\n");
        }
        text.Append($" {List("r")} = call @back({List("q")}) -> ({types})\n");
        foreach (var i in ids) {
            text.Append($" store %q{i}, %self + {16 * i}\n store %r{i}, %self + {16 * i + 8}\n");
        }
        text.Append($" store %v, %self + {16 * places.Length}\n return\n}}\n");
        var module = Read(text.ToString());
        var f = Selector.Select(module, module.Functions[1], true, Native.Platform);
        Assert.True(f.OutgoingSlots > 0 && Allocator.Allocate(f).Slots > 2, "stack arguments, results and spills");
        using var native = Native.Load(module, ["main"]);
        var words = stackalloc long[2 * places.Length + 2];
        foreach (var n in new long[] { int.MinValue - 1L, int.MinValue, -1, 1, int.MaxValue, int.MaxValue + 1L }) {
            (words[0], words[1]) = (n, ~n);
            native.Call("main", (nint)words, n);
            foreach (var i in ids) {
                var (step, scale) = places[i];
                var expected = (long)words + n * scale + step;
                Assert.Equal(expected, words[2 * i], $"spilled {n} * {scale} + {step}");
                Assert.Equal(expected, words[2 * i + 1], $"returned {n} * {scale} + {step}");
            }
            Assert.Equal((n, ~n), (words[2 * places.Length], words[2 * places.Length + 1]), "packed spill");
        }
    }

    // Compile only. No machine running the laws needs a gigabyte of stack.
    static void FrameAtEnds() {
        static FunctionCode Frame(int size, int step) {
            var module = Read($"module deep\nfn @main() -> (ptr) effect node {{\n %p = stack {size}\n %q = offset %p + {step}\n return %q\n}}\n");
            return Emitter.Emit(Selector.Select(module, module.Functions.Single(), true, Native.Platform));
        }
        // Each of these buffers separately fits the language's one MiB limit.
        var many = Read("module deep\nfn @large(%x: u64) -> () effect node {\n"
            + string.Concat(Enumerable.Range(0, 2048).Select(i => $" %p{i} = stack 1048576\n store %x, %p{i} + 0\n")) + " return\n}\n");
        Assert.Refuses("R008", () => Emitter.Emit(Selector.Select(many, many.Functions.Single(), true, Native.Platform)), "the buffers together do not fit");
        foreach (var (size, step) in new[] { ((1 << 30) + 16, -(1 << 30)), (int.MaxValue - 31, -(1 << 20)) }) {
            var f = Frame(size, step);
            Assert.Equal(size + 16, f.FrameBytes, "the buffer and two frame words");
            // Skip the prologue. Its stack probe can use exactly the same displacement from rsp.
            var body = f.Code.AsSpan(f.Unwind![1]);
            var found = false;
            for (var at = 0; at + 8 <= body.Length; at++) {
                if (body[at] is 0x48 or 0x4c && body[at + 1] == 0x8d && (body[at + 2] & 0xc7) == 0x84 && body[at + 3] == 0x24
                    && BitConverter.ToInt32(body[(at + 4)..]) == step) {
                    found = true;
                    break;
                }
            }
            Assert.True(found,
                $"rbp {step} - {size} should be rsp {step}: {Convert.ToHexString(f.Code)}");
        }
        Assert.Refuses("R008", () => Frame(int.MaxValue - 15, 0), "the frame including its two words exceeds what FrameBytes holds");
        Assert.Refuses("R008", () => Frame(int.MaxValue, 0), "the buffer rounds up past the last displacement");

        // A Win64 inbound thunk saves xmm6 above its outgoing arguments. Count the displacement
        // the unwinder will read as well as the one the instruction uses (UNWIND_CODE, ops 8 and 9).
        foreach (var offset in new[] { 0, (1 << 20) - 16, 1 << 20, int.MaxValue - 47 }) {
            var a = new Assembler();
            var frame = new Frame(a);
            frame.Link();
            frame.Take(offset + 16);
            frame.Save(Xmm.X6, offset);
            frame.End();
            var row = frame.Unwind(a.Finish().Place);
            var recorded = row[5] switch { 0x68 => BitConverter.ToUInt16(row, 6) * 16, 0x69 => BitConverter.ToInt32(row, 6), _ => -1 };
            Assert.Equal(offset, recorded, $"unwind xmm6 at rsp + {offset}");
        }
    }

    /// <summary>A raw index counts from a table, but is not a lookup. Here it counts all the way back to the caller's memory.</summary>
    [Law("x86/index-beyond-a-table")]
    public static void BeyondTable() {
        foreach (var write in new[] { "store %v, %self + 0", "%was = atomic.exchange u64, %self + 0, %v" }) {
            foreach (var step in new[] { 0, int.MinValue, int.MaxValue }) {
                var module = Read($$"""
                    module beyond
                    table @k u64 [7, 11]
                    fn @main(%self: ptr, %v: u64) -> (u64) effect node {
                      %base = address @k
                      %x = convert u64, %self
                      %y = convert u64, %base
                      %delta = sub.wrap %x, %y
                      %step = const i64 {{step}}
                      %by = wrap u64, %step
                      %n = sub.wrap %delta, %by
                      %p = index %base, %n, 1
                      %q = offset %p + {{step}}
                      %old = load u64, %q + 0
                      {{write}}
                      %sum = add.wrap %old, %v
                      return %sum
                    }
                    """);
                Alike(module, "main", BitConverter.GetBytes(23L), $"{write} after reading by index with step {step}", 42);
            }
        }
    }

    /// <summary>The arm which leaves is placed after the loop. Turning the jump must keep the answer for unordered operands.</summary>
    [Law("x86/unordered-loop-exits")]
    public static void Unordered() {
        foreach (var op in new[] { "eq", "ne", "lt", "le", "gt", "ge" }) {
            foreach (var leaves in new[] { false, true }) {
                var module = Read($$"""
                    module floats
                    fn @main(%self: ptr) -> (u32) effect node {
                      %x = load f32, %self + 0
                      %y = load f32, %self + 4
                      %z = const u32 0
                      %yes = const bool true
                      %no = const bool false
                      %last = loop %i bound 3 carry(%p: u32 = %z) -> (u32) {
                        %c = {{op}} %x, %y
                        %go = if %c -> (bool) {
                          yield %{{(leaves ? "no" : "yes")}}
                        } else {
                          yield %{{(leaves ? "yes" : "no")}}
                        }
                        next %i while %go
                      }
                      return %last
                    }
                    """);
                using var native = Native.Load(module, ["main"]);
                float[] values = [float.NaN, float.NegativeInfinity, -0f, 0f, 1f, float.PositiveInfinity];
                foreach (var x in values) {
                    foreach (var y in values) {
                        Alike(module, native, "main", [.. BitConverter.GetBytes(x), .. BitConverter.GetBytes(y)], $"{x} {op} {y}, leaves on {leaves}");
                    }
                }
            }
        }
    }

    static readonly string[] Whole = ["u8", "i8", "u16", "i16", "u32", "i32", "u64", "i64"];

    /// <summary>
    /// A loop that is written out, taken two turns at once, counted by a value it carries or walked by an address gives what its turns give one by
    /// one, where the value it carries comes to the end of its type, goes past it, or passes zero.
    /// </summary>
    [Law("x86/loops-at-the-types-ends", Slow = true, Most = 160)]
    public static void LoopsAtEnds() {
        var tried = 0;
        foreach (var type in Whole) {
            var t = Enum.Parse<IntType>(type, true);
            var (least, most) = (Int.MinOf(t), Int.MaxOf(t));
            var text = new StringBuilder("module ends\n");
            var cases = new List<string>();
            foreach (var bound in new[] { 1, 2, 3, 7, 8, 9, 16, 17, 32 }) {
                foreach (var step in new[] { 1, 2, 3, -1, -5 }) {
                    // What it begins with, so that its last next value is an end of the type, one turn's step past it, or around zero.
                    var end = step > 0 ? most : least;
                    (BigInteger From, string Mode)[] starts = [(end - (step * bound), "add"), (end - (step * bound) + step, "add.wrap"), (end - step, "add.wrap"), (Int.Signed(t) ? -(step * (bound / 2)) : 0, "add.wrap")];
                    foreach (var (from, mode) in starts.Where(s => s.From >= least && s.From <= most).Distinct()) {
                        foreach (var (index, leaves) in new[] { (false, false), (true, false), (false, true), (true, true) }) {
                            if (step < 0 && !Int.Signed(t)) {
                                continue;
                            }
                            var name = $"f{cases.Count}";
                            cases.Add($"{type} from {from} by {step}, {mode}, bound {bound}{(index ? ", with an index" : "")}{(leaves ? ", leaving by a condition" : "")}");
                            // The value is summed, and is the count of an address wherever all it comes to lies in memory: of 3 bytes for a whole byte, which
                            // wraps from one end to the other, and of 8, which an instruction scales by, and 24, which it does not, near zero.
                            var (far, small) = (from + (step * (bound + 1)), t is IntType.I8 or IntType.U8);
                            var near = BigInteger.Min(from, far) >= -20 && BigInteger.Max(from, far) <= 20;
                            string Reach(int by) => small || near ? $"  %at{by} = index %{(t == IntType.U8 ? "self" : "mid")}, %x, {by}\n  %old{by} = load i64, %at{by} + 0\n  %new{by} = add.wrap %old{by}, %t\n  store %new{by}, %at{by} + 0\n" : "";
                            text.Append($"fn @{name}(%self: ptr, %go: i64) -> (i64) effect sim {{\n %from = const {type} {from}\n %step = const {type} {step}\n %zero = const i64 0\n %k = const i64 31\n %mid = offset %self + 512\n"
                                + $" %last, %sum = loop {(index ? "%i " : "")}bound {bound} carry(%x: {type} = %from, %s: i64 = %zero) -> ({type}, i64) {{\n"
                                + $"  %w = {(type == "i64" ? "add.wrap %x, %zero" : type == "u64" ? "wrap i64, %x" : "convert i64, %x")}\n  %m = mul.wrap %s, %k\n  %t = add.wrap %m, %w\n"
                                + (small ? Reach(3) : Reach(8) + Reach(24))
                                + (index ? "  %j = convert i64, %i\n  %u = xor %t, %j\n" : "  %u = add.wrap %t, %zero\n")
                                + $"  %n = {mode} %x, %step\n"
                                + (leaves ? "  %goes = lt %u, %go\n" : "") + $"  next %n, %u{(leaves ? " while %goes" : "")}\n }}\n"
                                + $" %l = {(type == "i64" ? "add.wrap %last, %zero" : type == "u64" ? "wrap i64, %last" : "convert i64, %last")}\n %r = xor %sum, %l\n return %r\n}}\n");
                        }
                    }
                }
            }
            var module = Read(text.ToString());
            using var native = Native.Load(module, [.. Enumerable.Range(0, cases.Count).Select(i => $"f{i}")]);
            var memory = new byte[1024];
            new Random(1).NextBytes(memory);
            for (var i = 0; i < cases.Count; i++) {
                foreach (var go in new[] { long.MaxValue, 0, 1000 }) {
                    Alike(module, native, $"f{i}", memory, $"{cases[i]}, while below {go}", go);
                    tried++;
                }
            }
        }
        Console.WriteLine($"x86/loops-at-the-types-ends: {tried} runs");
    }

    /// <summary>
    /// The greatest bound a loop may have, and the one below, which is taken two turns at once: a count of 2^32 - 1 turns is not 2^32 - 1 of
    /// something narrower, nor one more.
    /// </summary>
    [Law("x86/loops-of-the-greatest-bound", Slow = true)]
    public static void GreatestBound() {
        foreach (var bound in new[] { uint.MaxValue, uint.MaxValue - 1 }) {
            var module = Read($"module most\nfn @index() -> (u64) effect sim {{\n %z = const u64 0\n %s = loop %i bound {bound} carry(%x: u64 = %z) -> (u64) {{\n  %w = convert u64, %i\n  %n = add.wrap %x, %w\n  next %n\n }}\n return %s\n}}\n"
                + $"fn @turns() -> (u64) effect sim {{\n %z = const u64 0\n %three = const u64 3\n %s = loop bound {bound} carry(%x: u64 = %z) -> (u64) {{\n  %n = add.wrap %x, %three\n  next %n\n }}\n return %s\n}}\n");
            using var native = Native.Load(module, ["index", "turns"]);
            Assert.Equal((ulong)bound * (bound - 1UL) / 2, (ulong)native.Call("index"), $"the sum of the indexes of {bound} turns");
            Assert.Equal(3UL * bound, (ulong)native.Call("turns"), $"3 for each of {bound} turns");
        }
    }

    /// <summary>
    /// Node code reaches memory in the order it is written, whatever is folded into what, since another thread may see it (spec/pir.md §3.4): random
    /// straight code, whose reads and writes each have a place of their own, against the operations it becomes.
    /// </summary>
    [Law("x86/memory-in-order")]
    public static void MemoryInOrder() {
        var folded = 0;
        for (var p = 0; p < 2000; p++) {
            var rng = new Random(900_000 + p);
            var (text, wanted, values) = (new StringBuilder("module order\nfn @main(%self: ptr, %v0: u64, %v1: u64) -> (u64) effect node {\n"), new List<(int Place, bool Writes)>(), new List<string> { "v0", "v1" });
            string Some() => "%" + values[^(1 + rng.Next(Math.Min(4, values.Count)))];
            var unread = new List<string>();
            for (var n = 2; n < 22; n++) {
                var place = 8 * n;
                switch (rng.Next(6)) {
                    case 0 or 1:
                        text.Append($" %v{n} = load u64, %self + {place}\n");
                        wanted.Add((place, false));
                        break;
                    case 2:
                        text.Append($" store {Some()}, %self + {place}\n");
                        wanted.Add((place, true));
                        continue;
                    case 3:
                        // Read, changed and put back where it was: one instruction may do it.
                        text.Append($" %o{n} = load u64, %self + {place}\n %c{n} = {(rng.Next(2) == 0 ? "add.wrap" : "xor")} %o{n}, {Some()}\n store %c{n}, %self + {place}\n");
                        wanted.AddRange([(place, false), (place, true)]);
                        continue;
                    case 4 when rng.Next(2) == 0:
                        text.Append($" %v{n} = atomic.add u64, %self + {place}, {Some()}\n");
                        wanted.AddRange([(place, false), (place, true)]);
                        break;
                    default: {
                        // Two reads side by side, or the last two values: the operation may take one from memory.
                        text.Append($" %v{n} = {new[] { "add.wrap", "xor", "mul.wrap", "sub.wrap", "or" }[rng.Next(5)]} {Some()}, {Some()}\n");
                        break;
                    }
                }
                values.Add($"v{n}");
                unread.Add($"v{n}");
            }
            // Every value is read in the end, so that no read is left out.
            text.Append(" %s0 = const u64 0\n");
            for (var k = 0; k < unread.Count; k++) {
                text.Append($" %s{k + 1} = add.wrap %s{k}, %{unread[k]}\n");
            }
            var module = Read(text.Append($" return %s{unread.Count}\n}}\n").ToString());
            var got = new List<(int, bool)>();
            foreach (var o in Selector.Select(module, module.Functions[0], true, Native.Platform).Operations) {
                foreach (var u in o.Uses.Where(u => u.IsMemory)) {
                    if (o.Code != Code.Store) {
                        got.Add((u.Past, false));
                    }
                    if (o.Code is Code.Store or Code.Update or Code.Atomic) {
                        got.Add((u.Past, true));
                    }
                    folded += o.Code is Code.Load or Code.Store or Code.Atomic ? 0 : 1;
                }
            }
            Assert.Equal(string.Join(", ", wanted), string.Join(", ", got), $"program {p}: the places it reaches, and whether it writes there, as written and as code\n{text}");
        }
        Assert.True(folded > 2000, $"{folded} reads went into what takes them");
    }
}
