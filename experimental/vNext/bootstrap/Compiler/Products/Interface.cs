using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// An exported function: its signature as the ABI sees it, which an image's records hash, and as the language does, which
/// tells a <c>fixed</c> from the <c>i64</c> that carries it; its effect; and its cost classes (the power of two each cost
/// stays under).
/// </summary>
public sealed record InterfaceExport(string Name, Signature Signature, Seq<string> Parameters, string Result, Effect Effect, byte Operations, byte Stack);

/// <summary>
/// A module's interface product (spec/plan.md §1): what importers and the composer see. Its bytes are the compiler's
/// own: <c>PUCKIFC 01</c>, the module's name, its inputs in order with their layout hashes, then its exports in ordinal
/// order. Costs are held as the power of two above them, a sound bound that a small body edit leaves alone, so such an
/// edit changes no interface hash and rebuilds no importer.
/// </summary>
public sealed record ModuleInterface(string Module, Seq<(string Name, Digest Layout)> Inputs, Seq<InterfaceExport> Exports) {
    static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x49, 0x46, 0x43, 0x01];

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Magic).Str(Module).U32(Inputs.Count);
        foreach (var (name, layout) in Inputs) {
            w.Str(name).D(layout);
        }
        w.U32(Exports.Count);
        foreach (var e in Exports) {
            w.Str(e.Name).Str(e.Signature.Text).U32(e.Parameters.Count);
            foreach (var p in e.Parameters) {
                w.Str(p);
            }
            w.Str(e.Result).U8((int)e.Effect).U8(e.Operations).U8(e.Stack);
        }
        return w.ToArray();
    }

    public Digest Hash => Digest.Of(Encode());

    public static ModuleInterface Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "PLN01", "interface");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "PLN02", "magic is not PUCKIFC version 1; this is not an interface, or it is from a newer compiler");
        r.Position = 8;
        var module = r.Str("module", "PLN99");
        var inputs = new List<(string, Digest)>();
        for (var n = r.U32("input count"); n > 0; n--) {
            inputs.Add((r.Str("input name", "PLN99"), r.D("input layout")));
        }
        var exports = new List<InterfaceExport>();
        for (var n = r.U32("export count"); n > 0; n--) {
            var (name, signature) = (r.Str("export name", "PLN99"), Signature.Parse(r.Str("export signature", "PLN99")));
            var parameters = new List<string>();
            for (var k = r.U32("parameter count"); k > 0; k--) {
                parameters.Add(r.Str("parameter type", "PLN99"));
            }
            exports.Add(new InterfaceExport(name, signature, parameters.ToArray(), r.Str("result type", "PLN99"), (Effect)r.U8("effect"), r.U8("operations"), r.U8("stack")));
        }
        r.End("PLN99");
        return new ModuleInterface(module, inputs.ToArray(), exports.ToArray());
    }

    /// <summary>The exponent of the smallest power of two at or above a cost.</summary>
    public static byte Class(ulong cost) => (byte)(cost <= 1 ? 0 : 64 - System.Numerics.BitOperations.LeadingZeroCount(cost - 1));
}
