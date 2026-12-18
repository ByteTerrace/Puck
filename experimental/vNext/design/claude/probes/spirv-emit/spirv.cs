// Probe: our own SPIR-V emitter, no outside shader compiler. Emits the slice's two shaders (a vertex stage that places a
// triangle at a pushed offset and scale, a fragment stage that writes a pushed colour), both reading one 32-byte push
// constant block, and times the emission. Validate with the Vulkan SDK's spirv-val (a test-time tool, never a run-time one):
//   dotnet run spirv.cs -- out && spirv-val --target-env vulkan1.3 out/shape.vert.spv && spirv-val --target-env vulkan1.3 out/shape.frag.spv
using System.Diagnostics;
using System.Text;

var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);
byte[] vert = [], frag = [];
var times = new List<double>();
for (var i = 0; i < 200; i++) {
    var t0 = Stopwatch.GetTimestamp();
    vert = Shaders.Vertex();
    frag = Shaders.Fragment();
    times.Add((Stopwatch.GetTimestamp() - t0) * 1e6 / Stopwatch.Frequency);
}
times.Sort();
File.WriteAllBytes(Path.Combine(outDir, "shape.vert.spv"), vert);
File.WriteAllBytes(Path.Combine(outDir, "shape.frag.spv"), frag);
Console.WriteLine($"vert {vert.Length} B, frag {frag.Length} B; both emitted in {times[100]:F1} us median, {times[180]:F1} p90, {times[0]:F1} min (200 runs, first {times[^1]:F1} max)");

/// <summary>A SPIR-V module builder: one id space, types and constants deduplicated by structural key (SPIR-V forbids
/// duplicate non-aggregate types), sections written in the order the specification's logical layout requires (2.4).</summary>
sealed class Module {
    uint m_next = 1;
    readonly List<uint> m_caps = [], m_entry = [], m_exec = [], m_names = [], m_annot = [], m_types = [], m_code = [];
    readonly Dictionary<string, uint> m_dedup = [];
    public uint Id() => m_next++;
    static void Op(List<uint> s, ushort op, params uint[] w) { s.Add(((uint)(w.Length + 1) << 16) | op); s.AddRange(w); }
    static uint[] Str(string v) {
        var b = Encoding.UTF8.GetBytes(v + "\0");
        var w = new uint[(b.Length + 3) / 4];
        Buffer.BlockCopy(b, 0, w, 0, b.Length);
        return w;
    }
    uint Type(string key, ushort op, params uint[] w) {
        if (m_dedup.TryGetValue(key, out var id)) return id;
        id = Id(); m_dedup[key] = id; Op(m_types, op, [id, .. w]); return id;
    }
    public void Capability(uint c) => Op(m_caps, 17, c);
    public uint Void() => Type("void", 19);
    public uint Bool() => Type("bool", 20);
    public uint Int() => Type("i32", 21, 32, 1);
    public uint Float() => Type("f32", 22, 32);
    public uint Vec(uint comp, uint n) => Type($"v{comp}x{n}", 23, comp, n);
    public uint Ptr(uint storage, uint t) => Type($"p{storage}:{t}", 32, storage, t);
    public uint Fn(uint ret) => Type($"fn{ret}", 33, ret);
    public uint Struct(params uint[] members) { var id = Id(); Op(m_types, 30, [id, .. members]); return id; }
    // OpConstant takes <result type> before <result id>, unlike OpType*, whose result id comes first.
    uint Const(string key, uint type, uint bits) {
        if (m_dedup.TryGetValue(key, out var id)) return id;
        id = Id(); m_dedup[key] = id; Op(m_types, 43, type, id, bits); return id;
    }
    public uint ConstF(float v) => Const($"cf{BitConverter.SingleToUInt32Bits(v)}", Float(), BitConverter.SingleToUInt32Bits(v));
    public uint ConstI(int v) => Const($"ci{v}", Int(), (uint)v);
    public uint Var(uint ptr, uint storage) { var id = Id(); Op(m_types, 59, ptr, id, storage); return id; }
    public void Decorate(uint target, params uint[] d) => Op(m_annot, 71, [target, .. d]);
    public void MemberDecorate(uint s, uint member, params uint[] d) => Op(m_annot, 72, [s, member, .. d]);
    public void Name(uint id, string n) => Op(m_names, 5, [id, .. Str(n)]);
    public void Entry(uint model, uint fn, string name, params uint[] iface) => Op(m_entry, 15, [model, fn, .. Str(name), .. iface]);
    public void Exec(uint fn, params uint[] mode) => Op(m_exec, 16, [fn, .. mode]);
    public uint I(ushort op, uint type, params uint[] w) { var id = Id(); Op(m_code, op, [type, id, .. w]); return id; }
    public void Raw(ushort op, params uint[] w) => Op(m_code, op, w);
    public byte[] Build() {
        var w = new List<uint> { 0x07230203, 0x00010600, 0, m_next, 0 }; // magic, SPIR-V 1.6, generator 0, bound, schema
        w.AddRange(m_caps);
        Op(w, 14, 0, 1);                                                 // OpMemoryModel Logical GLSL450
        w.AddRange(m_entry); w.AddRange(m_exec); w.AddRange(m_names); w.AddRange(m_annot); w.AddRange(m_types); w.AddRange(m_code);
        w[3] = m_next;
        var b = new byte[w.Count * 4];
        Buffer.BlockCopy(w.ToArray(), 0, b, 0, b.Length);
        return b;
    }
}

static class Shaders {
    const uint Input = 1, Output = 3, PushConstant = 9, Function = 7;
    /// <summary>The push block both stages share: offset vec2 @0, scale f32 @8, colour vec4 @16 (32 bytes).</summary>
    static uint Push(Module m, out uint blockPtr) {
        var f = m.Float();
        var block = m.Struct(m.Vec(f, 2), f, m.Vec(f, 4));
        m.Decorate(block, 2);                                            // Block
        m.MemberDecorate(block, 0, 35, 0); m.MemberDecorate(block, 1, 35, 8); m.MemberDecorate(block, 2, 35, 16); // Offset
        m.Name(block, "Push");
        blockPtr = m.Ptr(PushConstant, block);
        return m.Var(blockPtr, PushConstant);
    }
    public static byte[] Vertex() {
        var m = new Module();
        m.Capability(1);                                                 // Shader
        var f = m.Float(); var i = m.Int(); var v2 = m.Vec(f, 2); var v4 = m.Vec(f, 4);
        var push = Push(m, out _);
        var vidx = m.Var(m.Ptr(Input, i), Input); m.Decorate(vidx, 11, 42);   // BuiltIn VertexIndex
        var pos = m.Var(m.Ptr(Output, v4), Output); m.Decorate(pos, 11, 0);   // BuiltIn Position
        var main = m.Id();
        m.Entry(0, main, "main", vidx, pos, push);
        m.Raw(54, m.Void(), main, 0, m.Fn(m.Void()));                    // OpFunction
        m.Raw(248, m.Id());                                              // OpLabel
        var idx = m.I(61, i, vidx);                                      // OpLoad
        var x = m.I(133, f, m.I(111, f, m.I(130, i, idx, m.ConstI(1))), m.ConstF(0.5f)); // (float(idx-1))*0.5
        var y = m.I(169, f, m.I(170, m.Bool(), idx, m.ConstI(0)), m.ConstF(-0.5f), m.ConstF(0.5f)); // idx==0 ? -0.5 : 0.5
        var off = m.I(61, v2, m.I(65, m.Ptr(PushConstant, v2), push, m.ConstI(0)));
        var scale = m.I(61, f, m.I(65, m.Ptr(PushConstant, f), push, m.ConstI(1)));
        var px = m.I(129, f, m.I(133, f, x, scale), m.I(81, f, off, 0)); // x*scale + offset.x
        var py = m.I(129, f, m.I(133, f, y, scale), m.I(81, f, off, 1));
        m.Raw(62, pos, m.I(80, v4, px, py, m.ConstF(0f), m.ConstF(1f))); // OpStore pos, vec4(px, py, 0, 1)
        m.Raw(253); m.Raw(56);                                           // OpReturn, OpFunctionEnd
        return m.Build();
    }
    public static byte[] Fragment() {
        var m = new Module();
        m.Capability(1);
        var f = m.Float(); var v4 = m.Vec(f, 4);
        var push = Push(m, out _);
        var color = m.Var(m.Ptr(Output, v4), Output); m.Decorate(color, 30, 0); // Location 0
        var main = m.Id();
        m.Entry(4, main, "main", color, push);
        m.Exec(main, 7);                                                 // OriginUpperLeft
        m.Raw(54, m.Void(), main, 0, m.Fn(m.Void()));
        m.Raw(248, m.Id());
        m.Raw(62, color, m.I(61, v4, m.I(65, m.Ptr(PushConstant, v4), push, m.ConstI(2))));
        m.Raw(253); m.Raw(56);
        return m.Build();
    }
}
