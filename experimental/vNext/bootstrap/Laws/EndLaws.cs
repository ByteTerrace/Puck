using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// The two targets that every module is made for (<c>spec/abi.md</c> §1): their code gives the same results, and the launcher takes the image
/// that its processor can run.
/// </summary>
public static unsafe class EndLaws {
    /// <summary>What a law says beside its results where this processor cannot run the code for ISA 2.</summary>
    internal static string Unrun => Tier.UpperRuns ? "" : "; this processor cannot run the code for ISA 2, so that was not run";

    // Deposits and extracts as authors write them: alone, under masks that are known and not, in loops, and with more values alive than there are registers.
    const string Forms = """
        module Forms
        import Bits
        import Boards
        import Morton

        const lanes: [u64; 4] = [0x8000000000000001, 0x5555555555555555, 0xFFFF0000FFFF0000, 0]

        export fn deposit64(a: u64, b: u64) -> u64 { return deposit(a, b) }
        export fn extract64(a: u64, b: u64) -> u64 { return extract(a, b) }
        export fn deposit32(a: u64, b: u64) -> u64 { return deposit(wrap(u32(a)), wrap(u32(b))) }
        export fn extract32(a: u64, b: u64) -> u64 { return extract(wrap(u32(a)), wrap(u32(b))) }
        export fn known(a: u64, b: u64) -> u64 {
          return extract(a, 0x8040201008040201) ^ deposit(b, 0x8040201008040201) ^ extract(b, 0xF000000000000001) ^ deposit(a, 0xF0F0F0F0F0F0F0F0)
        }
        export fn spread(a: u64, b: u64) -> u64 { return Bits.spread2(x = wrap(u32(a))) | (Bits.spread2(x = wrap(u32(b))) << 1) }
        export fn key(a: u64, b: u64) -> u64 {
          return Morton.encode2(cell = (wrap(i32(wrap(u32(a)))), wrap(i32(wrap(u32(b))))))
        }
        export fn rook(a: u64, b: u64) -> u64 { return Boards.rook_attacks(square = wrap(u32(a)) % 64, occupied = b) }
        export fn shifted(a: u64, b: u64) -> u64 {
          let (c, d) = (wrap(i64(a)), wrap(i64(b)))
          let signed = ((c >> 40) >> 20) ^ ((d >> 40) >> 30)
          return ((a >> 40) >> 20) ^ (((b >> 40) >> 23) << 8) ^ (((a >> 40) >> 24) << 16) ^ wrap(u64(signed))
        }
        export fn masked(a: u64, b: u64) -> u64 {
          let five = extract(a, 0xF000000000000001)
          let placed = deposit(b, 0x71)
          return (five & 31) ^ ((five & 15) << 8) ^ ((placed & 0x7F) << 16) ^ ((placed & 0x70) << 24) ^ (((a >> 58) & 63) << 32) ^ (((b >> 57) & 63) << 40)
        }
        export fn looped(a: u64, b: u64) -> u64 {
          var (x, y) = (a, b)
          for i in 0..24 {
            x = wrap(x * 0x9E3779B97F4A7C15) ^ extract(y, x)
            y = rotl(y, 17) ^ deposit(x, lanes[i % 4]) ^ deposit(y, x)
          }
          return x ^ y
        }
        export fn crowded(a: u64, b: u64) -> u64 {
          let c = a ^ (b >> 7)
          let d = wrap(a + b)
          let e = wrap(a * 5)
          let f = wrap(b * 9)
          let g = rotl(a, 13)
          let h = rotl(b, 29)
          let i = ~a
          let j = ~b
          let k = extract(c, d)
          let l = deposit(e, f)
          let m = extract(g, h)
          let n = deposit(i, j)
          let o = extract(l, k)
          return wrap(a + b * 3 + c * 5 + d * 7 + e * 11 + f * 13 + g * 17 + h * 19 + i * 23 + j * 29) ^ k ^ rotl(l, 3) ^ rotl(m, 5) ^ rotl(n, 7) ^ rotl(o, 11)
        }

        """;

    static readonly ulong[] Edges = [0, 1, 1UL << 63, ulong.MaxValue, 0x5555555555555555, 0xAAAAAAAAAAAAAAAA, 0x8000000080000000, 0x7FFFFFFF7FFFFFFF, 0xFFFFFFFF00000000, 0x8040201008040201];

    public static void Code() {
        Alone();
        Check(1, 200);
        Assert.True(!Tier.UpperRuns || Wrong(1, 0, Shortened) is not null, "planted: code for ISA 2 that loses the top bit of each mask must differ on some input");
        Plants.Now = Plants.Unasked;
        string? forgot;
        try {
            var made = Compiled().Modules;
            forgot = Apart(made["Forms"], made);
        } finally {
            Plants.Now = null;
        }
        Assert.True(forgot is not null, "planted: a pass that does not note its question must leave ISA 2 with other code than a build for it alone");
    }

    public static void Sample(int seed) => Check(seed, 2_000);

    static Compiled Compiled() {
        var made = new Session().Compile([.. MappedModules.Sources("src/std"), new Source("forms.puck", Forms)], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(3)));
        return made;
    }

    static void Check(int seed, int drawn) {
        if (Wrong(seed, drawn, m => m) is { } wrong) throw new LawFailure(wrong);
        Console.WriteLine($"x86/ends: 12 functions on {Edges.Length * Edges.Length + drawn} inputs agree with the interpreter at both targets{Unrun}");
    }

    /// <summary>Makes every mask of a deposit or extract lose its top bit.</summary>
    static Module Shortened(Module m) {
        var made = 0;
        Region Over(Region r) => r with {
            Body = r.Body.SelectMany(i => {
                if (i is not Deposit d) return [Rewrite.Map(i, v => v, v => v, Over)];
                var (kept, mask) = (new Value($"kept{++made}", d.Mask.Type), new Value($"mask{made}", d.Mask.Type));
                return new Instr[] { new Const(kept, new Seq<UInt128>([d.Mask.Type.Kind == Kind.U64 ? ulong.MaxValue >> 1 : uint.MaxValue >> 1])), new Binary(mask, Arith.And, Mode.Proved, d.Mask, kept), d with { Mask = mask } };
            }).ToArray(),
        };
        return m with { Functions = m.Functions.Select(f => f with { Body = Over(f.Body) }).ToArray() };
    }

    /// <summary>Runs each function of <see cref="Forms"/> at both targets and in the interpreter, and returns the first difference.</summary>
    static string? Wrong(int seed, int drawn, Func<Module, Module> upper) {
        var made = Compiled();
        var forms = made.Modules["Forms"];
        string[] names = [.. forms.Interface.Exports.Select(e => e.Name)];
        var linked = Bodies.Linked(forms.Pir!, names, n => made.Modules.GetValueOrDefault(n)?.Pir);
        var whole = Inliner.Run(WorkedOut.In(linked), names);
        var judge = new Interpreter(linked, new byte[8]);
        using var low = Native.Load(whole, names);
        using var high = Tier.UpperRuns ? Native.Load(upper(whole), names, tier: Tier.Upper) : null;
        var random = new Random(seed);
        var inputs = Edges.SelectMany(a => Edges.Select(b => (a, b))).Concat(Enumerable.Range(0, drawn).Select(_ => ((ulong)random.NextInt64() * 2 + (ulong)random.Next(2), (ulong)random.NextInt64() & (ulong)random.NextInt64() | (ulong)random.Next(2) << 63))).ToList();
        foreach (var name in names) {
            foreach (var (a, b) in inputs) {
                var right = (ulong)judge.Call(name, [[a], [b]])[0][0];
                foreach (var (code, isa) in new[] { (low, Isa.Low), (high, Isa.Upper) }) {
                    if (code is not null && (ulong)code.Call(name, (long)a, (long)b) is var got && got != right) return $"{name}({a:X}, {b:X}) is {right:X}, and the code for ISA {isa} gives {got:X}";
                }
            }
        }
        return null;
    }

    /// <summary>Checks that the pair made for each module of std, the node and the worlds holds what a build for either target alone makes.</summary>
    static void Alone() {
        // One session after another world keeps the modules of std that they share.
        var session = new Session();
        var worlds = Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).SelectMany(d => session.Compile(MappedModules.Sources(Path.Combine("worlds", Path.GetFileName(d))), false).Modules.Values).ToList();
        var modules = MappedModules.Node.Value.Modules.Values.Concat(worlds).Append(Compiled().Modules["Forms"]).DistinctBy(m => m.Image).ToList();
        // The build cache keeps PIR as text, so what the text loses is lost in the next process.
        var lost = modules.FirstOrDefault(m => Printer.Print(m.Pir!) is var text && Printer.Print(Pir.Parser.Parse(text)) != text);
        Assert.True(lost is null, $"the PIR of `{lost?.Name}` reads back from its text as another one");
        var named = modules.GroupBy(m => m.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var wrong = modules.AsParallel().Select(m => Apart(m, named)).OfType<string>().ToList();
        Assert.True(wrong.Count == 0, string.Join('\n', wrong.Take(5)));
        var two = modules.Where(m => m.UpperImage != m.Image).Select(m => m.Name).Order(StringComparer.Ordinal).ToList();
        Assert.True(two.Contains("Drift") && two.Contains("Forms") && !two.Contains("Vectors"), $"modules with an image of their own for ISA 2: {string.Join(", ", two)}");
        Console.WriteLine($"x86/ends: {modules.Count} modules hold what a build for each target alone makes; {string.Join(", ", two)} have two images");
    }

    static string? Apart(ModuleProduct m, IReadOnlyDictionary<string, ModuleProduct> all) {
        // What takes behaviour has no code of its own, and a version of it is made where the bodies are linked.
        string[] roots = [.. m.Pir!.Functions.Where(f => f.Stage == Stage.None && f.Effect != Effect.Gpu && !f.IsOpen && m.Roots.Contains(f.Name)).Select(f => f.Name)];
        if (roots.Length == 0) return null;
        var pir = Bodies.Linked(m.Pir, roots, n => all.GetValueOrDefault(n) is { Travels: true } p ? p.Pir : null);
        var both = Linker.Both(pir, roots, new Stages());
        foreach (var (tier, code) in new[] { (Tier.Low, both.Low), (Tier.Upper, both.Upper) }) {
            var alone = Linker.Compile(pir, roots, false, tier: tier);
            if (!code.Text.AsSpan().SequenceEqual(alone.Text) || !code.Tables.AsSpan().SequenceEqual(alone.Tables)) {
                return $"{m.Name}: the code for ISA {tier.Isa} is not what a build for it alone makes";
            }
        }
        return null;
    }

    // ---- the launcher's choice

    /// <summary>Checks the instruction set that the launcher takes for each processor of <c>spec/vectors/cpuid.txt</c>, and the image that it maps for one.</summary>
    public static void Choice() {
        var rows = File.ReadAllLines(Path.Combine(Paths.Vectors, "cpuid.txt")).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split(' ', 5))
            .Select(w => (Ebx: Hex(w[0]), Ecx: Hex(w[1]), Saved: Hex(w[2]), Isa: uint.Parse(w[3], CultureInfo.InvariantCulture), Of: w[4])).ToList();
        var text = File.ReadAllText(Path.Combine(Paths.Root, "src", "std", "cpu.puck"));
        if (Chosen(text) is { } wrong) throw new LawFailure(wrong);
        // Each plant forgets something that only a processor or system which holds it back can show.
        foreach (var (from, to) in new[] {
            ("(1 << 1) | (1 << 2) | (1 << 5) | (1 << 6) | (1 << 7)", "(1 << 1) | (1 << 2)"), ("(1 << 17) | (1 << 21)", "(1 << 17)"), ("(1 << 1) | (1 << 6) | (1 << 8)", "(1 << 1) | (1 << 8)"),
        }) {
            Assert.True(text.Contains(from, StringComparison.Ordinal), $"`{from}` was not found in src/std/cpu.puck");
            Assert.True(Chosen(text.Replace(from, to, StringComparison.Ordinal)) is not null, $"planted: `{to}` in place of `{from}` must choose wrong for some processor");
        }
        Mapped();
        Console.WriteLine($"stub/ends: {rows.Count} processors, and each without one of the bits; this one runs ISA {(Tier.UpperRuns ? Isa.Upper : Isa.Low)}{Unrun}");

        static ulong Hex(string text) => ulong.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        string? Chosen(string source) {
            var made = new Session().Compile([new Source("cpu.puck", source)], false);
            Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(3)));
            using var cpu = Native.Linked([made.Modules["Cpu"].Pir!], ["isa_level_from_cpuid"])();
            uint Of(ulong ebx, ulong ecx, ulong saved) => (uint)cpu.Puck("isa_level_from_cpuid", (long)ebx, (long)ecx, (long)saved);
            foreach (var r in rows) {
                if (Of(r.Ebx, r.Ecx, r.Saved) is var isa && isa != r.Isa) return $"{r.Of}: ISA {r.Isa} is right, and the launcher takes ISA {isa}";
                if (r.Isa != Isa.Upper) continue;
                // spec/abi.md §1, bit by bit.
                foreach (var bit in new[] { 16, 17, 21, 28, 30, 31 }) if (Of(r.Ebx & ~(1UL << bit), r.Ecx, r.Saved) != Isa.Low) return $"{r.Of} without `ebx` bit {bit} must run ISA 1";
                foreach (var bit in new[] { 1, 6, 8, 10 }) if (Of(r.Ebx, r.Ecx & ~(1UL << bit), r.Saved) != Isa.Low) return $"{r.Of} without `ecx` bit {bit} must run ISA 1";
                foreach (var bit in new[] { 1, 2, 5, 6, 7 }) if (Of(r.Ebx, r.Ecx, r.Saved & ~(1UL << bit)) != Isa.Low) return $"{r.Of} without state {bit} must run ISA 1";
            }
            return null;
        }
    }

    /// <summary>Maps a plan with two images through the launcher's own code, as this processor chooses and held to ISA 1, and looks at the bytes that it mapped.</summary>
    static void Mapped() {
        var c = StubLaws.Compile("module Node\nexport fn run(a: u64, b: u64) -> u64 { return extract(a, b) }\n");
        var m = c.Modules["Node"];
        Assert.True(m.UpperImage != m.Image && m.UpperCode!.Isa == Isa.Upper && m.Code!.Isa == Isa.Low, "an extract under an unknown mask must have an image for each instruction set");
        var os = OperatingSystem.IsWindows() ? PlanOs.Windows : PlanOs.Linux;
        using var store = new StoreDirectory();
        store.Put(c.Products);
        Digest Plan(params IsaImage[] images) => store.Put(StubLaws.NodePlan(new[] { new CodeEntry(images, Seq<CodeSlot>.Empty) }, 0, os).Encode());
        var (low, upper) = (new IsaImage(Isa.Low, m.Image), new IsaImage(Isa.Upper, m.UpperImage));
        foreach (var held in new[] { false, true }) {
            using var stub = new StubCode(store.Path, 1 << 20, 0, low: held);
            var right = held || !Tier.UpperRuns ? Isa.Low : Isa.Upper;
            Assert.Equal(right, stub.Isa, held ? "the instruction set of a launcher held to ISA 1" : "the launcher's answer against .NET's");
            Assert.Equal(right, (uint)(stub.Host("cpu") >> 32), "bits 32 to 39 of `host.cpu`");
            Maps(stub, Plan(low, upper), right == Isa.Upper ? m.UpperCode! : m.Code!, $"the launcher must map the image for ISA {right}");
            Maps(stub, Plan(low), m.Code!, "the launcher must map the only image of an entry");
            // One that says it is for every processor, and is not.
            Assert.Equal(3UL, Map(stub, Plan(new IsaImage(Isa.Low, m.UpperImage)), out _), "status for an image that is listed for ISA 1 and made for ISA 2");
        }

        ulong Map(StubCode stub, Digest plan, out ulong handle) {
            ulong made = 0;
            ulong status;
            fixed (byte* name = plan.Bytes.ToArray()) status = stub.Host("map", (nint)name, (nint)(&made));
            handle = made;
            return status;
        }
        void Maps(StubCode stub, Digest plan, Pkm image, string what) {
            Assert.Equal(0UL, Map(stub, plan, out var handle), "status of the map");
            var bytes = new byte[image.Text.Length];
            Marshal.Copy((nint)stub.Host("export", (long)handle, 1, 0) - (nint)image.Exports[0].Offset, bytes, 0, bytes.Length);
            Assert.True(bytes.AsSpan().SequenceEqual(image.Text), what);
        }
    }
}
