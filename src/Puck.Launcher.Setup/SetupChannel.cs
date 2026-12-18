using System.Buffers.Binary;
using System.Text.Json;

namespace Puck.Launcher.Setup;

/// <summary>The channel an installer was handed out for, carried at the end of its own file, so a person who downloads one
/// file and opens it installs from where they got it. The official installer carries none and installs the official release.
/// The channel names its root key like the command line does, and is trusted as far as that: whoever can change the end of
/// the file can change the rest of it.</summary>
/// <param name="Address">The channel tree's address.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Trust">The fingerprint of its root key.</param>
/// <param name="Test">Whether it is a test channel.</param>
public sealed record SetupChannel(string Address, string Channel, string Trust, bool Test) {
    // The bundle an executable carries is found from a place inside the program, so bytes after its end change nothing.
    private static ReadOnlySpan<byte> Magic => "PUCK-SETUP-CHANNEL-1"u8;

    private const int MaximumBytes = 4096;

    /// <summary>Returns the bytes that make an installer one for this channel, to stand after its last byte.</summary>
    /// <returns>The bytes.</returns>
    public byte[] ToTrailer() {
        var text = JsonSerializer.SerializeToUtf8Bytes(options: JsonSerializerOptions.Web, value: this);
        var trailer = new byte[((text.Length + sizeof(int)) + Magic.Length)];

        text.CopyTo(array: trailer, index: 0);
        BinaryPrimitives.WriteInt32LittleEndian(destination: trailer.AsSpan(start: text.Length), value: text.Length);
        Magic.CopyTo(destination: trailer.AsSpan(start: (text.Length + sizeof(int))));
        return trailer;
    }
    /// <summary>Reads the channel an installer file carries.</summary>
    /// <param name="path">The installer, such as this process's own.</param>
    /// <returns>The channel, or <see langword="null"/> when the file carries none.</returns>
    public static SetupChannel? Read(string? path) {
        if (path is null) { return null; }
        try {
            using var file = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
            var tail = new byte[(sizeof(int) + Magic.Length)];

            if (file.Length < tail.Length) { return null; }
            file.Position = (file.Length - tail.Length);
            file.ReadExactly(buffer: tail);

            var size = BinaryPrimitives.ReadInt32LittleEndian(source: tail);

            if (!tail.AsSpan(start: sizeof(int)).SequenceEqual(other: Magic) || (size is <= 0 or > MaximumBytes) || ((file.Length - tail.Length) < size)) { return null; }

            var text = new byte[size];

            file.Position = ((file.Length - tail.Length) - size);
            file.ReadExactly(buffer: text);
            return JsonSerializer.Deserialize<SetupChannel>(options: JsonSerializerOptions.Web, utf8Json: text);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) {
            return null;
        }
    }
}
