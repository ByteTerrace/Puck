using Puck.Maths;

namespace Puck.Machines;

/// <summary>Full content identity for a core's checkpoint contract, firmware, cartridge, and behavioral options.</summary>
public static class MachineCheckpointIdentity {
    /// <summary>Hashes length-delimited configuration and immutable images. The descriptor must include the
    /// core's encoding version and every option that can alter future authoritative behavior.</summary>
    /// <param name="descriptor">Invariant format and behavioral configuration identity.</param>
    /// <param name="firmware">The selected immutable firmware image.</param>
    /// <param name="cartridge">The immutable cartridge image.</param>
    /// <returns>The <see cref="IdentityKeyBuilder"/> key as lowercase hexadecimal digits.</returns>
    public static string Compute(string descriptor, ReadOnlySpan<byte> firmware, ReadOnlySpan<byte> cartridge) {
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor);

        var key = new IdentityKeyBuilder();

        key.AppendFramed(text: descriptor);
        key.AppendFramed(content: firmware);
        key.AppendFramed(content: cartridge);

        return key.Hex();
    }
}
