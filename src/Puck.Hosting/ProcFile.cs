using System.Globalization;
using Puck.Abstractions.Memory;

namespace Puck.Hosting;

// Proc files report length zero. Read forward across short reads, borrowing each row until the next read.
// Small files fit on the caller's stack. A long row (such as a mapped pathname) grows the same pooled buffer
// used for a mapping walk, without losing the part of the row that straddles a read.
internal ref struct ProcFile {
    private readonly FileStream m_stream;
    private Span<byte> m_buffer;
    private byte[]? m_rented;
    private int m_start, m_end;
    private bool m_eof;

    public ProcFile(string path, Span<byte> buffer = default) {
        m_stream = new FileStream(path: path, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.ReadWrite, bufferSize: 1);
        m_buffer = buffer;
    }
    public void Dispose() {
        if (m_rented is { } rented) { RentedArrays.Return(array: rented); }
        m_stream.Dispose();
    }
    public bool Read(out ReadOnlySpan<byte> row, byte delimiter = (byte)'\n') {
        while (true) {
            var remaining = m_buffer[m_start..m_end];
            var at = remaining.IndexOf(value: delimiter);

            if (at >= 0) {
                row = remaining[..at];
                m_start += (at + 1);
                return true;
            }
            if (m_eof) {
                row = remaining;
                m_start = m_end;
                return !row.IsEmpty;
            }
            if (remaining.Length == m_buffer.Length) {
                var grown = RentedArrays.Rent<byte>(minimumLength: (m_buffer.IsEmpty ? RentedArrays.MaxPooledBytes : checked(m_buffer.Length * 2)));

                remaining.CopyTo(destination: grown);
                if (m_rented is { } rented) { RentedArrays.Return(array: rented); }
                m_buffer = m_rented = grown;
            } else if (m_start != 0) {
                remaining.CopyTo(destination: m_buffer);
            }
            m_start = 0;
            m_end = remaining.Length;
            var count = m_stream.Read(buffer: m_buffer[m_end..]);

            m_end += count;
            m_eof = (count == 0);
        }
    }
    public static ReadOnlySpan<byte> Field(ref ReadOnlySpan<byte> row) {
        row = row.TrimStart(trimElements: " \t"u8);
        var end = row.IndexOfAny((byte)' ', (byte)'\t');
        var field = ((end < 0) ? row : row[..end]);

        row = row[field.Length..];
        return field;
    }
    public static bool TryBytes(ReadOnlySpan<byte> row, out long bytes) {
        var parsed = long.TryParse(utf8Text: Field(ref row), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var kibibytes);

        bytes = (kibibytes * 1024L);
        return parsed;
    }
}
