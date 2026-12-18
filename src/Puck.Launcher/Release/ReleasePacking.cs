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
    /// <summary>Unpacks a compressed object from one stream into another a piece at a time, so neither is ever held whole:
    /// the engine's image alone unpacks to hundreds of megabytes.</summary>
    /// <param name="packed">The compressed object, read from its position.</param>
    /// <param name="destination">Where the file's bytes are written.</param>
    /// <param name="size">The file's declared size; nothing past it is unpacked.</param>
    /// <returns>Whether the object held exactly that size.</returns>
    public static bool Unpack(Stream packed, Stream destination, long size) {
        ArgumentNullException.ThrowIfNull(argument: packed);
        ArgumentNullException.ThrowIfNull(argument: destination);
        if (size < 0) { return false; }
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(minimumLength: (1 << 20));

        try {
            using var brotli = new BrotliStream(leaveOpen: true, mode: CompressionMode.Decompress, stream: packed);

            for (var left = size; (left > 0);) {
                var read = brotli.Read(buffer: buffer, count: ((int)Math.Min(val1: buffer.Length, val2: left)), offset: 0);

                if (read == 0) { return false; }
                destination.Write(buffer: buffer, count: read, offset: 0);
                left -= read;
            }
            return (brotli.ReadByte() < 0);
        } catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException) {
            return false;
        } finally {
            System.Buffers.ArrayPool<byte>.Shared.Return(array: buffer);
        }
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
