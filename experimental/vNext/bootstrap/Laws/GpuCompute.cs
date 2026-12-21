using System.Diagnostics;
using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Formats;
using Puck.SpirV;

namespace Puck.Laws;

public static unsafe partial class GpuLaws {
    internal const string Kernels = """
        module Work
        fn apply(value: T, by: fn(x: T) -> T) -> T where T in any { return by(x = value) }
        fn once(act: fn()) { act() }
        pass series: compute(777) {
          kernel(i: element_index) -> u64 {
            let beams = u64x4(sat(u64(i) + 4294967296))
            let lit = apply(value = beams, by = (x) { wrap(x * u64x4(2)) })
            return lit.w
          }
        }
        pass following: compute(777) {
          kernel(i: element_index) -> u64 {
            var extra: u64 = 0
            if i == 0 {
              once(act = () { once(act = () { extra = 1 }) })
            } else {
              for j in 0..1 { once(act = () { extra = 1 }) }
            }
            sat(series[i] + extra)
          }
        }
        """;

    const int Elements = 777, ResultBytes = (Elements * 2 + FramePass.Group) * sizeof(ulong);

    static ModuleProduct Program() {
        var built = new Session().Compile([new Source("work.puck", Kernels)], true);
        Assert.True(built.Succeeded, string.Join('\n', built.Diagnostics));
        return built.Modules["Work"];
    }

    internal static void CheckElements(ReadOnlySpan<ulong> actual) {
        for (var i = 0; i < actual.Length; i++) {
            var expected = i < 2 * Elements ? ((1UL << 32) + (uint)(i % Elements)) * 2 + (uint)(i / Elements) : 0xA5A5A5A5A5A5A5A5UL;
            Assert.Equal(expected, actual[i], $"computed element {i} including tail sentinel");
        }
    }

    internal static void EmittedKernels() {
        var module = Program();
        var push = new byte[24];
        var words = new uint[ResultBytes / sizeof(uint)];
        Array.Fill(words, 0xA5A5A5A5u);
        uint offset = 0;
        foreach (var pass in module.Passes) {
            var code = module.Bytes[pass.Vertex];
            if (SpirvVal.Tool is not null) SpirvVal.Check(code);
            var shader = new SpirVMeaning(code);
            BitConverter.GetBytes(offset).CopyTo(push, 20);
            for (var i = 0; i < 13 * FramePass.Group; i++) {
                shader.Run(new([], new() { [28] = [May.Of(i), May.Of(0), May.Of(0)] }, push, words));
            }
            offset += pass.Vertices * pass.Instances;
        }
        CheckElements(MemoryMarshal.Cast<uint, ulong>(words.AsSpan()));
    }

    // Use distinct neighbours at the floor edges, walls, and decaying isolated lamps.
    static (ModuleProduct Module, PassProduct Pass, byte[] Fields, uint[] Expected) Light() {
        var built = new Session().Compile(MappedModules.Sources("worlds/nightshift"), true);
        Assert.True(built.Succeeded, string.Join('\n', built.Diagnostics));
        var module = built.Modules["Keeper"];
        var pass = module.Passes.Single(p => p.Name == "spreading");
        const int width = 37, height = 21;
        var fields = new byte[(pass.Size + 3) & ~3];
        var walls = pass.Fields.Single(f => f.Input == 0).Offset;
        var glow = pass.Fields.Single(f => f.Input == 4).Offset;
        var expected = new uint[width * height];
        var rng = new Random(111);
        for (var i = 0; i < expected.Length; i++) {
            fields[walls + i] = (byte)(rng.Next(5) == 0 ? 1 : 0);
            fields[glow + i] = (byte)rng.Next(13);
        }
        int At(int x, int y) => x < 0 || x >= width || y < 0 || y >= height ? 0 : fields[glow + y * width + x];
        for (var y = 0; y < height; y++) {
            for (var x = 0; x < width; x++) {
                var i = y * width + x;
                if (fields[walls + i] != 0) continue;
                var horizontal = Math.Max(At(x - 1, y), At(x + 1, y));
                var vertical = Math.Max(At(x, y - 1), At(x, y + 1));
                expected[i] = (uint)Math.Max(0, Math.Max(At(x, y), Math.Max(horizontal, vertical)) - 1);
            }
        }
        return (module, pass, fields, expected);
    }

    // The guard must cover all reads as well as stores. Leave room for a complete extra
    // workgroup and check that every word beyond the last result remains untouched.
    static void ComputeValues(Gpu gpu, ulong buffer, ulong present = 0, ModuleProduct? source = null, PassProduct? only = null) {
        var work = source ?? Program();
        var dev = gpu.Device;
        const uint storage = 7, compute = 0x20;
        var bindings = stackalloc SetBinding[2];
        bindings[0] = new SetBinding { Binding = 1, Type = storage, Count = 1, Stages = compute };
        bindings[1] = new SetBinding { Binding = 0, Type = storage, Count = 1, Stages = compute };
        uint count = present == 0 ? 1u : 2u;
        var description = new SetDescription { SType = 32, Count = count, Bindings = bindings };
        ulong setLayout;
        Gpu.Check(((delegate* unmanaged<nint, SetDescription*, nint, ulong*, int>)gpu.D("vkCreateDescriptorSetLayout"))(dev, &description, 0, &setLayout), "vkCreateDescriptorSetLayout");
        gpu.Destroy("vkDestroyDescriptorSetLayout", setLayout);
        uint* size = stackalloc uint[] { storage, count };
        var room = new SetPool { SType = 33, Max = 1, Count = 1, Sizes = size };
        ulong descriptors;
        Gpu.Check(((delegate* unmanaged<nint, SetPool*, nint, ulong*, int>)gpu.D("vkCreateDescriptorPool"))(dev, &room, 0, &descriptors), "vkCreateDescriptorPool");
        gpu.Destroy("vkDestroyDescriptorPool", descriptors);
        var requested = new SetAllocation { SType = 34, Pool = descriptors, Count = 1, Layouts = &setLayout };
        ulong set;
        Gpu.Check(((delegate* unmanaged<nint, SetAllocation*, ulong*, int>)gpu.D("vkAllocateDescriptorSets"))(dev, &requested, &set), "vkAllocateDescriptorSets");
        ulong* whole = stackalloc ulong[] { buffer, 0, ulong.MaxValue };
        var write = new SetWrite { SType = 35, Set = set, Binding = 1, Count = 1, Type = storage, Buffer = whole };
        ((delegate* unmanaged<nint, uint, SetWrite*, uint, void*, void>)gpu.D("vkUpdateDescriptorSets"))(dev, 1, &write, 0, null);
        if (present != 0) {
            whole[0] = present;
            write.Binding = 0;
            ((delegate* unmanaged<nint, uint, SetWrite*, uint, void*, void>)gpu.D("vkUpdateDescriptorSets"))(dev, 1, &write, 0, null);
        }
        var range = new PushRange { Stages = compute, Size = 24 };
        var layout = Layout(gpu, &range, &setLayout);
        var cmd = Begin(gpu, out var pool);
        ((delegate* unmanaged<nint, uint, ulong, uint, uint, ulong*, uint, uint*, void>)gpu.D("vkCmdBindDescriptorSets"))(cmd, 1, layout, 0, 1, &set, 0, null);
        uint* push = stackalloc uint[6];
        new Span<uint>(push, 6).Clear();
        foreach (var pass in work.Passes) {
            if (only is not null && pass != only) continue;
            Assert.Equal((777u, present == 0 ? 2u : 1u), (pass.Vertices, pass.Instances), "dispatch elements and words");
            var stage = new StageInfo { SType = 18, Stage = compute, Module = gpu.ShaderModule(work.Bytes[pass.Vertex]), Name = gpu.Utf8("main") };
            var info = new ComputeInfo { SType = 29, Stage = stage, Layout = layout, BaseIndex = -1 };
            ulong pipeline;
            var create = gpu.D("vkCreateComputePipelines");
            var start = Stopwatch.GetTimestamp();
            Gpu.Check(((delegate* unmanaged<nint, ulong, uint, ComputeInfo*, nint, ulong*, int>)create)(dev, 0, 1, &info, 0, &pipeline), "vkCreateComputePipelines");
            var elapsed = Stopwatch.GetElapsedTime(start);
            if (only is not null) Console.WriteLine($"gpu/values: {work.Name}.{pass.Name} pipeline creation {elapsed.TotalMicroseconds:F1} us");
            gpu.Destroy("vkDestroyPipeline", pipeline);
            ((delegate* unmanaged<nint, uint, ulong, void>)gpu.D("vkCmdBindPipeline"))(cmd, 1, pipeline);
            ((delegate* unmanaged<nint, ulong, uint, uint, uint, void*, void>)gpu.D("vkCmdPushConstants"))(cmd, layout, compute, 0, 24, push);
            ((delegate* unmanaged<nint, uint, uint, uint, void>)gpu.D("vkCmdDispatch"))(cmd, 13, 1, 1);
            push[5] += pass.Vertices * pass.Instances;
            var memory = new MemoryBarrier2 { SType = 1000314000, SrcStage = 0x800, SrcAccess = 0x40, DstStage = 0x800 | 0x4000, DstAccess = 0x20 | 0x2000 };
            var dep = new Dependency { SType = 1000314003, MemoryCount = 1, Memory = &memory };
            ((delegate* unmanaged<nint, Dependency*, void>)gpu.D("vkCmdPipelineBarrier2"))(cmd, &dep);
        }
        Submit(gpu, cmd, pool);
    }

    [StructLayout(LayoutKind.Sequential)] struct SetBinding { public uint Binding, Type, Count, Stages; public void* Samplers; }
    [StructLayout(LayoutKind.Sequential)] struct SetDescription { public int SType; public void* Next; public uint Flags, Count; public SetBinding* Bindings; }
    [StructLayout(LayoutKind.Sequential)] struct SetPool { public int SType; public void* Next; public uint Flags, Max, Count; public uint* Sizes; }
    [StructLayout(LayoutKind.Sequential)] struct SetAllocation { public int SType; public void* Next; public ulong Pool; public uint Count; public ulong* Layouts; }
    [StructLayout(LayoutKind.Sequential)] struct SetWrite { public int SType; public void* Next; public ulong Set; public uint Binding, Element, Count, Type; public void* Image; public ulong* Buffer; public void* View; }
    [StructLayout(LayoutKind.Sequential)] struct ComputeInfo { public int SType; public void* Next; public uint Flags; public StageInfo Stage; public ulong Layout, Base; public int BaseIndex; }
}
