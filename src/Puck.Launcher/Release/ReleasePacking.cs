using System.IO.Compression;

namespace Puck.Launcher.Release;

/// <summary>The one compression a channel's objects travel in (<see cref="ReleasePayloadFile.Packed"/>).</summary>
public static class ReleasePacking {
    // High enough that a step further costs minutes for a percent or two on the engine's image.
    private const int Quality = 9;

    /// <summary>Compresses a payload file.</summary>
    /// <param name="content">The file's bytes.</param>
    /// <returns>The compressed object.</returns>
    public static byte[] Pack(ReadOnlySpan<byte> content) {
        using var packed = new MemoryStream();

        using (var brotli = new BrotliStream(compressionOptions: new BrotliCompressionOptions { Quality = Quality }, leaveOpen: true, stream: packed)) { brotli.Write(buffer: content); }
        return packed.ToArray();
    }
    /// <summary>Unpacks a compressed object, which must hold exactly the size the signed manifest declares.</summary>
    /// <param name="packed">The compressed object.</param>
    /// <param name="size">The file's declared size; nothing past it is unpacked.</param>
    /// <returns>The file's bytes, or <see langword="null"/> when the object holds another size or is no such object.</returns>
    public static byte[]? Unpack(byte[] packed, long size) {
        ArgumentNullException.ThrowIfNull(argument: packed);
        if ((size < 0) || (size > Array.MaxLength)) { return null; }
        var content = new byte[size];

        try {
            using var source = new MemoryStream(buffer: packed, writable: false);
            using var brotli = new BrotliStream(mode: CompressionMode.Decompress, stream: source);

            return (((brotli.ReadAtLeast(buffer: content, minimumBytes: content.Length, throwOnEndOfStream: false) == content.Length) && (brotli.ReadByte() < 0)) ? content : null);
        } catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException) {
            return null;
        }
    }
}
