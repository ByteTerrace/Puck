namespace Puck.SdfVm;

/// <summary>
/// The glyphs a frame source's text paints draw (<see cref="Puck.SignedDistance.SdfPaint.Text"/>), slot by slot, with a
/// version for each slot that moves whenever the glyphs it draws change, so a consumer writes only the slots that moved
/// (<see cref="SdfWorldTables.SyncSurfaceTexts"/>) and a frame on which no text changed writes none.
/// </summary>
/// <remarks>Presentation only, used on the thread that produces frames.</remarks>
public interface ISdfSurfaceTexts {
    /// <summary>Gets a counter that moves whenever any slot's version moves; it equals its last value when no slot's
    /// glyphs changed.</summary>
    long Version { get; }
    /// <summary>Gets each slot's version, slot 0 first: a slot's version moves when the glyphs it draws change, is never
    /// reused for other glyphs, and is 0 for a slot that has drawn nothing yet. A slot past the span draws
    /// nothing.</summary>
    ReadOnlySpan<long> SlotVersions { get; }

    /// <summary>Brings every slot to the frame being produced: what the slots' texts read is checked, and a slot whose
    /// text or animation moved lays out and packs again, moving its version when its glyphs change.</summary>
    void Refresh();
    /// <summary>Returns the glyph quads a slot draws as of the last <see cref="Refresh"/>.</summary>
    /// <param name="slot">The surface text slot.</param>
    /// <returns>The slot's glyphs, or <see langword="null"/> for a slot that draws nothing or lies past
    /// <see cref="SlotVersions"/>.</returns>
    SdfSurfaceTextFrame? Frame(int slot);
}
