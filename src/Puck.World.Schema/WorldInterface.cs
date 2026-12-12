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
    /// <summary>Along a layout node's main axis only: centred at the node's gap while the children fit, and once they do
    /// not, the gap narrowed (into an overlap) so the children span the room exactly, as a hand of cards fans to the
    /// width it has.</summary>
    Spread,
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
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Template, WorldExportFacet.Binding)] string Row,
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
/// <param name="Last">How many of a collection's cells it shows, counted back from the row's last (a pile's top cards),
/// or 0 for every cell.</param>
/// <param name="Template">A text node's template, read as <see cref="WorldInterfaceTemplate"/> reads every template.</param>
/// <param name="FontSize">A text node's em, in logical units.</param>
/// <param name="Ink">A text node's colour, or a box's fill: a literal colour or a <c>state.row.key</c> reference to a
/// text cell holding one.</param>
/// <param name="Image">An image node's creation name, a template (<c>{faces[$key]}</c> picks a card's face from a
/// surface list); a node whose name fills empty draws nothing.</param>
/// <param name="Stroke">A box's outline colour, or <see langword="null"/> for none.</param>
/// <param name="StrokeWidth">A box's outline width, in logical units.</param>
/// <param name="Radius">A box's corner radius, in logical units.</param>
/// <param name="Write">A button's cell write.</param>
/// <param name="Label">The name a screen reader reads for the node, a template; a button without one reads its text
/// children, and a label that fills empty reads nothing.</param>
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Last = 0,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Template, WorldExportFacet.Binding)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Template = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float FontSize = 0f,
    [property: DocumentText("a colour or a state.row.key reference")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ink = null,
    [property: DocumentText("an image name template")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Image = null,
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
/// <summary>A named list of words a surface's templates index (<c>{names[$key]}</c>): a card's spoken name or its face's
/// creation name by the card's key.</summary>
/// <param name="Id">The list's name, unique within its surface.</param>
/// <param name="Items">The words, indexed from 0.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldInterfaceList(
    [property: DocumentText(purpose: "an interface list id")] string Id,
    [property: DocumentText(purpose: "an interface list item")] IReadOnlyList<string> Items
);
/// <summary>One interface surface: a tree a reader is shown, laid out for that reader's viewport.</summary>
/// <param name="Id">The surface's id, unique within the section; a host asks for a surface by it.</param>
/// <param name="Root">The tree's root node.</param>
/// <param name="Width">The surface's design width in logical units: a host scales the tree so this many units span its
/// viewport's width, and lays it out to the viewport's height at that scale.</param>
/// <param name="Lists">The lists the surface's templates index (default none).</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldInterfaceSurface(
    [property: DocumentText(purpose: "an interface surface id")] string Id,
    WorldInterfaceNode Root,
    float Width = 360f,
    IReadOnlyList<WorldInterfaceList>? Lists = null
) {
    private readonly IReadOnlyList<WorldInterfaceList> m_lists = (Lists ?? []);

    /// <summary>Gets the surface's lists, coalesced in the accessor as <see cref="WorldHudPanel.Elements"/> is.</summary>
    public IReadOnlyList<WorldInterfaceList> Lists {
        get => m_lists;
        init => m_lists = (value ?? []);
    }
}
/// <summary>How an interface template reads. A template is literal text with placeholders in braces, <c>{{</c> and
/// <c>}}</c> standing for a brace. A placeholder is <c>{state.row.key}</c> (a cell its reader may read, empty where it
/// may not), <c>{count.row}</c> (the cells its reader is shown in a row, backs included), a collection's binding
/// (<c>{$key}</c>, <c>{$value}</c>, <c>{$index}</c>, <c>{$count}</c> or <c>{$hidden}</c>, from the nearest collection),
/// or <c>{list[index]}</c>, a surface list's word at an index that is a binding or a whole number, empty past its end.
/// The validator and every runtime read placeholders through this one parser.</summary>
public static class WorldInterfaceTemplate {
    /// <summary>The prefix of a cell placeholder.</summary>
    public const string StatePrefix = "state.";
    /// <summary>The prefix of a count placeholder.</summary>
    public const string CountPrefix = "count.";

    /// <summary>The bindings a collection gives its instances.</summary>
    public static IReadOnlySet<string> Bindings { get; } = new HashSet<string>(collection: ["$key", "$value", "$index", "$count", "$hidden"], comparer: StringComparer.Ordinal);

    /// <summary>Splits a template into its parts in order: each a run of literal text, or a placeholder's name.</summary>
    /// <param name="template">The template.</param>
    /// <returns>The parts; an unclosed brace and the text after it read as literal.</returns>
    public static IEnumerable<(bool Placeholder, string Text)> Parts(string template) {
        ArgumentNullException.ThrowIfNull(argument: template);

        var literal = new System.Text.StringBuilder();

        for (var index = 0; (index < template.Length); index++) {
            var character = template[index];

            if ((character is '{' or '}') && ((index + 1) < template.Length) && (template[index + 1] == character)) {
                literal.Append(value: character);
                index++;

                continue;
            }

            var end = ((character == '{') ? template.IndexOf(value: '}', startIndex: index) : -1);

            if (end < 0) {
                literal.Append(value: character);

                continue;
            }
            if (literal.Length > 0) {
                yield return (false, literal.ToString());

                literal.Clear();
            }

            yield return (true, template[(index + 1)..end]);

            index = end;
        }

        if (literal.Length > 0) {
            yield return (false, literal.ToString());
        }
    }
    /// <summary>Reads a placeholder as a list lookup, <c>list[index]</c>.</summary>
    /// <param name="placeholder">The placeholder's name.</param>
    /// <param name="list">The list's name.</param>
    /// <param name="index">The index: a binding or a whole number's spelling.</param>
    /// <returns>Whether the placeholder is a list lookup.</returns>
    public static bool TryList(string placeholder, out string list, out string index) {
        ArgumentNullException.ThrowIfNull(argument: placeholder);

        var open = placeholder.IndexOf(value: '[');

        if ((open > 0) && placeholder.EndsWith(value: ']')) {
            list = placeholder[..open];
            index = placeholder[(open + 1)..^1];

            return true;
        }

        list = string.Empty;
        index = string.Empty;

        return false;
    }
    /// <summary>Splits a cell reference (<c>row.key</c>, or a bare <c>row</c>) into its row and key.</summary>
    /// <param name="reference">The reference, without its prefix.</param>
    /// <returns>The row, and the key or <see langword="null"/>.</returns>
    public static (string Row, string? Key) SplitReference(string reference) {
        ArgumentNullException.ThrowIfNull(argument: reference);

        var dot = reference.IndexOf(value: '.');

        return ((dot < 0) ? (reference, null) : (reference[..dot], reference[(dot + 1)..]));
    }
}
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
    /// <summary>The most lists one surface holds.</summary>
    public const int MaxLists = 16;
    /// <summary>The most words one list holds.</summary>
    public const int MaxListItems = 1024;
}
