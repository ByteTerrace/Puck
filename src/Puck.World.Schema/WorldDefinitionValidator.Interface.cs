namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // The interface section: each surface's id unique, each node's id unique among its siblings (an instance id is its
    // path), the tree within the node and depth ceilings, each node carrying the members its kind reads and none it does
    // not, and every row it names declared.
    private static void ValidateInterface(WorldInterfaceSection section, IReadOnlyDictionary<string, WorldStateRow> stateRows, List<string> errors) {
        var surfaces = section.Surfaces;

        if (surfaces.Count > WorldInterfaceCapacity.MaxSurfaces) {
            errors.Add(item: $"interface.surfaces holds {surfaces.Count} surfaces; at most {WorldInterfaceCapacity.MaxSurfaces}.");
        }

        var surfaceIds = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < surfaces.Count); index++) {
            var surface = surfaces[index];
            var path = $"interface.surfaces[{index}]";

            if (string.IsNullOrWhiteSpace(value: surface.Id)) {
                errors.Add(item: $"{path}.id is required.");
            } else if (!surfaceIds.Add(item: surface.Id)) {
                errors.Add(item: $"{path}.id '{surface.Id}' names another surface too.");
            }
            if (!float.IsFinite(f: surface.Width) || (surface.Width <= 0f)) {
                errors.Add(item: $"{path}.width must be finite and positive (got {surface.Width}).");
            }
            if (surface.Root is null) {
                errors.Add(item: $"{path}.root is required.");

                continue;
            }

            var nodeIds = new HashSet<string>(comparer: StringComparer.Ordinal);
            var count = 0;

            ValidateInterfaceNode(
                count: ref count,
                depth: 1,
                errors: errors,
                node: surface.Root,
                nodeIds: nodeIds,
                path: $"{path}.root",
                stateRows: stateRows
            );

            if (count > WorldInterfaceCapacity.MaxNodesPerSurface) {
                errors.Add(item: $"{path} holds {count} nodes; at most {WorldInterfaceCapacity.MaxNodesPerSurface}.");
            }
        }
    }
    private static void ValidateInterfaceNode(WorldInterfaceNode node, string path, int depth, ref int count, HashSet<string> nodeIds, IReadOnlyDictionary<string, WorldStateRow> stateRows, List<string> errors) {
        count++;

        if (depth > WorldInterfaceCapacity.MaxDepth) {
            errors.Add(item: $"{path} nests {depth} deep; at most {WorldInterfaceCapacity.MaxDepth}.");

            return;
        }
        if (string.IsNullOrWhiteSpace(value: node.Id)) {
            errors.Add(item: $"{path}.id is required.");
        } else if (!nodeIds.Add(item: node.Id)) {
            errors.Add(item: $"{path}.id '{node.Id}' names one of its siblings too.");
        }

        var kind = node.Kind;
        var lays = kind is WorldInterfaceNodeKind.Column or WorldInterfaceNodeKind.Row or WorldInterfaceNodeKind.Stack or WorldInterfaceNodeKind.Button or WorldInterfaceNodeKind.Box;

        if (!Enum.IsDefined(value: kind)) {
            errors.Add(item: $"{path}.kind is not an interface node kind.");

            return;
        }
        if (kind == WorldInterfaceNodeKind.Collection) {
            if (node.Children.Count != 1) {
                errors.Add(item: $"{path}: a collection repeats exactly one child (got {node.Children.Count}).");
            }
            if (string.IsNullOrWhiteSpace(value: node.Row)) {
                errors.Add(item: $"{path}.row is required: a collection repeats its child over a row's cells.");
            } else if (!stateRows.ContainsKey(key: node.Row)) {
                errors.Add(item: $"{path}.row '{node.Row}' names no declared state row.");
            }
        } else {
            if ((node.Children.Count > 0) && !lays) {
                errors.Add(item: $"{path}: a {kind} node holds no children.");
            }
            if (node.Row is not null) {
                errors.Add(item: $"{path}.row is read only by a collection.");
            }
            if (node.Across) {
                errors.Add(item: $"{path}.across is read only by a collection.");
            }
        }

        RequireOnly(present: (node.Template is not null), reads: (kind == WorldInterfaceNodeKind.Text), member: "template");
        RequireOnly(present: (node.Images is not null), reads: (kind == WorldInterfaceNodeKind.Image), member: "images");
        RequireOnly(present: (node.Index is not null), reads: (kind == WorldInterfaceNodeKind.Image), member: "index");
        RequireOnly(present: (node.Write is not null), reads: (kind == WorldInterfaceNodeKind.Button), member: "write");

        if ((node.FontSize != 0f) && (kind != WorldInterfaceNodeKind.Text)) {
            errors.Add(item: $"{path}.fontSize is read only by a text node.");
        }
        if ((node.Ink is not null) && (kind is not (WorldInterfaceNodeKind.Text or WorldInterfaceNodeKind.Box or WorldInterfaceNodeKind.Button))) {
            errors.Add(item: $"{path}.ink is read only by a text node, a box or a button.");
        }
        if (((node.Stroke is not null) || (node.StrokeWidth != 0f) || (node.Radius != 0f)) && (kind is not (WorldInterfaceNodeKind.Box or WorldInterfaceNodeKind.Button))) {
            errors.Add(item: $"{path}: stroke, strokeWidth and radius are read only by a box or a button.");
        }

        ValidateInterfaceLength(errors: errors, path: $"{path}.padding", value: node.Padding, negative: false);
        ValidateInterfaceLength(errors: errors, path: $"{path}.gap", value: node.Gap, negative: true);
        ValidateInterfaceLength(errors: errors, path: $"{path}.fontSize", value: node.FontSize, negative: false);
        ValidateInterfaceLength(errors: errors, path: $"{path}.strokeWidth", value: node.StrokeWidth, negative: false);
        ValidateInterfaceLength(errors: errors, path: $"{path}.radius", value: node.Radius, negative: false);
        ValidateInterfaceSize(errors: errors, path: $"{path}.width", size: node.Width);
        ValidateInterfaceSize(errors: errors, path: $"{path}.height", size: node.Height);

        if ((node.Write is { } write) && (write.Row.Length == 0)) {
            errors.Add(item: $"{path}.write.row is required.");
        }
        if ((node.When is WorldPlacementResponseCondition.StateCondition condition) && !stateRows.ContainsKey(key: condition.State)) {
            errors.Add(item: $"{path}.when names '{condition.State}', which is no declared state row.");
        } else if ((node.When is not null) && (node.When is not WorldPlacementResponseCondition.StateCondition)) {
            errors.Add(item: $"{path}.when reads a state cell (state(...)); no other condition reaches an interface.");
        }

        var siblingIds = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < node.Children.Count); index++) {
            ValidateInterfaceNode(
                count: ref count,
                depth: (depth + 1),
                errors: errors,
                node: node.Children[index],
                nodeIds: siblingIds,
                path: $"{path}.children[{index}]",
                stateRows: stateRows
            );
        }

        void RequireOnly(bool present, bool reads, string member) {
            if (present && !reads) {
                errors.Add(item: $"{path}.{member} is not read by a {kind} node.");
            } else if (!present && reads) {
                errors.Add(item: $"{path}.{member} is required for a {kind} node.");
            }
        }
    }
    private static void ValidateInterfaceLength(List<string> errors, string path, float value, bool negative) {
        if (!float.IsFinite(f: value) || (!negative && (value < 0f))) {
            errors.Add(item: $"{path} must be finite{(negative ? string.Empty : " and not negative")} (got {value}).");
        }
    }
    private static void ValidateInterfaceSize(List<string> errors, string path, WorldInterfaceSize? size) {
        if (size is not { } given) {
            return;
        }
        if (!Enum.IsDefined(value: given.Sizing)) {
            errors.Add(item: $"{path}.sizing is not an interface sizing.");
        } else if ((given.Sizing == WorldInterfaceSizing.Fit) && (given.Value is not null)) {
            errors.Add(item: $"{path}.value is not read by a fit size, which takes its content's.");
        } else if ((given.Sizing == WorldInterfaceSizing.Fixed) && (given.Value is null)) {
            errors.Add(item: $"{path}.value is required for a fixed size.");
        } else if ((given.Value is { } value) && (!float.IsFinite(f: value) || (value <= 0f))) {
            errors.Add(item: $"{path}.value must be finite and positive (got {value}).");
        }
    }
}
