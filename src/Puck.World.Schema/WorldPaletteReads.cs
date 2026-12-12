using Puck.World.Authoring;

namespace Puck.World;

/// <summary>What a reader of a creation palette's state reads (<see cref="WorldPaletteReads"/>) does with each read.</summary>
public interface IWorldPaletteReader {
    /// <summary>Reads one state cell the palette binds.</summary>
    /// <param name="binding">The cell.</param>
    /// <param name="number">Whether the cell is read as a number (an ink's choice, a style's selection, a text
    /// placeholder) rather than as a colour.</param>
    void Read(StateBinding binding, bool number);
    /// <summary>Reads one paint of a slot or an attachment, whose cells <see cref="WorldPaletteReads.ReadPaint"/> names:
    /// a reader that resolves a paint reading a placement's instance at each instance showing its creation defers it
    /// here.</summary>
    /// <param name="paint">The paint.</param>
    void Paint(PalettePaintDocument paint);
}
/// <summary>
/// The state cells a creation's palette reads: the palette part of the presentation manifest's walk
/// (<see cref="Puck.World.Client.WorldPresentationManifest"/>), whose reads are also the scene's read set
/// (<see cref="WorldSceneInputs"/>). A slot reads its colour, fill and bleed and its style selection; a creation's named
/// colour, a radial stop, a surface and a glass's scatter read their colour; and each paint of a slot or an attachment
/// reads its colour, or with inks its ink cell, its repeat's tone, and every placeholder of its text's template and
/// scroll.
/// </summary>
public static class WorldPaletteReads {
    /// <summary>Gets the palette values whose members bind state, the surfaces a document walk reaches them by.</summary>
    public static IReadOnlyList<Type> Surfaces { get; } = [
        typeof(PaletteEntryDocument),
        typeof(PaletteAttachDocument),
        typeof(CreationColorDocument),
        typeof(PaletteRadialStopDocument),
        typeof(PaletteSurfaceDocument),
        typeof(PaletteGlassDocument),
    ];

    /// <summary>Reads the cells one palette value binds, handing each of its paints to the reader whole.</summary>
    /// <typeparam name="TReader">The reader's type.</typeparam>
    /// <param name="value">The value: one of <see cref="Surfaces"/>, or anything else, which reads nothing.</param>
    /// <param name="reader">The reader.</param>
    /// <param name="palette">Whether the value was a palette value.</param>
    /// <returns>Whether a walk continues into the value's members: a slot's weathering and inset surfaces, and an
    /// attachment's defined slot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> or <paramref name="reader"/> is
    /// <see langword="null"/>.</exception>
    public static bool Collect<TReader>(object value, TReader reader, out bool palette) where TReader : IWorldPaletteReader {
        ArgumentNullException.ThrowIfNull(argument: value);
        ArgumentNullException.ThrowIfNull(argument: reader);

        palette = true;
        switch (value) {
            case PaletteEntryDocument entry:
                Color(reader: reader, token: entry.Color);
                Color(reader: reader, token: entry.Fill);
                Color(reader: reader, token: entry.Bleed);
                if (StateBinding.Parse(token: entry.StyleSelect?.State) is { } select) { reader.Read(binding: select, number: true); }
                Paints(paints: entry.Paints, reader: reader);

                return true;
            case PaletteAttachDocument attach:
                // An attachment's paints draw on its base's slot as the slot's own do.
                Paints(paints: attach.Paints, reader: reader);

                return true;
            case CreationColorDocument named:
                Color(reader: reader, token: named.Color);

                return false;
            case PaletteRadialStopDocument stop:
                Color(reader: reader, token: stop.Color);

                return false;
            case PaletteSurfaceDocument surface:
                Color(reader: reader, token: surface.Color);

                return false;
            case PaletteGlassDocument glass:
                Color(reader: reader, token: glass.Scatter);

                return false;
            default:
                palette = false;

                return true;
        }
    }
    /// <summary>Reads the cells one paint binds as instance <paramref name="instance"/> reads them
    /// (<see cref="WorldPlacementInstances.Resolve(string, int)"/>): its colour, read as a number when it chooses from
    /// inks, and each placeholder of its text's template and scroll, read as a number.</summary>
    /// <typeparam name="TReader">The reader's type.</typeparam>
    /// <param name="paint">The paint.</param>
    /// <param name="instance">The instance the placement drawing it stands for, or -1 for none.</param>
    /// <param name="reader">The reader.</param>
    /// <exception cref="ArgumentNullException"><paramref name="paint"/> or <paramref name="reader"/> is
    /// <see langword="null"/>.</exception>
    public static void ReadPaint<TReader>(PalettePaintDocument paint, int instance, TReader reader) where TReader : IWorldPaletteReader {
        ArgumentNullException.ThrowIfNull(argument: paint);
        ArgumentNullException.ThrowIfNull(argument: reader);

        if (StateBinding.Parse(token: WorldPlacementInstances.Resolve(instance: instance, text: paint.Color)) is { } color) {
            reader.Read(binding: color, number: (paint.Inks is not null));
        }
        // A repeat's tone is a colour the paint's lattice alternates with; it reads no instance (validation refuses the
        // token there).
        Color(reader: reader, token: paint.Repeat?.Tone);
        if (paint.Text is not { } text) { return; }
        foreach (var line in (ReadOnlySpan<string?>)[text.Template, text.Scroll]) {
            if (line is null) { continue; }
            foreach (var (_, placeholder) in WorldScreenText.Placeholders(line: WorldPlacementInstances.Resolve(instance: instance, text: line))) {
                reader.Read(binding: placeholder, number: true);
            }
        }
    }

    private static void Color<TReader>(TReader reader, string? token) where TReader : IWorldPaletteReader {
        if (StateBinding.Parse(token: token) is { } binding) { reader.Read(binding: binding, number: false); }
    }
    private static void Paints<TReader>(IReadOnlyList<PalettePaintDocument>? paints, TReader reader) where TReader : IWorldPaletteReader {
        foreach (var paint in (paints ?? [])) {
            if (paint is not null) { reader.Paint(paint: paint); }
        }
    }
}
