using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.World;

/// <summary>What a <see cref="WorldInterfaceNode"/> is: how it lays its children out, or what it draws.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldInterfaceNodeKind>))]
public enum WorldInterfaceNodeKind {
    /// <summary>Lays its children out top to bottom.</summary>
    Column,
    /// <summary>Lays its children out left to right.</summary>
    Row,
    /// <summary>Lays its children over one another, each filling its rectangle.</summary>
    Stack,
    /// <summary>Repeats its one child for every cell of a row its reader reads, laid out as a row or a column.</summary>
    Collection,
    /// <summary>Draws a line of text from a template.</summary>
    Text,
    /// <summary>Draws a creation's image, named from a table by a bound index.</summary>
    Image,
    /// <summary>Fills, rounds and outlines its rectangle, behind its children.</summary>
    Box,
    /// <summary>Lays its children over one another and dispatches a cell write when its reader taps it.</summary>
    Button,
}
/// <summary>How a node takes up its parent's main axis or its cross axis.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldInterfaceSizing>))]
public enum WorldInterfaceSizing {
    /// <summary>As much as its content needs.</summary>
    Fit,
    /// <summary>A share of the room its siblings leave, by weight; across the axis, all of it.</summary>
    Fill,
    /// <summary>An authored length, in the surface's logical units.</summary>
    Fixed,
}
/// <summary>Where a parent places its children along an axis when they leave room over.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldInterfaceAlignment>))]
public enum WorldInterfaceAlignment {
    /// <summary>At the axis's start (the left or the top).</summary>
    Start,
    /// <summary>Centred.</summary>
    Center,
    /// <summary>At the axis's end (the right or the bottom).</summary>
    End,
}
/// <summary>One axis's size of a node: how it is sized, and its length or weight.</summary>
/// <param name="Sizing">How the node takes up the axis.</param>
/// <param name="Value">The length in logical units for <see cref="WorldInterfaceSizing.Fixed"/>, which requires it; the
/// weight for <see cref="WorldInterfaceSizing.Fill"/>, 1 when absent; refused for
/// <see cref="WorldInterfaceSizing.Fit"/>.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public readonly record struct WorldInterfaceSize(
    WorldInterfaceSizing Sizing,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Value = null
) {
    /// <summary>Gets a fill node's weight: its authored value, or 1.</summary>
    [JsonIgnore]
    public float Weight => (Value ?? 1f);
}
/// <summary>The cell write a <see cref="WorldInterfaceNodeKind.Button"/> dispatches when its reader taps it, the write a
/// seat makes from the console: each member a template its bindings fill (<c>{$key}</c>, <c>{state.row.key}</c>).</summary>
/// <param name="Row">The row's name.</param>
/// <param name="Key">The cell's key.</param>
/// <param name="Value">The value, in the row's console spelling.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldInterfaceWrite(
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Template)] string Row,
    [property: DocumentText("a cell key template")] string Key,
    [property: DocumentText("a cell value template")] string Value
);
/// <summary>One node of an interface surface's tree. Which members a node reads follows its <see cref="Kind"/>, and a
/// member its kind does not read is refused, so one record carries every kind.</summary>
/// <param name="Id">The node's id, unique among its siblings: a node's instance id is the path of ids from its surface's
/// root, a collection's instance adding its cell's key, or a back's place.</param>
/// <param name="Kind">What the node is.</param>
/// <param name="Children">A layout node's or a button's children in order, or a collection's one repeated child.</param>
/// <param name="Width">The node's width, or <see langword="null"/> to fit its content.</param>
/// <param name="Height">The node's height, or <see langword="null"/> to fit its content.</param>
/// <param name="Padding">The room inside the node's edges before its children, in logical units.</param>
/// <param name="Gap">The room between consecutive children along the main axis, in logical units; negative overlaps
/// them, as a fanned hand does.</param>
/// <param name="Justify">Where the children sit along the main axis when they leave room over.</param>
/// <param name="Align">Where each child sits across the axis when it does not fill it.</param>
/// <param name="Across">Whether a collection lays its instances out left to right (<see langword="true"/>) or top to
/// bottom.</param>
/// <param name="Row">The row a collection repeats its child over, as its reader reads it.</param>
/// <param name="Template">A text node's template: literal text with <c>{state.row.key}</c> (a cell its reader may read),
/// <c>{count.row}</c> (the cells its reader is shown in a row, backs included) and <c>{$name}</c> (a collection's
/// <c>$key</c>, <c>$value</c>, <c>$index</c>, <c>$count</c> and <c>$hidden</c>) placeholders.</param>
/// <param name="FontSize">A text node's em, in logical units.</param>
/// <param name="Ink">A text node's colour, or a box's fill: a literal colour or a <c>state.row.key</c> reference to a
/// text cell holding one.</param>
/// <param name="Images">An image node's table of creation names, indexed by <see cref="Index"/>.</param>
/// <param name="Index">An image node's index into <see cref="Images"/>, a template its bindings fill.</param>
/// <param name="Stroke">A box's outline colour, or <see langword="null"/> for none.</param>
/// <param name="StrokeWidth">A box's outline width, in logical units.</param>
/// <param name="Radius">A box's corner radius, in logical units.</param>
/// <param name="Write">A button's cell write.</param>
/// <param name="Label">The name a screen reader reads for the node, a template; a button without one reads its text
/// children.</param>
/// <param name="When">The condition the node shows under, or <see langword="null"/> for always.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldInterfaceNode(
    [property: DocumentText(purpose: "an interface node id")] string Id,
    WorldInterfaceNodeKind Kind,
    IReadOnlyList<WorldInterfaceNode>? Children = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldInterfaceSize? Width = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldInterfaceSize? Height = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Padding = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Gap = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldInterfaceAlignment Justify = WorldInterfaceAlignment.Start,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldInterfaceAlignment Align = WorldInterfaceAlignment.Start,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Across = false,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Row = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Template, WorldExportFacet.Binding)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Template = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float FontSize = 0f,
    [property: DocumentText("a colour or a state.row.key reference")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ink = null,
    [property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Images = null,
    [property: DocumentText("an image index template")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Index = null,
    [property: DocumentText("a colour")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Stroke = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float StrokeWidth = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Radius = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldInterfaceWrite? Write = null,
    [property: DocumentText("a screen reader label template")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementResponseCondition? When = null
) {
    private readonly IReadOnlyList<WorldInterfaceNode> m_children = (Children ?? []);

    /// <summary>Gets the node's children. Absent and empty read alike, coalesced here as
    /// <see cref="WorldHudPanel.Elements"/> is.</summary>
    public IReadOnlyList<WorldInterfaceNode> Children {
        get => m_children;
        init => m_children = (value ?? []);
    }
}
/// <summary>One interface surface: a tree a reader is shown, laid out for that reader's viewport.</summary>
/// <param name="Id">The surface's id, unique within the section; a host asks for a surface by it.</param>
/// <param name="Root">The tree's root node.</param>
/// <param name="Width">The surface's design width in logical units: a host scales the tree so this many units span its
/// viewport's width, and lays it out to the viewport's height at that scale.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldInterfaceSurface(
    [property: DocumentText(purpose: "an interface surface id")] string Id,
    WorldInterfaceNode Root,
    float Width = 360f
);
/// <summary>The <c>interface</c> document section: the surfaces a world shows its readers as retained UI trees, each laid
/// out by the host that shows it (a page in a browser tab, a phone, the engine's own window). A document that authors
/// none has no surfaces.</summary>
/// <param name="Surfaces">The authored surfaces (default empty).</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldInterfaceSection(IReadOnlyList<WorldInterfaceSurface>? Surfaces = null) {
    private readonly IReadOnlyList<WorldInterfaceSurface> m_surfaces = (Surfaces ?? []);

    /// <summary>Gets the inert absence: no surfaces.</summary>
    public static WorldInterfaceSection Absent { get; } = new();
    /// <summary>Gets the authored surfaces, coalesced in the accessor as <see cref="WorldHudPanel.Elements"/> is.</summary>
    public IReadOnlyList<WorldInterfaceSurface> Surfaces {
        get => m_surfaces;
        init => m_surfaces = (value ?? []);
    }
}
/// <summary>The document contract's interface ceilings, read by <see cref="WorldDefinitionValidator"/>.</summary>
public static class WorldInterfaceCapacity {
    /// <summary>The most surfaces one document authors.</summary>
    public const int MaxSurfaces = 16;
    /// <summary>The most authored nodes one surface's tree holds, a collection's child counted once.</summary>
    public const int MaxNodesPerSurface = 512;
    /// <summary>The deepest a surface's tree nests.</summary>
    public const int MaxDepth = 24;
}
