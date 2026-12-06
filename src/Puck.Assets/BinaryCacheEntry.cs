namespace Puck.Assets;

/// <summary>Bounds sizes read from a binary cache entry by the bytes remaining in its payload.</summary>
public static class BinaryCacheEntry {
    /// <summary>Reads a little-endian count for items that each occupy at least one byte.</summary>
    /// <param name="reader">The reader positioned at the count within a bounded payload.</param>
    /// <returns>The non-negative count.</returns>
    /// <exception cref="InvalidDataException">The count cannot fit in the remaining payload.</exception>
    public static int ReadCount(BinaryReader reader) {
        var count = reader.ReadInt32();

        if ((count < 0) || (count > (reader.BaseStream.Length - reader.BaseStream.Position))) {
            throw new InvalidDataException(message: "Invalid cache entry length.");
        }
        return count;
    }
    /// <summary>Writes text that may be absent: whether it is present, then the text when it is
    /// (<see cref="ReadOptionalText"/> reads it back).</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static void WriteOptionalText(BinaryWriter writer, string? text) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        writer.Write(value: (text is not null));
        if (text is not null) { writer.Write(value: text); }
    }
    /// <summary>Reads text <see cref="WriteOptionalText"/> wrote.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The text, or <see langword="null"/> when it was absent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    public static string? ReadOptionalText(BinaryReader reader) {
        ArgumentNullException.ThrowIfNull(argument: reader);

        return (reader.ReadBoolean() ? reader.ReadString() : null);
    }
    /// <summary>Reads a count (<see cref="ReadCount"/>) followed by that many texts.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The texts, in the order written.</returns>
    /// <exception cref="InvalidDataException">The count cannot fit in the remaining payload.</exception>
    public static string[] ReadTexts(BinaryReader reader) {
        var texts = new string[ReadCount(reader: reader)];

        for (var index = 0; (index < texts.Length); index++) { texts[index] = reader.ReadString(); }
        return texts;
    }
}
