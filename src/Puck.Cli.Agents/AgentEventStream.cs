using System.Buffers;
using System.Text;

namespace Puck.Cli.Agents;

/// <summary>
/// Reads a turn's event stream from where a reading left off: the complete lines after a byte offset, folded into the
/// reading one at a time, so a reader resuming from the supervisor's summary reads only what arrived since. A last line
/// still being written (no <c>'\n'</c> yet) is left for the next read. Lines are split on bytes, which is safe in UTF-8:
/// <c>'\n'</c> never occurs inside a multi-byte character.
/// </summary>
public static class AgentEventStream {
    private const int ChunkBytes = 64 * 1024;

    /// <summary>Folds the stream's complete lines after <paramref name="through"/> into <paramref name="reading"/>.</summary>
    /// <param name="cli">The CLI that wrote the stream.</param>
    /// <param name="path">The stream.</param>
    /// <param name="reading">The reading of the stream's first <paramref name="through"/> bytes.</param>
    /// <param name="through">How many bytes <paramref name="reading"/> folds.</param>
    /// <returns>The reading of every complete line, and how many bytes it folds.</returns>
    public static (AgentTurnReading Reading, long Through) Fold(AgentCli cli, string path, AgentTurnReading reading, long through) {
        FileStream stream;

        try {
            stream = new FileStream(access: FileAccess.Read, bufferSize: 0, mode: FileMode.Open, options: FileOptions.SequentialScan, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
        } catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) {
            return (reading, through);
        }
        using (stream) {
            if (stream.Length <= through) { return (reading, through); }
            stream.Position = through;
            var chunk = ArrayPool<byte>.Shared.Rent(minimumLength: ChunkBytes);
            // The start of a line that runs past the chunk it began in.
            var partial = new ArrayBufferWriter<byte>();

            try {
                for (var read = stream.Read(buffer: chunk, offset: 0, count: chunk.Length); read > 0; read = stream.Read(buffer: chunk, offset: 0, count: chunk.Length)) {
                    ReadOnlySpan<byte> rest = chunk.AsSpan(start: 0, length: read);

                    for (var end = rest.IndexOf(value: (byte)'\n'); end >= 0; end = rest.IndexOf(value: (byte)'\n')) {
                        var line = rest[..end];

                        if (partial.WrittenCount > 0) {
                            partial.Write(value: line);
                            line = partial.WrittenSpan;
                        }
                        reading = cli.Fold(line: line.TrimEnd(trimElement: (byte)'\r'), reading: reading);
                        through += (partial.WrittenCount > 0) ? (partial.WrittenCount + 1) : (end + 1);
                        partial.ResetWrittenCount();
                        rest = rest[(end + 1)..];
                    }
                    partial.Write(value: rest);
                }
            } finally {
                ArrayPool<byte>.Shared.Return(array: chunk);
            }
            return (reading, through);
        }
    }
    /// <summary>The last few non-empty lines of a log, joined and clipped, read from its end so a long log costs no more
    /// than a short one; <see langword="null"/> when it is missing or holds none.</summary>
    /// <param name="path">The log.</param>
    /// <param name="lines">The most lines.</param>
    /// <param name="length">The most characters.</param>
    /// <returns>The lines, joined by <c> | </c>.</returns>
    public static string? Tail(string path, int lines = 3, int length = 400) {
        byte[] bytes;
        long start;
        var total = 0;

        try {
            using var stream = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
            var streamLength = stream.Length;

            start = Math.Max(val1: 0L, val2: (streamLength - ChunkBytes));
            var count = (int)(streamLength - start);

            if (count == 0) { return null; }
            stream.Position = start;
            bytes = new byte[count];
            while (total < count) {
                var read = stream.Read(buffer: bytes, offset: total, count: (count - total));

                if (read == 0) { break; }
                total += read;
            }
        } catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) {
            return null;
        }
        ReadOnlySpan<byte> slice = bytes.AsSpan(start: 0, length: total);

        if ((start > 0) && (slice.IndexOf(value: (byte)'\n') is var newline and >= 0)) { slice = slice[(newline + 1)..]; }
        var kept = Encoding.UTF8.GetString(bytes: slice)
            .Split(separator: '\n', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .TakeLast(count: lines)
            .ToArray();

        return ((kept.Length == 0) ? null : AgentCli.Clip(length: length, text: string.Join(separator: " | ", values: kept)));
    }
}
