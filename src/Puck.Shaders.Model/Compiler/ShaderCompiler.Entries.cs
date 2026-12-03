using Puck.Confinement;
using Puck.Maths;


namespace Puck.Shaders;

public sealed partial class ShaderCompiler {
    /// <summary>The bytes a cache entry holds ahead of its bytecode: the input key's 32 bytes, then the bytecode's
    /// identity key (<see cref="IdentityKeyBuilder"/>, a damage check, not a trust boundary). One atomic file binds them to
    /// the bytecode, so neither a partial write nor a damaged or misnamed entry can be promoted into a freshly signed
    /// publication sidecar.</summary>
    public const int CacheHeaderBytes = (32 + IdentityKeyBuilder.SizeInBytes);
    // The entry layout, which every key names (KeyOf). An entry laid out another way must be named another way, so a
    // compiler on another commit sharing the cache never reads it as bytecode: change this text with the layout.
    private const string CacheEntryLayout = "entry: key (32 bytes), bytecode identity key (16 bytes), bytecode";

    /// <summary>Writes the identity key a cache entry holds for its bytecode, after the input key
    /// (<see cref="CacheHeaderBytes"/>).</summary>
    /// <param name="bytecode">The bytecode.</param>
    /// <param name="destination">The <see cref="IdentityKeyBuilder.SizeInBytes"/> bytes the key is written to.</param>
    public static void WriteBytecodeKey(ReadOnlySpan<byte> bytecode, Span<byte> destination) {
        var key = new IdentityKeyBuilder();

        key.Append(content: bytecode);
        key.KeyTo(destination: destination);
    }

    // An entry's bytecode, or null when it is absent, unreadable or fails its key or digest. A verified entry is stamped as
    // used now, so a prune keeps it; every hit, and every publication a valid entry already holds, comes through here.
    private static byte[]? TryRead(string path) {
        try {
            var entry = AtomicFile.ReadAllBytes(path: path);

            if (entry.Length <= CacheHeaderBytes) {
                return null;
            }

            Span<byte> expected = stackalloc byte[IdentityKeyBuilder.SizeInBytes];

            WriteBytecodeKey(bytecode: entry.AsSpan(start: CacheHeaderBytes), destination: expected);

            if (!entry.AsSpan(length: 32, start: 0).SequenceEqual(other: Convert.FromHexString(s: Path.GetFileNameWithoutExtension(path: path))) ||
                !entry.AsSpan(length: IdentityKeyBuilder.SizeInBytes, start: 32).SequenceEqual(other: expected)) {
                return null;
            }

            Stamp(path: path);

            return entry[CacheHeaderBytes..];
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
    }
    // Publishes an entry under its name. A valid entry is never replaced: entries are addressed by content, so a peer that
    // published the name first holds the same bytes, and replacing it would take the name away from a reader in another
    // process for the length of the rename. Only an entry that fails its key or digest is replaced, atomically.
    private static void PublishCached(string path, byte[] bytes) {
        if (TryRead(path: path) is not null) {
            return;
        }

        var entry = new byte[(CacheHeaderBytes + bytes.Length)];

        Convert.FromHexString(s: Path.GetFileNameWithoutExtension(path: path)).CopyTo(array: entry, index: 0);
        WriteBytecodeKey(bytecode: bytes, destination: entry.AsSpan(length: IdentityKeyBuilder.SizeInBytes, start: 32));
        bytes.CopyTo(array: entry, index: CacheHeaderBytes);

        // Published without replacing, so a peer that published the name first keeps it.
        using (var staged = AtomicFile.StageAllBytes(bytes: entry, path: path)) {
            try {
                staged.Commit(overwrite: false);

                return;
            } catch (IOException) when (File.Exists(path: path)) {
                // A peer published the name first, or a damaged entry holds it.
            }
        }
        if (TryRead(path: path) is not null) {
            return;
        }
        try {
            AtomicFile.WriteAllBytes(bytes: entry, path: path);
        } catch (Exception exception) when (((exception is IOException or UnauthorizedAccessException) && (TryRead(path: path) is not null))) { }
    }
}
