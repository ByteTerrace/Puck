using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;
using Puck.SpirV;
using Block = Puck.SpirV.Block;

namespace Puck.Laws;

/// <summary>
/// The GPU back end (P2, spec/pir.md §6, spec/frame.md §2): the fixtures' stage entries emit, pass spirv-val and the
/// GPU rules, the same input gives the same bytes, every call is inlined; lowering refuses what the subset forbids;
/// every GPU rule refuses a planted violation; the structured graph's checks hold apart from emission.
/// </summary>
public static class SpirVLaws {
    static Module Fixture(string name) => Parser.Parse(File.ReadAllText(Path.Combine(Paths.PirFixtures, name + ".pir")));

    /// <summary>The emitted SPIR-V of a fixture's stage entry.</summary>
    public static byte[] Shader(string module, string entry) => Backend.Compile(Fixture(module), entry);

    /// <summary>spirv-val, or a law that says it did not run (never a pass).</summary>
    public static void Validate(byte[] blob) {
        if (SpirvVal.Tool is null) {
            throw new LawFailure("not run: spirv-val not found (SPIRV-Tools: the Vulkan SDK, or spirv-tools on Arch and SteamOS)");
        }
        SpirvVal.Check(blob);
    }

    static uint[] Words(byte[] blob) => MemoryMarshal.Cast<byte, uint>(blob).ToArray();

    /// <summary>Each instruction of a module: opcode and its operand words.</summary>
    static IEnumerable<(ushort Op, uint[] Operands)> Instructions(byte[] blob) {
        var w = Words(blob);
        for (var at = 5; at < w.Length; at += (int)(w[at] >> 16)) {
            yield return ((ushort)(w[at] & 0xFFFF), w[(at + 1)..(at + (int)(w[at] >> 16))]);
        }
    }

    [LawSource]
    public static IEnumerable<Law> Emitted() {
        foreach (var (module, entry) in new[] { ("shape", "draw_vertex"), ("shape", "draw_fragment"), ("control", "fill"), ("stripes", "stripes") }) {
            yield return new Law($"spirv/{module}-{entry}", () => {
                var blob = Shader(module, entry);
                Assert.Bytes(blob, Shader(module, entry), $"@{entry} compiled twice");
                Assert.True(Instructions(blob).All(i => i.Op != Ops.FunctionCall), $"@{entry}'s SPIR-V has no OpFunctionCall");
                Validate(blob);
            });
        }
    }

    [Law("spirv/inlined")]
    public static void Inlined() {
        var m = Fixture("control");
        Assert.True(m.Functions.Single(f => f.Name == "fill").Body.Body.OfType<Call>().Any(), "control.pir's @fill calls @lerp");
        var blob = Shader("control", "fill");
        Assert.Equal(1, Instructions(blob).Count(i => i.Op == Ops.Function), "functions in @fill's SPIR-V (everything inlined into main)");
        Assert.True(Instructions(blob).Any(i => i.Op == Ops.LoopMerge), "@fill's bounded loop is a structured loop");
    }

    /// <summary>Shokado's regression: an if whose arms are both empty and yield different values needs a φ with two
    /// distinct predecessors, so each arm gets its own block.</summary>
    [Law("spirv/empty-arms")]
    public static void EmptyArms() {
        var m = Parser.Parse("""
            module arms
            fn @arms(%id: vec3<u32> @global_id) -> () effect gpu stage compute local(1, 1, 1) {
              %x = extract %id, 0
              %z = const u32 0
              %c = eq %x, %z
              %one = const u32 1
              %two = const u32 2
              %r = if %c -> (u32) {
                yield %one
              } else {
                yield %two
              }
              return
            }
            """);
        var blob = Backend.Compile(m, "arms");
        var phi = Instructions(blob).Single(i => i.Op == Ops.Phi).Operands;
        Assert.Equal(6, phi.Length, "the φ's words (type, result, two value-label pairs)");
        Assert.True(phi[3] != phi[5] && phi[2] != phi[4], "the φ's two incoming edges name different blocks and values");
        Validate(blob);
    }

    /// <summary>Every lowering of the subset in one entry: push members, division and remainder by constants,
    /// shifts by constants, broadcasts, min, max, clamp, conversions, select, insert, a pure call, and an early-exit
    /// loop with an if inside.</summary>
    [Law("spirv/cover")]
    public static void Cover() {
        var m = Parser.Parse("""
            module cover
            push p size 12 {
              0 k: u32
              4 s: i32
              8 f: f32
            }
            fn @pick(%a: u32, %b: u32) -> (u32) effect pure {
              %m = max %a, %b
              return %m
            }
            fn @k(%id: vec3<u32> @global_id) -> () effect gpu stage compute local(8, 8, 1) push p {
              %x = extract %id, 0
              %y = extract %id, 1
              %k = push p.k : u32
              %s = push p.s : i32
              %f = push p.f : f32
              %two = const u32 2
              %h = div %x, %two
              %r = rem %x, %two
              %three = const i32 3
              %sd = div %s, %three
              %sh = shl %x, %two
              %one = const i32 1
              %sr = shr %s, %one
              %v = vec vec2<u32>, %x, %y
              %v2 = add %v, %two
              %v3 = min %v2, %k
              %lo = const u32 1
              %hi = const u32 100
              %cl = clamp %x, %lo, %hi
              %fx = convert f32, %x
              %fs = convert f32, %s
              %ff = mul %fx, %f
              %neg = neg %ff
              %ab = abs %neg
              %n = narrow u32, %s
              %w = wrap i32, %x
              %ns = narrow i32, %k
              %cmp = lt %ff, %fs
              %sel = select %cmp, %x, %y
              %z = insert %v, 1, %sel
              %e = extract %z, 1
              %pk = call @pick(%e, %k) -> (u32)
              %start = const u32 100
              %four = const u32 4
              %out = loop %i bound 16 carry(%a: u32 = %start) -> (u32) {
                %q = div %a, %four
                %bit = and %i, %lo
                %zero = const u32 0
                %even = eq %bit, %zero
                %t = if %even -> (u32) {
                  %t1 = add.wrap %q, %pk
                  yield %t1
                } else {
                  yield %q
                }
                %more = ge %t, %four
                next %t while %more
              }
              return
            }
            """);
        var blob = Backend.Compile(m, "k");
        Assert.Bytes(blob, Backend.Compile(m, "k"), "@k compiled twice");
        Validate(blob);
    }

    static readonly (string Name, string Code, string Body)[] Refusals = [
        ("divisor", "PIR11", "%d = div %x, %y"),
        ("divisor-minus-one", "PIR11", "%s = wrap i32, %x\n  %m1 = const i32 -1\n  %d = div %s, %m1"),
        ("remainder-divisor", "PIR11", "%d = rem %x, %y"),
        ("signed-remainder", "PIR11", "%s = wrap i32, %x\n  %three = const i32 3\n  %d = rem %s, %three"),
        ("shift", "PIR11", "%d = shl %x, %y"),
        ("shift-32", "PIR11", "%n = const u32 32\n  %d = shr %x, %n"),
        ("saturating", "PIR11", "%d = add.sat %x, %y"),
        ("f16", "PIR11", "%h = const f16 1"),
    ];

    [LawSource]
    public static IEnumerable<Law> Refused() {
        foreach (var (name, code, body) in Refusals) {
            yield return new Law($"spirv/refuse-{name}", () => {
                var text = $"module r\nfn @k(%id: vec3<u32> @global_id) -> () effect gpu stage compute local(1, 1, 1) {{\n  %x = extract %id, 0\n  %y = extract %id, 1\n  {body}\n  return\n}}\n";
                Assert.Refuses(code, () => Backend.Compile(Parser.Parse(text), "k"), $"refuse-{name}");
            });
        }
        yield return new Law("spirv/refuse-not-entry", () => Assert.Refuses("PIR11", () => Backend.Compile(Fixture("control"), "lerp"), "compiling a function that is not a stage entry"));
        yield return new Law("spirv/refuse-push-size", () => {
            var members = string.Join("\n", Enumerable.Range(0, 9).Select(i => $"  {16 * i} m{i}: vec4<f32>"));
            var text = $"module r\npush big size 144 {{\n{members}\n}}\nfn @f() -> (vec4<f32> @location(0)) effect gpu stage fragment push big {{\n  %c = push big.m0 : vec4<f32>\n  return %c\n}}\n";
            Assert.Refuses("FRM03", () => Backend.Compile(Parser.Parse(text), "f"), "a 144-byte push block");
        });
    }

    [Law("spirv/refuse-inlined-signed-rem")]
    public static void InlinedSignedRem() {
        var module = Parser.Parse("""
            module indirect
            fn @reduce(%x: i32) -> (i32) effect pure {
              %three = const i32 3
              %r = rem %x, %three
              return %r
            }
            fn @pixel() -> (i32 @location(0)) effect gpu stage fragment {
              %neg = const i32 -4
              %out = call @reduce(%neg) -> (i32)
              return %out
            }
            """);
        var refusal = Assert.Refuses("PIR11", () => Backend.Compile(module, "pixel"), "signed rem in a pure helper");
        Assert.True(refusal.Text.Contains("@reduce"), $"name the helper: {refusal.Text}");
    }

    [Law("spirv/clamp-crossed-lanes")]
    public static void ClampCrossedLanes() {
        var module = Parser.Parse("""
            module bounds
            fn @pixel() -> (vec2<i32> @location(0)) effect gpu stage fragment {
              %x = const vec2<i32> (1, 2)
              %lo = const vec2<i32> (3, 1)
              %hi = const vec2<i32> (1, 3)
              %out = clamp %x, %lo, %hi
              return %out
            }
            """);
        var blob = Backend.Compile(module, "pixel");
        Validate(blob);
        var ops = Instructions(blob).Where(i => i.Op == Ops.ExtInst).Select(i => i.Operands[3]).ToArray();
        Assert.True(ops.SequenceEqual([Glsl450.SMax, Glsl450.SMin]),
            $"clamp with lo > hi must compute min(max(x, lo), hi) in every lane, got GLSL.std.450 {string.Join(", ", ops)}");
    }

    /// <summary>A compute module built by hand around one planted instruction, valid SPIR-V otherwise.</summary>
    sealed record Plant(string Rule, bool SpirvValRefusesToo, Action<Assembler, uint, uint, uint> Body, bool ListInput = true, string Name = "main", bool Kill = false, uint Version = 0x00010600, bool Nested = false);

    static byte[] Build(Plant p) {
        var a = new Assembler();
        a.Capability(1);
        a.MemoryModel(0, 1);
        var u32 = a.TypeInt(32, false);
        var v3 = a.TypeVector(u32, 3);
        var gid = a.Variable(a.TypePointer(1, v3), 1);
        a.Decorate(gid, 11, 28);
        var main = a.Id();
        a.EntryPoint(5, main, p.Name, p.ListInput ? [gid] : []);
        a.ExecutionMode(main, 17, 1, 1, 1);
        var voidType = a.TypeVoid();
        a.Code(Ops.Function, voidType, main, 0, a.TypeFunction(voidType));
        var label = a.Id();
        a.Code(Ops.Label, label);
        var helper = a.Id();
        var local = a.Id();
        var array = a.TypeArray(u32, a.Constant(u32, 4));
        var arrayPtr = a.TypePointer(7, p.Nested ? a.TypeStruct(array) : array);
        a.Code(Ops.Variable, arrayPtr, local, 7);
        var g = a.Result(Ops.Load, v3, gid);
        var x = a.Result(Ops.CompositeExtract, u32, g, 0);
        p.Body(a, u32, x, p.Rule == "call-free" ? helper : local);
        a.Code(p.Kill ? Ops.Kill : Ops.Return);
        a.Code(Ops.FunctionEnd);
        if (p.Rule == "call-free") {
            a.Code(Ops.Function, u32, helper, 0, a.TypeFunction(u32));
            a.Code(Ops.Label, a.Id());
            a.Code(Ops.ReturnValue, a.Constant(u32, 7));
            a.Code(Ops.FunctionEnd);
        }
        var w = a.Words();
        w[1] = p.Version;
        if (p.Rule == "known-opcode") {
            var ret = Array.LastIndexOf(w, (1u << 16) | Ops.Return);
            w = [.. w[..ret], (1u << 16) | 0u, .. w[ret..]];            // OpNop, which the table does not list
        }
        var bytes = new byte[w.Length * 4];
        Buffer.BlockCopy(w, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    static readonly Plant[] Plants = [
        new("call-free", false, (a, u32, x, helper) => a.Result(Ops.FunctionCall, u32, helper)),
        new("no-signed-remainder", false, (a, u32, x, _) => {
            var i32 = a.TypeInt(32, true);
            a.Result(Ops.SRem, i32, a.Result(Ops.Bitcast, i32, x), a.Constant(i32, 3));
        }),
        new("proved-division", false, (a, u32, x, _) => a.Result(Ops.UDiv, u32, a.Constant(u32, 100), x)),
        new("proved-shift", false, (a, u32, x, _) => a.Result(Ops.ShiftLeftLogical, u32, x, x)),
        new("no-dynamic-local-array", false, (a, u32, x, local) => a.Code(Ops.Store, a.Result(Ops.AccessChain, a.TypePointer(7, u32), local, x), x)),
        new("interface-complete", true, (_, _, _, _) => { }, ListInput: false),
        new("one-entry", false, (_, _, _, _) => { }, Name: "start"),
        new("stage-legal", true, (_, _, _, _) => { }, Kill: true),
        new("header", false, (_, _, _, _) => { }, Version: 0x00010500),
        new("known-opcode", false, (_, _, _, _) => { }),
    ];

    [Law("spirv/nested-local-array")]
    public static void NestedLocalArray() {
        foreach (var split in new[] { false, true }) {
            byte[] Access(bool dynamicIndex) => Build(new Plant("no-dynamic-local-array", false, (a, u32, x, local) => {
                var member = a.Constant(u32, 0);
                var index = dynamicIndex ? x : a.Constant(u32, 3);
                var array = a.TypeArray(u32, a.Constant(u32, 4));
                var ptr = split
                    ? a.Result(Ops.InBoundsAccessChain, a.TypePointer(7, u32),
                        a.Result(Ops.AccessChain, a.TypePointer(7, array), local, member), index)
                    : a.Result(Ops.AccessChain, a.TypePointer(7, u32), local, member, index);
                a.Code(Ops.Store, ptr, x);
            }, Nested: true));
            var good = Access(false);
            Validate(good);
            GpuRules.Check(good);
            var bad = Access(true);
            Validate(bad);
            AssertRule(bad, "no-dynamic-local-array");
        }
    }

    [Law("spirv/local-array-past-end")]
    public static void LocalArrayPastEnd() {
        var blob = Build(new Plant("no-dynamic-local-array", false, (a, u32, x, local) =>
            a.Code(Ops.Store, a.Result(Ops.AccessChain, a.TypePointer(7, u32), local, a.Constant(u32, 4)), x)));
        Validate(blob);
        AssertRule(blob, "no-dynamic-local-array");
    }

    [Law("spirv/short-division")]
    public static void ShortDivision() {
        var words = Words(Build(new Plant("known-opcode-short", true,
            (a, u32, x, _) => a.Result(Ops.UDiv, u32, x, a.Constant(u32, 2)))));
        var at = Array.IndexOf(words, (5u << 16) | Ops.UDiv);
        words[at] = (4u << 16) | Ops.UDiv;
        uint[] shortForm = [.. words[..(at + 4)], .. words[(at + 5)..]];
        AssertRule(MemoryMarshal.AsBytes(shortForm.AsSpan()).ToArray(), "known-opcode");
    }

    static void AssertRule(byte[] blob, string name) {
        var rule = GpuRules.Rules.Single(r => r.Name == name);
        var r = Assert.Refuses("FRM01", () => GpuRules.Check(blob), $"a module planted with a {name} violation");
        Assert.True(r.Text.StartsWith($"SPIR-V {Digest.Of(blob)} fails the GPU rule {name}:", StringComparison.Ordinal)
            && r.Text.EndsWith($"({rule.Source}); {rule.Fix}", StringComparison.Ordinal), $"the refusal names the rule, source and fix: {r.Text}");
    }

    [LawSource]
    public static IEnumerable<Law> Planted() {
        foreach (var p in Plants) {
            yield return new Law($"spirv/rule-{p.Rule}", () => {
                var blob = Build(p);
                AssertRule(blob, p.Rule);
                // the planted module differs from a valid one only by its violation: spirv-val accepts the ones it
                // cannot see, which is why the rule is ours
                if (p.SpirvValRefusesToo) {
                    AssertValidatorRefusal(blob);
                } else {
                    Validate(blob);
                }
            });
        }
        yield return new Law("spirv/rules-planted", () => Assert.True(
            GpuRules.Rules.Select(r => r.Name).Order().SequenceEqual(Plants.Select(p => p.Rule).Order()),
            "every GPU rule has a planted violation"));
    }

    [Law("spirv/refuse-spirv-val")]
    public static void RefuseSpirvVal() {
        // The operand count is right but a bool is not an integer. Only the external gate checks this.
        var blob = Build(new Plant("operand-type", true, (a, u32, x, _) =>
            a.Result(Ops.IAdd, u32, x, a.ConstantBool(a.TypeBool(), true))));
        GpuRules.Check(blob);
        AssertValidatorRefusal(blob);
    }

    static void AssertValidatorRefusal(byte[] blob) {
        var refusal = Assert.Refuses("FRM08", () => Validate(blob), "spirv-val rejecting invalid SPIR-V");
        var prefix = $"SPIR-V {Digest.Of(blob)} fails spirv-val: ";
        Assert.True(refusal.Text.StartsWith(prefix, StringComparison.Ordinal)
            && refusal.Text.IndexOf(';', prefix.Length) > prefix.Length, $"include the validator's diagnostic: {refusal.Text}");
    }

    [Law("spirv/cfg-phi-arity")]
    public static void PhiArity() {
        var g = Diamond(out var a, out _, out var m);
        var phi = new Phi(g.NewVal(PType.U32));
        phi.Incoming.Add((g.Constant(PType.U32, [1]), a));
        m.Phis.Add(phi);
        Defect(g, "incoming edges from [1]", "a φ missing its edge from the else arm");
    }

    [Law("spirv/cfg-dominance")]
    public static void Dominance() {
        var g = Diamond(out var a, out _, out var m);
        var v = g.NewVal(PType.U32);
        a.Body.Add(new Compute(v, Ops.IAdd, [g.Constant(PType.U32, [1]), g.Constant(PType.U32, [2])], []));
        m.Body.Add(new Compute(g.NewVal(PType.U32), Ops.IAdd, [v, v], []));
        Defect(g, "does not dominate", "a use in the merge of a value defined in one arm");
    }

    [Law("spirv/cfg-same-edges")]
    public static void SameEdges() {
        var g = new Cfg();
        var m = g.NewBlock();
        g.Entry.Merge = new SelectionMerge(m);
        g.Entry.Exit = new Branch(g.Constant(PType.Bool, [1]), m, m);
        m.Exit = new Ret();
        Defect(g, "on both edges", "a branch whose two edges are one");
    }

    [Law("spirv/cfg-back-edge")]
    public static void BackEdge() {
        var g = new Cfg();
        var h = g.NewBlock();
        var exit = g.NewBlock();
        g.Entry.Exit = new Jump(h);
        h.Exit = new Branch(g.Constant(PType.Bool, [1]), h, exit);
        h.Merge = new SelectionMerge(exit);
        exit.Exit = new Ret();
        Defect(g, "not a loop header", "a back edge into a block that is not a loop header");
    }

    static Cfg Diamond(out Block a, out Block b, out Block m) {
        var g = new Cfg();
        a = g.NewBlock();
        b = g.NewBlock();
        m = g.NewBlock();
        g.Entry.Merge = new SelectionMerge(m);
        g.Entry.Exit = new Branch(g.Constant(PType.Bool, [1]), a, b);
        a.Exit = new Jump(m);
        b.Exit = new Jump(m);
        m.Exit = new Ret();
        return g;
    }

    static void Defect(Cfg g, string expect, string what) {
        try {
            g.Check();
        } catch (BackEndDefect e) {
            Assert.True(e.Message.Contains(expect, StringComparison.Ordinal), $"{what}: the defect says '{expect}': {e.Message}");
            return;
        }
        throw new LawFailure($"{what} passed the graph check");
    }
}
