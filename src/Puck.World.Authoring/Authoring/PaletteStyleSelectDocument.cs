using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;
using Puck.Abstractions.Collections;
using Puck.Assets.Documents;

namespace Puck.World.Authoring;

/// <summary>A palette slot's look chosen live by a state cell (<see cref="PaletteEntryDocument.StyleSelect"/>): the cell's
/// whole-number value, an enum member's ordinal or an integer, names the case the slot shades with, so a command that
/// writes the cell swaps the slot's look as a binding layout or a camera case is swapped. A value with no case shades the
/// slot with its own <see cref="PaletteEntryDocument.Styled"/> and <see cref="PaletteEntryDocument.Shade"/>. Every case's
/// program is declared by the document, so it is compiled and specialized before a swap; a swap changes only the
/// material's style rows and program reference, never its geometry, so it bakes nothing. Presentation only.</summary>
/// <param name="State">The <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding naming the cell.</param>
/// <param name="Cases">The looks, the first for the value zero (<see cref="PaletteStyleCaseDocument"/>).</param>
public sealed record PaletteStyleSelectDocument(
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Binding, WorldExportFacet.Binding)] string State,
    IReadOnlyList<PaletteStyleCaseDocument> Cases
) {
    /// <summary>Gets the looks, the first for the value zero (<see cref="PaletteStyleCaseDocument"/>). The list is owned.</summary>
    public IReadOnlyList<PaletteStyleCaseDocument> Cases { get => field; init => field = OwnedLists.Freeze(items: value)!; } = OwnedLists.Freeze(items: Cases)!;
    /// <summary>Returns the case a cell's value names.</summary>
    /// <param name="value">The cell's value, or <see langword="null"/> when the cell holds none.</param>
    /// <returns>The case, or <see langword="null"/> when the value names none.</returns>
    public PaletteStyleCaseDocument? CaseOf(long? value) => (((value is { } index) && (index >= 0) && (index < Cases.Count)) ? Cases[(int)index] : null);
    /// <summary>Lists what a document refuses in the selection, each named under <paramref name="path"/>.</summary>
    /// <param name="path">The selection's document path, such as <c>palette[2].styleSelect</c>.</param>
    /// <returns>One message per refusal; empty when the selection is admissible.</returns>
    public IEnumerable<string> Refusals(string path) {
        if (!DocumentIdentifier.IsCellReference(value: State)) {
            yield return $"{path}.state must be a state.<row>[.<key>] binding";
        }
        if ((Cases is null) || (Cases.Count == 0)) {
            yield return $"{path}.cases must name at least one look";
        }
    }
}

/// <summary>One look a <see cref="PaletteStyleSelectDocument"/> chooses: the slot's shade style and its shade program while
/// the case is selected. A case that leaves either out shades the slot without it: no style of its own (the world's
/// default style) and no program of its own (the world's <c>render.shade</c>).</summary>
/// <param name="Styled">The case's style (<see cref="ShadeStyleDocument"/>), or <see langword="null"/> for none.</param>
/// <param name="Shade">The case's program, or <see langword="null"/> for none.</param>
public sealed record PaletteStyleCaseDocument(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShadeStyleDocument? Styled = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShadeReference? Shade = null
);
