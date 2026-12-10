using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.World.Interface;

/// <summary>What one paint command draws.</summary>
[JsonConverter(typeof(StrictEnumConverter<InterfacePaintKind>))]
public enum InterfacePaintKind {
    /// <summary>A filled, rounded, outlined rectangle over the node's rectangle.</summary>
    Box,
    /// <summary>A run of glyphs, each at the position the surface's font placed it.</summary>
    Text,
    /// <summary>A creation's image over the node's rectangle.</summary>
    Image,
}
/// <summary>One paint command of a laid-out node, in viewport units (the host's CSS pixels).</summary>
/// <param name="Kind">What it draws.</param>
/// <param name="Fill">A box's fill colour, or <see langword="null"/> for none.</param>
/// <param name="Stroke">A box's outline colour, or <see langword="null"/> for none.</param>
/// <param name="StrokeWidth">A box's outline width.</param>
/// <param name="Radius">A box's corner radius.</param>
/// <param name="Ink">A text run's colour.</param>
/// <param name="Em">A text run's em size.</param>
/// <param name="Baseline">A text run's baseline, from the node's top.</param>
/// <param name="Glyphs">A text run's glyphs, each at its pen position from the node's left edge.</param>
/// <param name="Image">An image's creation name.</param>
public sealed record InterfacePaint(
    InterfacePaintKind Kind,
    string? Fill = null,
    string? Stroke = null,
    float StrokeWidth = 0f,
    float Radius = 0f,
    string? Ink = null,
    float Em = 0f,
    float Baseline = 0f,
    IReadOnlyList<InterfaceGlyph>? Glyphs = null,
    string? Image = null
);
/// <summary>One laid-out node a host draws and projects: its id (stable across frames for the same node, a collection's
/// instance carrying its cell's key or, for a back, its place), its rectangle in viewport units, its paint, and what a
/// screen reader and focus read of it.</summary>
/// <param name="Id">The node's instance id.</param>
/// <param name="Role">Its role: <c>button</c>, <c>text</c>, <c>img</c> or <c>group</c>.</param>
/// <param name="X">The rectangle's left edge.</param>
/// <param name="Y">The rectangle's top edge.</param>
/// <param name="Width">The rectangle's width.</param>
/// <param name="Height">The rectangle's height.</param>
/// <param name="Paint">Its paint commands, drawn in order.</param>
/// <param name="Label">The name a screen reader reads, or <see langword="null"/>.</param>
/// <param name="Enabled">Whether activating it does anything.</param>
/// <param name="FocusOrder">Its place in the focus order, or -1 when it takes no focus.</param>
public sealed record InterfaceDrawnNode(
    string Id,
    string Role,
    float X,
    float Y,
    float Width,
    float Height,
    IReadOnlyList<InterfacePaint> Paint,
    string? Label,
    bool Enabled,
    int FocusOrder
);
/// <summary>A surface laid out for one viewport: every node a host draws, in drawing order.</summary>
/// <param name="Scale">The viewport units one logical unit spans.</param>
/// <param name="Width">The viewport's width.</param>
/// <param name="Height">The viewport's height.</param>
/// <param name="Nodes">The nodes, in drawing order.</param>
public sealed record InterfaceFrame(float Scale, float Width, float Height, IReadOnlyList<InterfaceDrawnNode> Nodes);
