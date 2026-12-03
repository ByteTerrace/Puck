using System.Text.Json.Serialization;
using Puck.SignedDistance;

namespace Puck.World.Authoring;

/// <summary>A style mark on the wire (<see cref="SdfShadeStyle"/>): the world's default (<c>render.styled</c>) and a palette
/// row's own (<see cref="PaletteEntryDocument.Styled"/>) are this one shape. A style marks its material styled and carries
/// no look: the banding and the ink are the material's shade program (the standard's <c>celMaterial</c> writes both),
/// and the live <c>world.styled off</c> shades every styled material continuously and uninked. Presentation only; no
/// field enters simulation state or the bake.</summary>
/// <param name="Enabled">Whether the style is on; absent is on. False on a palette row keeps that material unstyled
/// whatever the world's default is; false on <c>render.styled</c> leaves the world's default off.</param>
public sealed record ShadeStyleDocument(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Enabled = null
) {
    /// <summary>Gets whether the style is on: <see cref="Enabled"/>, or true when it is absent.</summary>
    [JsonIgnore]
    public bool IsOn => (Enabled ?? true);

    /// <summary>Returns the style's presentation mark.</summary>
    /// <returns>The style.</returns>
    public SdfShadeStyle ToStyle() => new() { Enabled = IsOn };
    /// <summary>Resolves a world's default style and the live lever; neither affects simulation state.</summary>
    /// <param name="styled">The document's <c>render.styled</c>, or <see langword="null"/> when the world authors none.</param>
    /// <param name="shown">The live lever: false suppresses every style, a material's own included; true or
    /// <see langword="null"/> shows every style as authored.</param>
    /// <returns>The world's default style: on when the document turns it on, the default <see cref="SdfShadeStyle"/> when the
    /// world authors none; <see cref="SdfShadeStyle.Suppressed"/> when <paramref name="shown"/> is false.</returns>
    public static SdfShadeStyle ResolveDefault(ShadeStyleDocument? styled, bool? shown = null) =>
        ((styled?.ToStyle() ?? default) with { Suppressed = (shown == false) });
}
