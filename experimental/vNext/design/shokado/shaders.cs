#:property AllowUnsafeBlocks=true
using System.Diagnostics;
using System.Runtime.InteropServices;

unsafe static class Shaders {
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Op(uint Low, uint High, byte Literal, byte Wide) {
        public static Op Index(uint value) => new(value, 0, 1, 0);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Api {
        public nint Module, Ctx, I, F, U, B, V2, V4, U3, Result, Buffer, Element;
        public uint Input, Vertex, Dispatch, Sub, Eq, Select, Mul, Add, Extract, Construct, Access, Store, IAdd;
    }
    const string Lib = "probe";
    [DllImport(Lib)] static extern nint open_session();
    [DllImport(Lib)] static extern void close_session(nint s);
    [DllImport(Lib)] static extern int begin_shader(nint s, uint stage, out Api a);
    [DllImport(Lib)] static extern Op push_load(nint s, uint member, nint type);
    [DllImport(Lib)] static extern Op storage(nint s, nint type);
    [DllImport(Lib)] static extern int finish_shader(nint s, Op* result);
    [DllImport(Lib)] static extern int emit_shader(nint s, uint opt, uint target, out byte* data, out int length);
    [DllImport(Lib)] static extern void release_shader(nint s);
    [DllImport(Lib)] static extern int round_trip(nint s, int variant);
    [DllImport(Lib)] static extern int skd_ir_verify(nint module, nint ctx);
    [DllImport(Lib)] static extern int skd_opt(nint options, nint module, nint stats, nint ctx);
    [DllImport(Lib)] static extern Op skd_ir_build_f32(nint b, float n);
    [DllImport(Lib)] static extern Op skd_ir_build_i32(nint b, int n);
    [DllImport(Lib)] static extern Op skd_ir_build_u32(nint b, uint n);
    [DllImport(Lib)] static extern Op skd_ir_build_convert(nint b, Op value, nint from, nint to);
    [DllImport(Lib)] static extern Op skd_ir_build_unary(nint b, uint op, nint t, Op x);
    [DllImport(Lib)] static extern Op skd_ir_build_binary(nint b, uint op, nint t, Op x, Op y);
    [DllImport(Lib)] static extern Op skd_ir_build_ternary(nint b, uint op, nint t, Op x, Op y, Op z);
    [DllImport(Lib)] static extern Op skd_ir_build_typed(nint b, uint op, nint t, nint named, Op* args, uint n);
    [DllImport(Lib)] static extern Op skd_ir_build_value(nint b, uint op, nint t, Op* args, uint n);
    [DllImport(Lib)] static extern nint skd_ir_build(nint b, uint op, Op* args, uint n, nint types, uint results);

    static void Check(int status, string phase) {
        if (status != 0) throw new Exception($"{phase} status {status}");
    }

    static Api Build(nint b, uint stage, string? control = null) {
        Check(begin_shader(b, stage, out var a), "begin");
        Op F(float x) => skd_ir_build_f32(b, x);
        Op Mul(Op x, Op y) => skd_ir_build_binary(b, a.Mul, a.F, x, y);
        Op Part(nint type, Op v, uint i) => skd_ir_build_binary(b, a.Extract, type, v, Op.Index(i));
        Op pixel;
        if (stage == 3) {
            var gid = skd_ir_build_unary(b, a.Input, a.U3, Op.Index(a.Dispatch));
            var index = Part(a.U, gid, 0);
            var address = control switch {
                "alias" => skd_ir_build_u32(b, 0),
                "range" => skd_ir_build_binary(b, a.IAdd, a.U, index, index),
                _ => index
            };
            var dst = skd_ir_build_binary(b, a.Access, a.Element, storage(b, a.Buffer), address);
            Op* store = stackalloc Op[] { dst, index };
            skd_ir_build(b, a.Store, store, 2, 0, 0);
            Check(finish_shader(b, null), "compute");
            return a;
        }
        if (stage == 1) {
            var i = skd_ir_build_unary(b, a.Input, a.I, Op.Index(a.Vertex));
            var sub = skd_ir_build_binary(b, a.Sub, a.I, i, skd_ir_build_i32(b, 1));
            var x = Mul(skd_ir_build_convert(b, sub, a.I, a.F), F(.5f));
            Op* cmp = stackalloc Op[] { i, skd_ir_build_i32(b, 0) };
            var eq = skd_ir_build_typed(b, a.Eq, a.B, a.I, cmp, 2);
            var y = skd_ir_build_ternary(b, a.Select, a.F, eq, F(-.5f), F(.5f));
            var offset = push_load(b, 0, a.V2);
            var scale = push_load(b, 1, a.F);
            Op Place(Op v, uint axis) => skd_ir_build_binary(b, a.Add, a.F, Mul(v, scale), Part(a.F, offset, axis));
            Op* lanes = stackalloc Op[] { Place(x, 0), Place(y, 1), F(0), F(1) };
            pixel = skd_ir_build_value(b, a.Construct, a.V4, lanes, 4);
        } else pixel = push_load(b, 2, a.V4);
        var result = skd_ir_build_value(b, a.Construct, a.Result, &pixel, 1);
        Check(finish_shader(b, &result), "graphics");
        return a;
    }

    static long Now() => Stopwatch.GetTimestamp();
    static string Spread(long[] samples) {
        Array.Sort(samples);
        double Us(int i) => samples[i] * 1e6 / Stopwatch.Frequency;
        return $"{Us(0):F2}/{Us(100):F2}/{Us(180):F2}/{Us(199):F2}";
    }
    static long[] Measure(nint s, uint stage, bool optimize, uint target = 0) {
        string name = new[] { "", "vert", "frag", "comp" }[stage];
        string suffix = new[] { "spv", "dxil", "air" }[target];
        string folder = target != 0 ? $"out/{suffix}" : optimize ? "out/opt" : "out/raw";
        Directory.CreateDirectory(folder);
        long[][] times = Enumerable.Range(0, 5).Select(_ => new long[200]).ToArray();
        byte[]? expected = null;
        for (int i = -32; i < 200; i++) {
            long start = Now();
            var a = Build(s, stage);
            long built = Now();
            Check(skd_ir_verify(a.Module, a.Ctx), "verify");
            long verified = Now();
            if (optimize) Check(skd_opt(0, a.Module, 0, a.Ctx), "opt");
            long opt = Now();
            Check(emit_shader(s, optimize ? 1u : 0u, target, out var data, out var size), "gen");
            var bytes = new ReadOnlySpan<byte>(data, size).ToArray();
            release_shader(s);
            long end = Now();
            expected ??= bytes;
            if (!bytes.AsSpan().SequenceEqual(expected)) throw new Exception("output drift");
            if (i < 0) continue;
            times[0][i] = built - start;
            times[1][i] = verified - built;
            times[2][i] = opt - verified;
            times[3][i] = end - opt;
            times[4][i] = end - start;
        }
        File.WriteAllBytes($"{folder}/shape.{name}.{suffix}", expected!);
        var totals = times[4].ToArray();
        Console.WriteLine($"{folder}/{name} {expected!.Length} B  {string.Join("  ", times.Select(Spread))}");
        return totals;
    }

    static void Run() {
        Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.FrameworkDescription}");
        nint s = open_session();
        if (s == 0) throw new OutOfMemoryException();
        try {
            var a = Build(s, 2);
            Check(skd_ir_verify(a.Module, a.Ctx), "control");
            int variant = 0;
            foreach (string label in new[] { "intact", "empty", "truncated", "bad header" }) {
                int status = round_trip(s, variant);
                Console.WriteLine($"image {label} status {status}");
                if (status != (variant++ == 0 ? 0 : 5)) throw new Exception("unexpected image status");
            }
            release_shader(s);
            Console.WriteLine("us min/median/p90/max x200 after 32 warmups: build verify opt gen+copy+release total");
            foreach (bool opt in new[] { false, true }) {
                var vertex = Measure(s, 1, opt);
                var fragment = Measure(s, 2, opt);
                Console.WriteLine($"pair (sum by sample) {Spread(vertex.Zip(fragment, (x,y) => x+y).ToArray())}");
                Measure(s, 3, opt);
            }
            foreach (var control in new[] { "alias", "range" }) {
                a = Build(s, 3, control);
                Check(skd_ir_verify(a.Module, a.Ctx), control);
                Check(emit_shader(s, 0, 0, out var data, out var size), control);
                File.WriteAllBytes($"out/{control}.spv", new ReadOnlySpan<byte>(data, size));
                Console.WriteLine($"offline only {control} accepted");
                release_shader(s);
            }
            for (uint target = 1; target <= 2; target++)
                for (uint stage = 1; stage <= 3; stage++)
                    Measure(s, stage, true, target);
        } finally { close_session(s); }
    }
    static void Main() {
        var worker = new Thread(Run, 8 << 20);
        worker.Start();
        worker.Join();
    }
}
