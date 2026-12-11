using System.Globalization;
using System.Text;
using Puck.Maths;

namespace Puck.World.Interface;

/// <summary>One interface surface's runtime: the authored tree instanced against a reader's
/// <see cref="InterfaceView"/> (a collection repeating its child for each cell the reader reads, templates filled from
/// the reader's cells), laid out for a viewport, and activated by node id. It holds no state between calls, so every
/// frame and every activation reads the view it is handed, and an activation of a node the current view no longer
/// stands, or no longer enables, does nothing.</summary>
public sealed class InterfaceSurface {
    private const string StatePrefix = WorldInterfaceTemplate.StatePrefix;
    private const string CountPrefix = WorldInterfaceTemplate.CountPrefix;

    private readonly InterfaceFont m_font;
    private readonly WorldInterfaceSurface m_surface;
    private readonly Dictionary<string, IReadOnlyList<string>> m_lists;

    /// <summary>Initializes a new instance of the <see cref="InterfaceSurface"/> class.</summary>
    /// <param name="surface">The authored surface.</param>
    /// <param name="font">The font its text is measured and placed in.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public InterfaceSurface(WorldInterfaceSurface surface, InterfaceFont font) {
        ArgumentNullException.ThrowIfNull(argument: surface);
        ArgumentNullException.ThrowIfNull(argument: font);

        m_surface = surface;
        m_font = font;
        m_lists = new Dictionary<string, IReadOnlyList<string>>(comparer: StringComparer.Ordinal);

        foreach (var list in surface.Lists) {
            m_lists[list.Id] = (list.Items ?? []);
        }

        Rows = RowsOf(root: surface.Root);
    }

    /// <summary>Gets the rows the surface reads: every row a collection repeats over, a template or an ink names, or a
    /// condition compares. A host reads exactly these into the reader's view.</summary>
    public IReadOnlySet<string> Rows { get; }

    // A binding scope: a collection's instance binds its cell's key, value, place and count, and whether the reader is
    // shown only a back there; an inner scope's names shadow an outer's.
    private sealed record Scope(string Key, string Value, int Index, int Count, bool Hidden, Scope? Outer);

    private sealed class Instance(WorldInterfaceNode node, string id, Scope? scope) {
        public WorldInterfaceNode Node { get; } = node;
        public string Id { get; } = id;
        public Scope? Scope { get; } = scope;
        public List<Instance> Children { get; } = [];
        public string? Text { get; set; }
        public IReadOnlyList<InterfaceGlyph>? Glyphs { get; set; }
        public float TextWidth { get; set; }
        public string? Image { get; set; }
        public string? Ink { get; set; }
        public string? Label { get; set; }
        public WorldInterfaceWrite? Write { get; set; }
        public float MeasuredWidth { get; set; }
        public float MeasuredHeight { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
    }

    /// <summary>Lays the surface out for a viewport, as the view's reader is shown it.</summary>
    /// <param name="view">The reader's view of <see cref="Rows"/>.</param>
    /// <param name="viewportWidth">The viewport's width, in the host's units.</param>
    /// <param name="viewportHeight">The viewport's height, in the host's units.</param>
    /// <returns>The laid-out frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="view"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A viewport length is not finite and positive.</exception>
    public InterfaceFrame Lay(InterfaceView view, float viewportWidth, float viewportHeight) {
        ArgumentNullException.ThrowIfNull(argument: view);

        if (!float.IsFinite(f: viewportWidth) || (viewportWidth <= 0f)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(viewportWidth), message: "the viewport width must be finite and positive.");
        }
        if (!float.IsFinite(f: viewportHeight) || (viewportHeight <= 0f)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(viewportHeight), message: "the viewport height must be finite and positive.");
        }

        var scale = (viewportWidth / m_surface.Width);
        var root = Instantiate(node: m_surface.Root, scope: null, view: view, id: m_surface.Root.Id);
        var nodes = new List<InterfaceDrawnNode>();

        if (root is not null) {
            var width = m_surface.Width;
            var height = (viewportHeight / scale);

            Measure(instance: root);
            Arrange(instance: root, x: 0f, y: 0f, width: width, height: height);

            var focus = 0;

            Emit(focus: ref focus, instance: root, nodes: nodes, scale: scale);
        }

        return new InterfaceFrame(Height: viewportHeight, Nodes: nodes, Scale: scale, Width: viewportWidth);
    }
    /// <summary>Resolves an activation of a node as the view's reader: the write the button dispatches, filled from the
    /// current view, or <see langword="null"/> when the view no longer stands the node, it is no button, or its write
    /// does not fill.</summary>
    /// <param name="view">The reader's current view of <see cref="Rows"/>.</param>
    /// <param name="nodeId">The node's instance id, as a frame named it.</param>
    /// <returns>The filled write, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldInterfaceWrite? Activate(InterfaceView view, string nodeId) {
        ArgumentNullException.ThrowIfNull(argument: view);
        ArgumentNullException.ThrowIfNull(argument: nodeId);

        var root = Instantiate(node: m_surface.Root, scope: null, view: view, id: m_surface.Root.Id);

        return ((root is not null) && Find(instance: root, id: nodeId) is { Node.Kind: WorldInterfaceNodeKind.Button } button)
            ? button.Write
            : null;
    }

    private static Instance? Find(Instance instance, string id) {
        if (string.Equals(a: instance.Id, b: id, comparisonType: StringComparison.Ordinal)) {
            return instance;
        }

        foreach (var child in instance.Children) {
            if (Find(instance: child, id: id) is { } found) {
                return found;
            }
        }

        return null;
    }
    private static HashSet<string> RowsOf(WorldInterfaceNode root) {
        var rows = new HashSet<string>(comparer: StringComparer.Ordinal);

        Visit(node: root);

        return rows;

        void Visit(WorldInterfaceNode node) {
            if (node.Row is { } repeated) {
                rows.Add(item: repeated);
            }
            if (node.When is WorldPlacementResponseCondition.StateCondition condition) {
                rows.Add(item: condition.State);

                if (condition.ComparandState is { } comparand) {
                    rows.Add(item: comparand);
                }
            }

            foreach (var template in (ReadOnlySpan<string?>)[node.Template, node.Ink, node.Image, node.Label, node.Write?.Row, node.Write?.Key, node.Write?.Value]) {
                foreach (var reference in StateReferences(template: template)) {
                    rows.Add(item: reference.Row);
                }
            }
            foreach (var child in node.Children) {
                Visit(node: child);
            }
        }
    }
    // The `{state.row.key}` and `{count.row}` placeholders of a template, and an ink's bare `state.row.key` reference.
    private static IEnumerable<(string Row, string? Key)> StateReferences(string? template) {
        if (template is null) {
            yield break;
        }
        if (template.StartsWith(value: StatePrefix, comparisonType: StringComparison.Ordinal)) {
            yield return WorldInterfaceTemplate.SplitReference(reference: template[StatePrefix.Length..]);

            yield break;
        }

        foreach (var (placeholder, name) in WorldInterfaceTemplate.Parts(template: template)) {
            if (!placeholder) {
                continue;
            }
            if (name.StartsWith(value: StatePrefix, comparisonType: StringComparison.Ordinal)) {
                yield return WorldInterfaceTemplate.SplitReference(reference: name[StatePrefix.Length..]);
            } else if (name.StartsWith(value: CountPrefix, comparisonType: StringComparison.Ordinal)) {
                yield return (name[CountPrefix.Length..], null);
            }
        }
    }
    private static string CellText(WorldObservedCell cell, CellKind kind) => kind switch {
        CellKind.Text => (cell.Text ?? string.Empty),
        CellKind.Fixed => FixedQ4816.FromRawBits(value: cell.Value).ToString(),
        _ => cell.Value.ToString(provider: CultureInfo.InvariantCulture),
    };
    // Fills a template as WorldInterfaceTemplate reads it, from the reader's view and the nearest collection scope.
    private string Fill(string template, Scope? scope, InterfaceView view) {
        var text = new StringBuilder(capacity: template.Length);

        foreach (var (placeholder, part) in WorldInterfaceTemplate.Parts(template: template)) {
            text.Append(value: (placeholder ? Resolve(name: part, scope: scope, view: view) : part));
        }

        return text.ToString();
    }
    private string Resolve(string name, Scope? scope, InterfaceView view) {
        if (WorldInterfaceTemplate.TryList(index: out var at, list: out var listName, placeholder: name)) {
            var spelled = (at.StartsWith(value: '$') ? Resolve(name: at, scope: scope, view: view) : at);

            return (m_lists.TryGetValue(key: listName, value: out var list)
                && int.TryParse(provider: CultureInfo.InvariantCulture, result: out var entry, s: spelled, style: NumberStyles.None)
                && (entry < list.Count))
                ? list[entry]
                : string.Empty;
        }
        if (name.StartsWith(value: StatePrefix, comparisonType: StringComparison.Ordinal)) {
            var (row, key) = WorldInterfaceTemplate.SplitReference(reference: name[StatePrefix.Length..]);

            return (view.TryCell(cell: out var cell, key: key, kind: out var kind, name: row) ? CellText(cell: cell!, kind: kind) : string.Empty);
        }
        if (name.StartsWith(value: CountPrefix, comparisonType: StringComparison.Ordinal)) {
            // The cells the reader reads, and every cell its row withholds (a back, or only counted).
            return (view.TryRow(name: name[CountPrefix.Length..], row: out var counted)
                ? (counted!.Cells.Count(predicate: static cell => !cell.Hidden) + counted.HiddenCount).ToString(provider: CultureInfo.InvariantCulture)
                : "0");
        }
        if (scope is null) {
            return string.Empty;
        }

        return name switch {
            "$key" => scope.Key,
            "$value" => scope.Value,
            "$index" => scope.Index.ToString(provider: CultureInfo.InvariantCulture),
            "$count" => scope.Count.ToString(provider: CultureInfo.InvariantCulture),
            "$hidden" => (scope.Hidden ? "1" : "0"),
            _ => string.Empty,
        };
    }
    // A condition over the reader's view: a cell the reader may not read holds nothing, so the node does not show.
    private static bool Holds(WorldPlacementResponseCondition? when, InterfaceView view) {
        if (when is not WorldPlacementResponseCondition.StateCondition condition) {
            return true;
        }
        if (!view.TryCell(cell: out var cell, key: condition.Key, kind: out var kind, name: condition.State)) {
            return false;
        }

        long expected;

        if (condition.ComparandState is { } comparandRow) {
            if (!view.TryCell(cell: out var comparand, key: condition.ComparandKey, kind: out _, name: comparandRow)) {
                return false;
            }

            expected = comparand!.Value;
        } else {
            expected = WorldPlacementResponseCondition.LiteralRaw(kind: kind, literal: (condition.Value ?? 0f));
        }

        return condition.Comparison.Holds(
            expected: FixedQ4816.FromRawBits(value: expected),
            value: FixedQ4816.FromRawBits(value: cell!.Value)
        );
    }
    private Instance? Instantiate(WorldInterfaceNode node, Scope? scope, InterfaceView view, string id) {
        if (!Holds(view: view, when: node.When)) {
            return null;
        }

        var instance = new Instance(id: id, node: node, scope: scope);

        switch (node.Kind) {
            case WorldInterfaceNodeKind.Collection:
                if ((node.Children.Count == 1) && view.TryRow(name: node.Row!, row: out var row)) {
                    var cells = row!.Cells;
                    var first = ((node.Last > 0) ? Math.Max(0, (cells.Count - node.Last)) : 0);

                    for (var place = first; (place < cells.Count); place++) {
                        var cell = cells[place];
                        // A back's identity is its place, never a card: its key is withheld from the reader.
                        var item = new Scope(
                            Count: cells.Count,
                            Hidden: cell.Hidden,
                            Index: place,
                            Key: (cell.Hidden ? string.Empty : cell.Key),
                            Outer: scope,
                            Value: (cell.Hidden ? string.Empty : CellText(cell: cell, kind: row.Kind))
                        );
                        var child = node.Children[0];
                        var childId = (cell.Hidden ? $"{id}/{child.Id}@{place}" : $"{id}/{child.Id}#{cell.Key}");

                        if (Instantiate(id: childId, node: child, scope: item, view: view) is { } repeated) {
                            instance.Children.Add(item: repeated);
                        }
                    }
                }

                break;
            default:
                foreach (var child in node.Children) {
                    if (Instantiate(id: $"{id}/{child.Id}", node: child, scope: scope, view: view) is { } instanced) {
                        instance.Children.Add(item: instanced);
                    }
                }

                break;
        }

        if (node.Template is { } template) {
            instance.Text = Fill(scope: scope, template: template, view: view);
            instance.Glyphs = m_font.Lay(em: node.FontSize, text: instance.Text, width: out var textWidth);
            instance.TextWidth = textWidth;
        }
        if (node.Ink is { } ink) {
            instance.Ink = (ink.StartsWith(value: StatePrefix, comparisonType: StringComparison.Ordinal)
                ? Fill(scope: scope, template: $"{{{ink}}}", view: view)
                : ink);
        }
        if ((node.Image is { } image) && (Fill(scope: scope, template: image, view: view) is { Length: > 0 } named)) {
            instance.Image = named;
        }
        if (node.Write is { } write) {
            var filled = new WorldInterfaceWrite(
                Key: Fill(scope: scope, template: write.Key, view: view),
                Row: Fill(scope: scope, template: write.Row, view: view),
                Value: Fill(scope: scope, template: write.Value, view: view)
            );

            instance.Write = (((filled.Row.Length > 0) && (filled.Key.Length > 0)) ? filled : null);
        }

        instance.Label = (((node.Label is { } label) && (Fill(scope: scope, template: label, view: view) is { Length: > 0 } filledLabel)) ? filledLabel : null);

        return instance;
    }
    private static bool LaysAlong(WorldInterfaceNode node) => node.Kind is WorldInterfaceNodeKind.Column or WorldInterfaceNodeKind.Row or WorldInterfaceNodeKind.Collection;
    private static bool Across(WorldInterfaceNode node) => (node.Kind == WorldInterfaceNodeKind.Row) || ((node.Kind == WorldInterfaceNodeKind.Collection) && node.Across);
    // The size a node wants along one axis given its content's: a fixed length, or its content's for fit and fill (a
    // fill node takes its share only when its parent arranges it).
    private static float Wanted(WorldInterfaceSize? size, float content) => ((size is { Sizing: WorldInterfaceSizing.Fixed, Value: { } length }) ? length : content);
    private void Measure(Instance instance) {
        var node = instance.Node;
        var contentWidth = 0f;
        var contentHeight = 0f;

        foreach (var child in instance.Children) {
            Measure(instance: child);
        }

        if (LaysAlong(node: node)) {
            var across = Across(node: node);
            var gaps = (node.Gap * Math.Max(0, (instance.Children.Count - 1)));

            foreach (var child in instance.Children) {
                if (across) {
                    contentWidth += child.MeasuredWidth;
                    contentHeight = Math.Max(contentHeight, child.MeasuredHeight);
                } else {
                    contentHeight += child.MeasuredHeight;
                    contentWidth = Math.Max(contentWidth, child.MeasuredWidth);
                }
            }

            if (across) {
                contentWidth += gaps;
            } else {
                contentHeight += gaps;
            }
        } else {
            foreach (var child in instance.Children) {
                contentWidth = Math.Max(contentWidth, child.MeasuredWidth);
                contentHeight = Math.Max(contentHeight, child.MeasuredHeight);
            }
        }

        if (instance.Glyphs is not null) {
            contentWidth = Math.Max(contentWidth, instance.TextWidth);
            contentHeight = Math.Max(contentHeight, (m_font.LineHeight * node.FontSize));
        }

        instance.MeasuredWidth = Wanted(content: (contentWidth + (2f * node.Padding)), size: node.Width);
        instance.MeasuredHeight = Wanted(content: (contentHeight + (2f * node.Padding)), size: node.Height);
    }
    private static float Place(WorldInterfaceAlignment alignment, float room, float length) => alignment switch {
        WorldInterfaceAlignment.Center or WorldInterfaceAlignment.Spread => ((room - length) / 2f),
        WorldInterfaceAlignment.End => (room - length),
        _ => 0f,
    };
    private static void Arrange(Instance instance, float x, float y, float width, float height) {
        var node = instance.Node;

        instance.X = x;
        instance.Y = y;
        instance.Width = width;
        instance.Height = height;

        var innerX = (x + node.Padding);
        var innerY = (y + node.Padding);
        var innerWidth = Math.Max(0f, (width - (2f * node.Padding)));
        var innerHeight = Math.Max(0f, (height - (2f * node.Padding)));

        if (!LaysAlong(node: node)) {
            foreach (var child in instance.Children) {
                var childWidth = ((child.Node.Width is { Sizing: WorldInterfaceSizing.Fill } || (child.Node.Width is null && (child.Node.Kind != WorldInterfaceNodeKind.Text))) ? innerWidth : Math.Min(child.MeasuredWidth, innerWidth));
                var childHeight = ((child.Node.Height is { Sizing: WorldInterfaceSizing.Fill } || (child.Node.Height is null && (child.Node.Kind != WorldInterfaceNodeKind.Text))) ? innerHeight : Math.Min(child.MeasuredHeight, innerHeight));

                Arrange(
                    height: childHeight,
                    instance: child,
                    width: childWidth,
                    x: (innerX + Place(alignment: node.Justify, length: childWidth, room: innerWidth)),
                    y: (innerY + Place(alignment: node.Align, length: childHeight, room: innerHeight))
                );
            }

            return;
        }

        var across = Across(node: node);
        var main = (across ? innerWidth : innerHeight);
        var cross = (across ? innerHeight : innerWidth);
        var gaps = (node.Gap * Math.Max(0, (instance.Children.Count - 1)));
        var taken = gaps;
        var weights = 0f;

        foreach (var child in instance.Children) {
            var size = (across ? child.Node.Width : child.Node.Height);

            if (size is { Sizing: WorldInterfaceSizing.Fill } fill) {
                weights += fill.Weight;
            } else {
                taken += (across ? child.MeasuredWidth : child.MeasuredHeight);
            }
        }

        var spare = Math.Max(0f, (main - taken));
        var pen = ((weights > 0f) ? 0f : Place(alignment: node.Justify, length: taken, room: main));
        var gap = node.Gap;

        // A spread run that overflows its room narrows its gap so its children span the room exactly.
        if ((node.Justify == WorldInterfaceAlignment.Spread) && (weights == 0f) && (taken > main) && (instance.Children.Count > 1)) {
            gap = ((main - (taken - gaps)) / (instance.Children.Count - 1));
            pen = 0f;
        }

        foreach (var child in instance.Children) {
            var mainSize = (across ? child.Node.Width : child.Node.Height);
            var crossSize = (across ? child.Node.Height : child.Node.Width);
            var length = ((mainSize is { Sizing: WorldInterfaceSizing.Fill } share) ? (spare * (share.Weight / weights)) : (across ? child.MeasuredWidth : child.MeasuredHeight));
            var crossLength = ((crossSize is { Sizing: WorldInterfaceSizing.Fill }) ? cross : Math.Min((across ? child.MeasuredHeight : child.MeasuredWidth), cross));
            var crossAt = Place(alignment: node.Align, length: crossLength, room: cross);

            if (across) {
                Arrange(height: crossLength, instance: child, width: length, x: (innerX + pen), y: (innerY + crossAt));
            } else {
                Arrange(height: length, instance: child, width: crossLength, x: (innerX + crossAt), y: (innerY + pen));
            }

            pen += (length + gap);
        }
    }
    // A node inside a button paints but reads nothing of its own: the button reads it (its label, or its text).
    private void Emit(Instance instance, List<InterfaceDrawnNode> nodes, float scale, ref int focus, bool insideButton = false) {
        var node = instance.Node;
        var paint = new List<InterfacePaint>(capacity: 1);
        var role = "group";

        switch (node.Kind) {
            case WorldInterfaceNodeKind.Box:
            case WorldInterfaceNodeKind.Button:
                if ((instance.Ink is not null) || (node.Stroke is not null)) {
                    paint.Add(item: new InterfacePaint(
                        Fill: instance.Ink,
                        Kind: InterfacePaintKind.Box,
                        Radius: (node.Radius * scale),
                        Stroke: node.Stroke,
                        StrokeWidth: (node.StrokeWidth * scale)
                    ));
                }

                role = ((node.Kind == WorldInterfaceNodeKind.Button) ? "button" : "group");

                break;
            case WorldInterfaceNodeKind.Text when instance.Glyphs is { } glyphs:
                paint.Add(item: new InterfacePaint(
                    Baseline: ((node.Padding + (m_font.Ascent * node.FontSize)) * scale),
                    Em: (node.FontSize * scale),
                    Glyphs: [.. glyphs.Select(selector: glyph => glyph with { X = ((node.Padding + glyph.X) * scale) })],
                    Ink: (instance.Ink ?? "#000000"),
                    Kind: InterfacePaintKind.Text
                ));
                role = "text";

                break;
            case WorldInterfaceNodeKind.Image when instance.Image is { } image:
                paint.Add(item: new InterfacePaint(Image: image, Kind: InterfacePaintKind.Image));
                role = "img";

                break;
        }

        var isButton = (node.Kind == WorldInterfaceNodeKind.Button);

        if ((paint.Count > 0) || isButton || (instance.Label is not null)) {
            nodes.Add(item: new InterfaceDrawnNode(
                Enabled: (isButton && (instance.Write is not null)),
                FocusOrder: (isButton ? focus++ : -1),
                Height: (instance.Height * scale),
                Id: instance.Id,
                Label: (insideButton ? null : (instance.Label ?? (isButton ? ButtonText(instance: instance) : instance.Text))),
                Paint: paint,
                Role: role,
                Width: (instance.Width * scale),
                X: (instance.X * scale),
                Y: (instance.Y * scale)
            ));
        }

        foreach (var child in instance.Children) {
            Emit(focus: ref focus, insideButton: (insideButton || isButton), instance: child, nodes: nodes, scale: scale);
        }
    }
    // A button with no label reads its text descendants, in order.
    private static string? ButtonText(Instance instance) {
        var texts = new List<string>();

        Collect(current: instance);

        return ((texts.Count > 0) ? string.Join(separator: ' ', values: texts) : null);

        void Collect(Instance current) {
            if (current.Text is { Length: > 0 } text) {
                texts.Add(item: text);
            }
            foreach (var child in current.Children) {
                Collect(current: child);
            }
        }
    }
}
