using Puck.Formats;
using Puck.Pir;

namespace Puck.SpirV;

/// <summary>
/// The GPU back end (P2): one verified PIR stage entry to one SPIR-V 1.6 module for Vulkan 1.3 (spec/pir.md §6,
/// spec/frame.md §2–§3). Verify, lower to the structured graph, check the graph on its own, emit, recheck the words
/// against the GPU rules; the bytes are the shader product, named by their SHA-256.
/// </summary>
public static class Backend {
    /// <summary>Compiles stage entry <c>@entry</c> of <paramref name="module"/>.</summary>
    public static byte[] Compile(Module module, string entry) {
        Verifier.Verify(module);
        var f = module.Functions.FirstOrDefault(x => x.Name == entry);
        Require.That(f is not null, "PIR11", $"@{entry} is not a function of module {module.Name}; name a stage entry");
        Require.That(f!.Stage != Stage.None, "PIR11", $"@{entry} has no stage; only a vertex, fragment or compute entry compiles to SPIR-V, and the functions it calls are inlined into it");
        if (f.Push is { } name && module.PushBlocks.Single(p => p.Name == name) is { Size: > 128 } big) {
            throw new Refusal("FRM03", $"push block of {big.Size} bytes is over 128; move data to a uniform or storage buffer");
        }
        var (cfg, iface) = Lowering.Lower(module, f);
        cfg.Check();
        var bytes = Emitter.Emit(cfg, iface);
        GpuRules.Check(bytes);
        return bytes;
    }
}
