using System.Runtime.InteropServices;
using Puck.Compiler.X64;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;
using Puck.SpirV;

namespace Puck.Laws;

/// <summary>Laws for what planted bugs showed nothing else to see (Planting.cs), each about one small thing.</summary>
public static class PlantedLaws {
    /// <summary>A function beside <c>main</c> is refused though nothing calls it (spec/frame.md §2, call-free): a target takes one function, not one it happens to run.</summary>
    [Law("spirv/second-function")]
    public static void SecondFunction() {
        var words = MemoryMarshal.Cast<byte, uint>(SpirVLaws.Shader("shape", "draw_fragment")).ToArray();
        var main = Array.FindIndex(words, w => w == ((5u << 16) | Ops.Function));
        var (function, label) = (words[3], words[3] + 1);
        words[3] += 2;
        uint[] more = [(5u << 16) | Ops.Function, words[main + 1], function, 0, words[main + 4], (2u << 16) | Ops.Label, label, (1u << 16) | Ops.Return, (1u << 16) | Ops.FunctionEnd];
        var blob = MemoryMarshal.AsBytes<uint>([.. words, .. more]).ToArray();
        SpirVLaws.Validate(blob);
        var refusal = Assert.Refuses("FRM01", () => GpuRules.Check(blob), "a module of two functions");
        Assert.True(refusal.Text.Contains("call-free", StringComparison.Ordinal), refusal.Text);
    }

    /// <summary>A shift by 31 stands and one by 32, the first that is poison (SPIR-V, OpShiftLeftLogical), is refused by its constant (spec/frame.md §2, proved-shift).</summary>
    [Law("spirv/shift-by-the-width")]
    public static void ShiftByTheWidth() {
        var module = Parser.Parse("module shift\nfn @pixel(%x: u32 @location(0)) -> (u32 @location(0)) effect gpu stage fragment {\n  %n = const u32 31\n  %r = shl %x, %n\n  return %r\n}\n");
        var words = MemoryMarshal.Cast<byte, uint>(Backend.Compile(module, "pixel")).ToArray();
        GpuRules.Check(MemoryMarshal.AsBytes<uint>(words));
        var at = Array.FindIndex(words, w => w == ((4u << 16) | Ops.Constant)) + 3;
        Assert.Equal(31u, words[at], "the shift's constant, which is the module's only one");
        words[at] = 32;
        var refusal = Assert.Refuses("FRM01", () => GpuRules.Check(MemoryMarshal.AsBytes<uint>(words)), "a shift by 32");
        Assert.True(refusal.Text.Contains("proved-shift", StringComparison.Ordinal), refusal.Text);
    }

    /// <summary>
    /// Every built-in an entry may be bound to, by the number the SPIR-V specification gives it (§3.21, BuiltIn), on a variable of the right
    /// storage class. What a compute entry is given shows in no result yet, so nothing that runs would tell two of them apart.
    /// </summary>
    [Law("spirv/built-ins")]
    public static void BuiltIns() {
        const string Compute = "module b\nfn @e(%x: u32x3 @NAME) -> () effect gpu stage compute local(2, 3, 5) {\n  return\n}\n";
        const string Vertex = "module b\nfn @e(%x: i32 @NAME) -> (float32x4 @position) effect gpu stage vertex {\n  %r = const float32x4 (0, 0, 0, 1)\n  return %r\n}\n";
        const string Fragment = "module b\nfn @e(%x: float32x4 @NAME) -> (float32x4 @location(0)) effect gpu stage fragment {\n  return %x\n}\n";
        foreach (var (name, number, text, model, also) in new (string, uint, string, uint, uint[])[] {
            ("global_id", 28, Compute, 5, []), ("local_id", 27, Compute, 5, []), ("group_id", 26, Compute, 5, []), ("vertex_index", 42, Vertex, 0, [0]), ("instance_index", 43, Vertex, 0, [0]), ("frag_coord", 15, Fragment, 4, []),
        }) {
            var blob = Backend.Compile(Parser.Parse(text.Replace("NAME", name, StringComparison.Ordinal)), "e");
            SpirVLaws.Validate(blob);
            var all = Instructions(blob).ToList();
            var decorated = all.Where(i => i.Op == 71 && i.W[1] == 11).Select(i => i.W[2]).Order();
            Assert.Equal(string.Join(' ', also.Append(number).Order()), string.Join(' ', decorated), $"the BuiltIn numbers of an entry bound to @{name}");
            Assert.Equal(model, all.Single(i => i.Op == 15).W[0], $"the execution model of @{name}'s entry");
            if (model == 5) {
                Assert.Equal("17 2 3 5", string.Join(' ', all.Single(i => i.Op == 16).W[1..]), "LocalSize and the three numbers local(...) gives");
            }
        }
    }

    /// <summary>The last element of a table and of an array in memory is read and written, and the place after it, or one before the first, is refused (R005).</summary>
    [Law("front/last-element")]
    public static void LastElement() {
        foreach (var (what, read) in new[] {
            ("a table", "fn f(i: u32, j: i32, p: ptr) -> u32 { return small[INDEX] }"),
            ("another module's table", "fn f(i: u32, j: i32, p: ptr) -> u32 { return Kit.small[INDEX] }"),
            ("an array read in memory", "fn f(i: u32, j: i32, p: ptr) -> u32 { return Room(p).seats[INDEX] }"),
            ("an array written in memory", "fn f(i: u32, j: i32, p: ptr) -> u32 {\n  Room(p).seats[INDEX] = 1\n  return 0\n}"),
            ("an array's struct passed on", "fn g(one: &One) { one.n = 1 }\nfn f(i: u32, j: i32, p: ptr) -> u32 {\n  g(&Room(p).ones[INDEX])\n  return 0\n}"),
        }) {
            foreach (var (index, fits) in new[] { ("min(i, 2)", true), ("min(i, 3)", false), ("clamp(j, 0, 2)", true), ("clamp(j, 0, 3)", false), ("clamp(j, -1, 2)", false), ("2", true), ("3", false) }) {
                var c = FrontLaws.Compile($"module Kit\nexport const small: [u32; 3] = (1, 2, 3)\n\nmodule M\nimport Kit\nconst small: [u32; 3] = (1, 2, 3)\nstruct One {{ n: u32 }}\nstruct Room {{ seats: [u32; 3] ones: [One; 3] }}\n{read.Replace("INDEX", index, StringComparison.Ordinal)}\n");
                Assert.Equal(fits ? "" : "R005", string.Join(' ', c.Diagnostics.Select(d => d.Code)), $"{what} of three at [{index}]");
            }
        }
    }

    static void Codes(string code, string text, string what) =>
        Assert.Equal(code, string.Join(' ', FrontLaws.Compile($"module M\nenum Two: u8 {{ a = 0 b = 1 }}\n{text}\n").Diagnostics.Select(d => d.Code)), what);

    /// <summary>clamp's bounds may meet and may not cross, and they cross where some value of the one is past some value of the other (R006).</summary>
    [Law("front/clamp-may-cross")]
    public static void MayCross() {
        foreach (var (low, high, fits) in new[] {
            ("2", "2", true), ("3", "2", false), ("min(i, 2)", "2", true), ("min(i, 3)", "2", false), ("2", "max(i, 2)", true), ("2", "max(i, 1)", false), ("min(i, 2)", "max(i, 2)", true), ("min(i, 3)", "max(i, 2)", false),
        }) {
            Codes(fits ? "" : "R006", $"fn f(x: u32, i: u32) -> u32 {{ return clamp(x, {low}, {high}) }}", $"clamp(x, {low}, {high})");
        }
        foreach (var (low, high, fits) in new[] { ("0.5", "0.5", true), ("min(y, 0.5)", "0.5", true), ("min(y, 1)", "0.5", false), ("-1", "max(y, -1)", true), ("-1", "max(y, -2)", false) }) {
            Codes(fits ? "" : "R006", $"fn f(x: fixed64, y: fixed64) -> fixed64 {{ return clamp(x, {low}, {high}) }}", $"clamp(x, {low}, {high}) of fixed64");
        }
    }

    /// <summary>A var that begins without a value is read only where every way there gives it one (A001): each arm of an if and of a match, and never a loop, which may not run.</summary>
    [Law("front/value-on-every-path")]
    public static void EveryPath() {
        foreach (var (code, gives) in new[] {
            ("", "n = 1"), ("A001", "if c { n = 1 }"), ("A001", "if c { let m = 1 } else { n = 1 }"), ("", "if c { n = 1 } else { n = 2 }"), ("", "if c { n = 1 } else { return 0 }"), ("A001", "if c { if c { n = 1 } } else { n = 2 }"),
            ("A001", "for i in 0..3 { n = i }"), ("A001", "while c bound 3 { n = 1 }"),
            ("A001", "match e { a { n = 1 } b { n = 2 } }"), ("", "match e { a { n = 1 } b { n = 2 } else { n = 3 } }"), ("A001", "match e { a { n = 1 } b { } else { n = 3 } }"), ("", "match e { a { n = 1 } b { return 0 } else { n = 3 } }"),
        }) {
            Codes(code, $"fn f(c: bool, e: Two) -> u32 {{\n  var n: u32\n  {gives}\n  return n\n}}", gives);
        }
    }

    /// <summary>What the operators of a set give is the same number worked out by the compiler and by the code, with the top bit of a signed type among the bits.</summary>
    [Law("front/sets-as-constants")]
    public static void SetConstants() {
        foreach (var whole in new[] { "i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64" }) {
            var width = int.Parse(whole[1..], System.Globalization.CultureInfo.InvariantCulture);
            var top = whole[0] == 'i' ? -(System.Numerics.BigInteger.One << (width - 1)) : System.Numerics.BigInteger.One << (width - 1);
            foreach (var expression in new[] { "~A", "~C", "~N", "A | C", "~A & C", "~A ^ C", "~(A | C)", "~B" }) {
                string With(string a, string b, string top, string n) => string.Concat(expression.Select(x => x switch { 'A' => a, 'B' => b, 'C' => top, 'N' => n, _ => $"{x}" }));
                var c = FrontLaws.Compile($"module M\nset Bits: {whole} {{ none = 0 one = 1 two = 2 top = {top} }}\n" +
                    $"fn known() -> {whole} {{ return {whole}({With("Bits.one", "Bits.two", "Bits.top", "Bits.none")}) }}\nfn run(a: Bits, b: Bits, c: Bits, n: Bits) -> {whole} {{ return {whole}({With("a", "b", "c", "n")}) }}\n");
                Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
                var pir = new Interpreter(c.Modules["M"].Pir!, []);
                System.Numerics.BigInteger mask = (System.Numerics.BigInteger.One << width) - 1, high = System.Numerics.BigInteger.One << (width - 1);
                System.Numerics.BigInteger one = 1, two = 2, bits = expression switch { "~A" => ~one, "~C" => ~high, "~N" => mask, "A | C" => one | high, "~A & C" => ~one & high, "~A ^ C" => ~one ^ high, "~(A | C)" => ~(one | high), _ => ~two } & mask;
                var want = whole[0] == 'i' && bits >= high ? bits - mask - 1 : bits;
                Assert.Equal((want, want), (pir.Call("known", [])[0][0], pir.Call("run", [1], [2], [top], [0])[0][0]), $"{expression} over {whole}, as constants and as values");
            }
        }
    }

    /// <summary>Each table begins at a multiple of 16, whatever the size of the one before it: our own code reads at any address, and foreign code given one may not.</summary>
    [Law("x86/tables-aligned")]
    public static void TablesAligned() {
        var module = Parser.Parse("""
            module t
            table @a u8 [1]
            table @b u64 [2, 3, 4]
            table @c u16 [5]
            table @d u128 [6]
            table @e u32 [7, 8, 9, 10, 11]
            table @f u64 [12]

            fn @at(%i: u32) -> (ptr, ptr, ptr, ptr, ptr, ptr) effect node {
              %a = address @a
              %b = address @b
              %c = address @c
              %d = address @d
              %e = address @e
              %f = address @f
              return %a, %b, %c, %d, %e, %f
            }
            """);
        Verifier.Verify(module);
        var offsets = Linker.Compile(module, ["at"], false).TableOffsets;
        Assert.Equal("a b c d e f", string.Join(' ', offsets.Keys.Order(StringComparer.Ordinal)), "the tables it places");
        Assert.Equal("", string.Join(", ", offsets.Where(t => t.Value % 16 != 0).Select(t => $"{t.Key} at {t.Value}")), "tables that do not begin at a multiple of 16");
    }

    /// <summary>
    /// The stack a function is said to take covers the deepest thing under it, by whichever of its calls that is (spec/image.md): a thread's
    /// stack is checked against that number. Each function here gives the lowest address anything under it was given a buffer at.
    /// </summary>
    [Law("x86/stack-of-calls")]
    public static void StackOfCalls() {
        static string Leaf(string name, int size) => $"fn @{name}() -> (u64) effect node {{\n  %p = stack {size}\n  %a = convert u64, %p\n  return %a\n}}\n";
        static string Calls(string name, params string[] callees) => $"fn @{name}() -> (u64) effect node {{\n  %p = stack 32\n  %a0 = convert u64, %p\n" +
            string.Concat(callees.Select((c, i) => $"  %c{i} = call @{c}() -> (u64)\n  %a{i + 1} = min %a{i}, %c{i}\n")) + $"  return %a{callees.Length}\n}}\n";
        static string Reach(string name) => $"fn @reach_{name}() -> (u64) effect node {{\n  %p = stack 16\n  %top = convert u64, %p\n  %low = call @{name}() -> (u64)\n  %d = sub.wrap %top, %low\n  return %d\n}}\n";
        string[] names = ["small", "large", "first", "last", "between", "under", "shallow"];
        var module = Parser.Parse("module s\n" + Leaf("small", 16) + Leaf("large", 12000) + Calls("first", "large", "small") + Calls("last", "small", "large") + Calls("between", "small", "large", "small")
            + Calls("under", "small", "last") + Calls("shallow", "small", "small") + string.Concat(names.Select(Reach)));
        Verifier.Verify(module);
        using var native = Native.Load(module, [.. names.Select(n => "reach_" + n)]);
        foreach (var f in names) {
            var (reaches, says) = (native.Call("reach_" + f), (long)native.Code.Function("reach_" + f).Stack);
            Assert.True(reaches > (f is "small" or "shallow" ? 0 : 12000) && reaches <= says && says < reaches + 256, $"under @{f} the code reaches {reaches} bytes down, and its cost says {says}");
        }
    }

    /// <summary>
    /// A program that takes functions of one name from two libraries calls each through a slot of its own, and one function under two names
    /// through one. Windows knows a library by its name in any case, and Linux a symbol by its version.
    /// </summary>
    [Law("products/one-symbol-two-libraries")]
    public static void TwoLibraries() {
        static string Calls(ExecutablePlatform platform, string convention, params string[] externs) {
            var module = Parser.Parse($"module m\n\n{string.Concat(externs.Select((e, i) => $"extern @f{i} {convention} {e} effect node\n"))}" +
                (platform == ExecutablePlatform.Windows ? "extern @ExitProcess win64 \"kernel32.dll\" \"ExitProcess\" (u32) -> () effect node\n" : "extern @exit sysv \"libc.so.6\" \"exit\" version \"GLIBC_2.2.5\" (i32) -> () effect node\n") +
                $"\nfn @entry(%start: ptr) -> (i32) effect node {{\n{string.Concat(externs.Select((_, i) => $"  call @f{i}() -> ()\n"))}  %r = const i32 0\n  return %r\n}}\n");
            Verifier.Verify(module);
            var code = Linker.Compile(module, [Thunks.ProcessStart], true, platform: platform == ExecutablePlatform.Windows ? Convention.Win64 : Convention.SysV);
            var image = Linker.Executable(code, platform);
            // What each call in the entry's own text goes through, in their order.
            var entry = code.Function("entry");
            return string.Join(", ", image.Fixups.Where(x => x.Target == FixupTarget.Import && x.At >= entry.Offset && x.At < entry.Offset + entry.Size).OrderBy(x => x.At)
                .Select(x => image.Imports[(int)x.TargetOffset / 8]).Select(i => $"{i.Library}:{i.Symbol}{(i.Version is null ? "" : "@" + i.Version)}"));
        }
        static string Of(string library, string symbol, string version = "") => $"\"{library}\" \"{symbol}\"{(version.Length > 0 ? $" version \"{version}\"" : "")} () -> ()";
        Assert.Equal("one.dll:take, two.dll:take, one.dll:take, two.dll:give",
            Calls(ExecutablePlatform.Windows, "win64", Of("one.dll", "take"), Of("two.dll", "take"), Of("ONE.dll", "take"), Of("two.dll", "give")), "what four calls on Windows reach");
        Assert.Equal("libone.so:take@V1, libtwo.so:take@V1, libone.so:take@V2, libone.so:take@V1",
            Calls(ExecutablePlatform.Linux, "sysv", Of("libone.so", "take", "V1"), Of("libtwo.so", "take", "V1"), Of("libone.so", "take", "V2"), Of("libone.so", "take", "V1")), "what four calls on Linux reach");
    }

    static IEnumerable<(int Op, uint[] W)> Instructions(byte[] blob) {
        var w = MemoryMarshal.Cast<byte, uint>(blob).ToArray();
        for (var at = 5; at < w.Length; at += (int)(w[at] >> 16)) {
            yield return ((int)(w[at] & 0xFFFF), w[(at + 1)..(at + (int)(w[at] >> 16))]);
        }
    }
}
