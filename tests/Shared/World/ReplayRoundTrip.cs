namespace Puck.World.Testing;

/// <summary>Encodes a replay recording to its <c>.puckreplay</c> bytes and reads it back.</summary>
internal static class ReplayRoundTrip {
    /// <summary>Writes <paramref name="recording"/> to a buffer and decodes it again.</summary>
    /// <param name="recording">The recording to encode.</param>
    /// <returns>The decoded recording.</returns>
    public static WorldReplaySnapshot Through(WorldReplaySnapshot recording) {
        using var buffer = new MemoryStream();

        WorldReplaySnapshot.Write(
            recording: recording,
            stream: buffer
        );
        buffer.Position = 0L;

        return WorldReplaySnapshot.Read(stream: buffer);
    }
}
