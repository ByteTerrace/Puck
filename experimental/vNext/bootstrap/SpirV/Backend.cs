using Puck.Formats;
using Puck.Pir;

namespace Puck.SpirV;

/// <summary>
/// Compiles a verified PIR shader stage entry into a SPIR-V 1.6 module for Vulkan 1.3.
/// </summary>
/// <remarks>
/// Runs verification, structured CFG lowering, CFG invariant checking, SPIR-V emission, and <see cref="GpuRules"/> validation. The SHA-256 content digest of the bytes identifies the shader.
/// </remarks>
public static class Backend {
    /// <summary>Compiles stage entry <c>@{entry}</c> of <paramref name="module"/> to SPIR-V bytes.</summary>
    public static byte[] Compile(Module module, string entry) {
        Verifier.Verify(module);
        var f = module.Functions.FirstOrDefault(x => x.Name == entry);
        Require.That(f is not null, "PIR11", $"Function `@{entry}` is not defined in module `{module.Name}`. Specify a shader stage entry.");
        Require.That(f!.Stage != Stage.None, "PIR11", $"Function `@{entry}` has no shader stage. Only `vertex`, `fragment`, or `compute` entries compile to SPIR-V.");
        if (f.Push is { } name && module.PushBlocks.Single(p => p.Name == name) is { Size: > 128 } big) {
            throw new Refusal("FRM03", $"Push block `{big.Name}` is {big.Size} bytes, exceeding the 128-byte limit. Reduce the push block to 128 bytes or less.");
        }
        var (cfg, iface) = Lowering.Lower(module, f);
        cfg.Check();
        var bytes = Emitter.Emit(cfg, iface);
        GpuRules.Check(bytes);
        return bytes;
    }
}
