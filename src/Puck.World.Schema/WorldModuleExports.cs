using Puck.Abstractions.Documents;
using Puck.Abstractions.Machines;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.World;

/// <summary>The names one imported module declares, each in the namespace it lives in, and the subset it exports,
/// spelled as the composed document spells them (alias-prefixed under an aliased import). A reference from outside the
/// module is admitted when it resolves to nothing the module declares in the reference's namespace (a placement and a
/// state row of one name are two names), or names something the module exports under the referencing field's
/// facet.</summary>
public sealed class WorldModuleSurface {
    private readonly HashSet<(WorldModuleNamespace.NameSpace Space, string Name)> m_declared;
    private readonly HashSet<string>[] m_exported;

    internal WorldModuleSurface(string name, WorldExports exports, HashSet<(WorldModuleNamespace.NameSpace Space, string Name)> declared) {
        Name = name;
        Exports = exports;
        m_declared = declared;
        m_exported = new HashSet<string>[3];

        foreach (var facet in ((ReadOnlySpan<WorldExportFacet>)[WorldExportFacet.Read, WorldExportFacet.Action, WorldExportFacet.Binding])) {
            m_exported[((int)facet)] = new HashSet<string>(
                collection: exports.Of(facet: facet),
                comparer: StringComparer.Ordinal
            );
        }
    }

    /// <summary>Gets the export lists as authored, prefixed by the alias.</summary>
    public WorldExports Exports { get; }
    /// <summary>Gets the module as the import describes it: its resolved path, with the alias it composed under.</summary>
    public string Name { get; }

    /// <summary>Returns whether a reference to <paramref name="name"/> through a field of <paramref name="facet"/>,
    /// resolving in any namespace, is admitted: no declaration of the module resolves it, or the module exports it
    /// under that facet.</summary>
    /// <param name="name">The composed spelling.</param>
    /// <param name="facet">The referencing field's facet.</param>
    /// <returns><see langword="true"/> when the reference may stand.</returns>
    public bool Admits(string name, WorldExportFacet facet) => Admits(facet: facet, name: name, space: null);
    /// <summary>Returns whether the module declares <paramref name="name"/> in any namespace.</summary>
    /// <param name="name">The composed spelling.</param>
    /// <returns><see langword="true"/> when the module minted the name.</returns>
    public bool Declares(string name) => WorldModuleNamespace.Declares(declared: m_declared, name: name, space: null);

    // A reference resolving in `space` (null for a position of any namespace): admitted unless a declaration of the
    // module resolves it there and the module does not export the name under the facet.
    internal bool Admits(WorldModuleNamespace.NameSpace? space, string name, WorldExportFacet facet) =>
        (!WorldModuleNamespace.Declares(declared: m_declared, name: name, space: space) || m_exported[((int)facet)].Contains(item: name));
}
/// <summary>Enforces a module's export surface at compose time. <see cref="TryTake"/> consumes an imported module's
/// <c>exports</c> member and strips it so the composed document never carries it; <see cref="TryCheckLayers"/> walks
/// every layer of a composition once — each import and the host's own body — over the same registry
/// <see cref="WorldModuleNamespace"/> prefixes through, validates each module's exports against what it declares,
/// and refuses by name the first reference from outside a module to a name the module declares and does not export
/// under the referencing field's facet. A name spelled in any registered position — a bare name, a reserved
/// channel's segment, a key indirection, an expression operand, a binding token — is found the same way it is
/// renamed.</summary>
public static class WorldModuleExports {
    /// <summary>Checks that a lowered module declares and exports each required name.</summary>
    public static bool Provides(JsonObject module, IReadOnlyList<string> required) {
        if (!TryRead(module: module, moduleName: "Module", exports: out var exports, reason: out _)) { return false; }
        var names = new HashSet<string>(collection: exports.Of(facet: WorldExportFacet.Read)
            .Concat(second: exports.Of(facet: WorldExportFacet.Action)).Concat(second: exports.Of(facet: WorldExportFacet.Binding)),
            comparer: StringComparer.Ordinal);
        var provided = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var name in Declared(module: module)) {
            if (names.Contains(item: name)) {
                provided.Add(item: name);
                if (Puck.State.GeneratedName.IsGenerated(name)) {
                    provided.Add(item: name[(name.LastIndexOf(Puck.State.GeneratedName.Joiner) + 1)..]);
                }
            }
        }

        return required.All(predicate: provided.Contains);
    }
    /// <summary>Returns every name a module's tree declares to its module, spelled as the tree spells it.</summary>
    /// <param name="module">The module's composed tree.</param>
    /// <returns>The declared names.</returns>
    public static HashSet<string> Declared(JsonObject module) {
        ArgumentNullException.ThrowIfNull(argument: module);

        var declared = new HashSet<string>(comparer: StringComparer.Ordinal);

        WorldModuleNamespace.Visit(
            node: module,
            type: typeof(WorldDefinition),
            visitor: (_, _, value, field, _) => {
                if (WorldModuleNamespace.TryDeclaredName(field: field, name: out var name, value: value)) {
                    _ = declared.Add(item: name);
                }
            }
        );

        return declared;
    }

    /// <summary>One layer's walk: what it declares, and every name it spells at a non-declaring site with the
    /// namespace the position resolves in and the site's node, whose JSON path is only rendered for a refusal. A walk
    /// held past its tree (<see cref="Detached"/>) keeps the names and drops the sites, so it holds no node of the tree
    /// alive.</summary>
    internal sealed class Layer(string name) {
        /// <summary>Gets how a refusal names the layer.</summary>
        public string Name { get; } = name;
        /// <summary>Gets the names the layer declares, each in the namespace it lives in.</summary>
        public HashSet<(WorldModuleNamespace.NameSpace Space, string Name)> Declared { get; private init; } = [];
        /// <summary>Gets each name the layer spells at a non-declaring site, with the namespace the position resolves in
        /// (<see langword="null"/> for any), the site's facet and node; the node is <see langword="null"/> on a detached
        /// walk.</summary>
        public List<(WorldModuleNamespace.NameSpace? Space, string Name, WorldExportFacet Facet, JsonNode? Site)> References { get; private init; } = [];

        /// <summary>Returns whether the layer declares a name a position resolving in <paramref name="space"/> (any,
        /// when <see langword="null"/>) reads.</summary>
        /// <param name="space">The position's namespace, or <see langword="null"/> for any.</param>
        /// <param name="name">The name.</param>
        /// <returns><see langword="true"/> when the layer's own declaration resolves the name.</returns>
        public bool Declares(WorldModuleNamespace.NameSpace? space, string name) => WorldModuleNamespace.Declares(declared: Declared, name: name, space: space);
        /// <summary>Returns the names the layer declares, in every namespace: what its exports may name.</summary>
        /// <returns>The names.</returns>
        public HashSet<string> DeclaredNames() => new(collection: Declared.Select(selector: static declared => declared.Name), comparer: StringComparer.Ordinal);
        /// <summary>Returns this walk without its sites.</summary>
        /// <returns>The detached walk.</returns>
        public Layer Detached() => new(name: Name) {
            Declared = Declared,
            References = [.. References.Select(selector: static reference => (reference.Space, reference.Name, reference.Facet, (JsonNode?)null))],
        };
    }

    // Every name a site's value spells, read by the registry's grammar from the site's own kind (WorldModuleNamespace
    // .Respell), so each name carries the namespace its position resolves in. A position no module declaration renames
    // (a null kind) can name nothing a module declares, and is not a reference.
    private static void Collect(string text, WorldNameField field, JsonNode site, Layer layer) =>
        _ = WorldModuleNamespace.Respell(
            respell: (_, kind, name, _) => {
                if (kind is { } known) {
                    layer.References.Add(item: (WorldModuleNamespace.SpaceOfPosition(kind: known), name, field.Facet, site));
                }

                return null;
            },
            scope: site,
            site: field,
            text: text
        );
    private static void CollectMachineReferences(JsonObject tree, IMachineValidationCatalog catalog, Layer layer) =>
        _ = WorldModuleNamespace.TryVisitMachines(
            catalog: catalog,
            module: tree,
            reason: out _,
            refuseInvalidDescriptor: false,
            visitor: machine => {
                MachineConfigurationFields.Visit(
                    configuration: machine.Configuration,
                    descriptor: machine.Descriptor,
                    visitor: site => {
                        var kind = WorldModuleNamespace.ProviderReferenceKind(role: site.Field.Role);

                        if (
                            (kind == WorldNameKind.Any) ||
                            (site.Value is not JsonValue value) ||
                            !value.TryGetValue<string>(value: out var text) ||
                            (text.Length == 0)
                        ) {
                            return;
                        }

                        layer.References.Add(item: (WorldModuleNamespace.SpaceOf(kind: kind), text, WorldExportFacet.Read, site.Value!));
                    }
                );

                return null;
            }
        );
    /// <summary>Walks one layer of a composition for what it declares and every name it references.</summary>
    /// <param name="tree">The layer's tree, as it composes (an import's with its exports stripped and alias applied).</param>
    /// <param name="name">How a refusal names the layer.</param>
    /// <param name="catalog">The selected machine catalog used to walk provider metadata fields.</param>
    /// <returns>The walk, whose sites are nodes of <paramref name="tree"/>.</returns>
    internal static Layer Walk(JsonObject tree, string name, IMachineValidationCatalog? catalog) {
        var layer = new Layer(name: name);

        WorldModuleNamespace.Visit(
            node: tree,
            type: typeof(WorldDefinition),
            visitor: (_, _, value, field, memberType) => {
                if (!WorldModuleNamespace.IsModuleScoped(kind: field.Kind)) {
                    return;
                }
                if (field.Role == WorldNameRole.Declares) {
                    if (WorldModuleNamespace.TryDeclaredName(field: field, name: out var declared, value: value)) {
                        _ = layer.Declared.Add(item: (WorldModuleNamespace.SpaceOf(kind: field.Kind), declared));
                    }

                    return;
                }

                switch (WorldChannelNodes.Spelled(
                    memberType: memberType,
                    value: value
                )) {
                    case JsonArray list when (field.Role is WorldNameRole.Names or WorldNameRole.Binding or WorldNameRole.Template or WorldNameRole.Key):
                        foreach (var element in list) {
                            if (
                                (element is JsonValue item) &&
                                item.TryGetValue<string>(value: out var spelled)
                            ) {
                                Collect(
                                    field: field,
                                    layer: layer,
                                    site: element,
                                    text: spelled
                                );
                            }
                        }

                        break;
                    case JsonValue leaf when leaf.TryGetValue<string>(value: out var text):
                        Collect(
                            field: field,
                            layer: layer,
                            site: value,
                            text: text
                        );

                        break;
                }
            }
        );

        if (catalog is not null) {
            CollectMachineReferences(
                catalog: catalog,
                layer: layer,
                tree: tree
            );
        }

        CollectPoolBindingWrites(tree, new Dictionary<string, string>(comparer: StringComparer.Ordinal), layer);

        return layer;
    }
    // Lexical instance bindings deliberately do not name module rows. Follow each binding back to its pool so
    // a write/release through it requires the pool's action export, even when iteration needed only a read export.
    private static void CollectPoolBindingWrites(JsonNode node, IReadOnlyDictionary<string, string> bindings, Layer layer) {
        if (node is JsonArray array) {
            foreach (var child in array) {
                if (child is not null) { CollectPoolBindingWrites(bindings: bindings, layer: layer, node: child); }
            }
            return;
        }
        if (node is not JsonObject obj) { return; }

        var scope = bindings;
        var kind = obj["$type"]?.ToString();
        Dictionary<string, string>? locals = null;

        void Bind(string? alias, string? pool) {
            if (string.IsNullOrEmpty(value: alias) || string.IsNullOrEmpty(value: pool)) { return; }
            locals ??= new Dictionary<string, string>(collection: bindings, comparer: StringComparer.Ordinal);
            locals[alias] = pool;
            scope = locals;
        }
        if (obj["poolForEach"] is JsonObject each) { Bind(alias: each["binding"]?.ToString(), pool: each["pool"]?.ToString()); }
        if (kind is "claim" or "claimPair" or "forEachPool") { Bind(alias: obj["binding"]?.ToString(), pool: obj["pool"]?.ToString()); }
        if (obj.ContainsKey(propertyName: "left") && obj.ContainsKey(propertyName: "right") && obj.ContainsKey(propertyName: "effects") && (kind is null)) {
            Bind(alias: "left", pool: obj["left"]?.ToString());
            Bind(alias: "right", pool: obj["right"]?.ToString());
        }
        if ((kind == "release") && (obj["binding"] is { } release) && scope.TryGetValue(key: release.ToString(), value: out var releasedPool)) {
            layer.References.Add(item: (WorldModuleNamespace.SpaceOf(kind: WorldNameKind.Pool), releasedPool, WorldExportFacet.Action, release));
        }
        if (kind is "setState" or "addState" or "pushState" or "removeStateCell" or "scheduleState") {
            if ((obj["state"] is JsonValue value) && value.TryGetValue<string>(value: out var text)) {
                var separator = text.IndexOf(value: '.');

                if ((separator > 0) && scope.TryGetValue(key: text[..separator], value: out var writtenPool)) {
                    layer.References.Add(item: (WorldModuleNamespace.SpaceOf(kind: WorldNameKind.Pool), writtenPool, WorldExportFacet.Action, value));
                }
            }
        }
        foreach (var child in obj) {
            if (child.Value is not null) { CollectPoolBindingWrites(child.Value, scope, layer); }
        }
    }

    /// <summary>Checks every layer of one file's composition: walks each import once to learn what it declares and
    /// what it references, validates each import's exports against its declarations, then refuses the first
    /// reference — from a sibling import or the file's own body — to a name a module declares and does not export
    /// under the referencing field's facet. A name a layer itself declares is the layer's own and is never checked
    /// against a module. Every import given here is a module; a file's <c>defaults</c> imports are not, and the
    /// composer checks them as layers beside its body.</summary>
    /// <param name="hostPath">The composing file, for the refusal.</param>
    /// <param name="ownBody">The file's own body, imports member stripped.</param>
    /// <param name="imports">Each import's description, composed tree (exports stripped, alias applied), and
    /// exports record, in list order; two entries describing the same module share one surface.</param>
    /// <param name="surfaces">Each distinct module's surface on success.</param>
    /// <param name="reason">The one-line refusal, or empty on success.</param>
    /// <param name="catalog">The selected machine catalog used to walk provider metadata fields.</param>
    /// <returns><see langword="true"/> when every export names a declaration and every layer binds only what its
    /// modules export.</returns>
    public static bool TryCheckLayers(string hostPath, JsonObject ownBody, IReadOnlyList<(string Name, JsonObject Tree, WorldExports Exports)> imports, out IReadOnlyList<WorldModuleSurface> surfaces, out string reason, IMachineValidationCatalog? catalog = null) {
        ArgumentNullException.ThrowIfNull(argument: ownBody);
        ArgumentNullException.ThrowIfNull(argument: imports);

        return TryCheckWalks(
            hostPath: hostPath,
            imports: [.. imports.Select(selector: import => (import.Name, Walk(catalog: catalog, name: import.Name, tree: import.Tree), import.Exports))],
            own: Walk(catalog: catalog, name: hostPath, tree: ownBody),
            reason: out reason,
            refined: [],
            surfaces: out surfaces
        );
    }
    /// <summary>Checks one file's composition from its layers' walks (<see cref="Walk(JsonObject, string, IMachineValidationCatalog?)"/>)
    /// exactly as <see cref="TryCheckLayers"/> checks it from their trees. A refusal names its site's path only when the
    /// refused walk still holds its sites.</summary>
    /// <param name="hostPath">The composing file, for the refusal.</param>
    /// <param name="imports">Each import's description, walk and exports record, in list order.</param>
    /// <param name="own">The walk of the file's own body.</param>
    /// <param name="refined">The walks of the <c>defaults</c> imports of a world the file is (the import writes a
    /// <c>documentId</c>, and the file writes the same one or none): they lend the file every name they declare, so
    /// they are checked against the modules like the body but are no modules themselves.</param>
    /// <param name="surfaces">Each distinct module's surface on success.</param>
    /// <param name="reason">The one-line refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when every export names a declaration and every layer binds only what its
    /// modules export.</returns>
    internal static bool TryCheckWalks(string hostPath, IReadOnlyList<(string Name, Layer Walk, WorldExports Exports)> imports, Layer own, IReadOnlyList<Layer> refined, out IReadOnlyList<WorldModuleSurface> surfaces, out string reason) {
        var byName = new Dictionary<string, WorldModuleSurface>(comparer: StringComparer.Ordinal);
        var layers = new List<(Layer Layer, WorldModuleSurface? Own)>(capacity: (imports.Count + refined.Count + 1));

        foreach (var (name, layer, exports) in imports) {
            if (!exports.TryValidate(
                declared: layer.DeclaredNames(),
                facet: out _,
                index: out _,
                reason: out var exportsReason
            )) {
                surfaces = [];
                reason = $"{hostPath} imports {name}: {exportsReason}";

                return false;
            }

            if (!byName.TryGetValue(
                key: name,
                value: out var surface
            )) {
                surface = new WorldModuleSurface(
                    name: name,
                    exports: exports,
                    declared: layer.Declared
                );
                byName[key: name] = surface;
            }

            layers.Add(item: (layer, surface));
        }

        layers.Add(item: (own, null));
        layers.AddRange(collection: refined.Select(selector: static layer => (layer, (WorldModuleSurface?)null)));

        var modules = byName.Values.ToArray();

        foreach (var (layer, ownSurface) in layers) {
            foreach (var (space, name, facet, site) in layer.References) {
                if (layer.Declares(name: name, space: space)) {
                    continue;
                }

                foreach (var module in modules) {
                    if (
                        ReferenceEquals(
                        objA: module,
                        objB: ownSurface
                    ) ||
                        module.Admits(
                        facet: facet,
                        name: name,
                        space: space
                    )
                    ) {
                        continue;
                    }

                    surfaces = [];
                    // The module spells its own name without the alias an aliased import qualifies it with.
                    var spelled = name[(name.LastIndexOf(value: Puck.State.GeneratedName.Joiner) + 1)..];

                    reason = $"{layer.Name} names '{name}' at {site?.GetPath() ?? "a site its held walk no longer names"}, which {module.Name} declares and does not export under {WorldExports.MemberOf(facet: facet)}; a host binds only what its module exports, so write export {facet.ToString().ToLowerInvariant()} `{spelled}` in {module.Name} to offer it.";

                    return false;
                }
            }
        }

        surfaces = modules;
        reason = string.Empty;

        return true;
    }
    /// <summary>Consumes <paramref name="module"/>'s <c>exports</c> member: reads it (an absent member exports
    /// nothing) and strips it.</summary>
    /// <param name="module">The module's composed tree; its <c>exports</c> member is removed.</param>
    /// <param name="moduleName">How the import describes the module, for the refusal.</param>
    /// <param name="exports">The record as authored, or an empty record when the member is absent.</param>
    /// <param name="reason">The one-line refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the member was absent or well-formed.</returns>
    public static bool TryTake(JsonObject module, string moduleName, [NotNullWhen(true)] out WorldExports? exports, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: module);

        if (!TryRead(module: module, moduleName: moduleName, exports: out exports, reason: out reason)) { return false; }
        _ = module.Remove(propertyName: WorldExports.MemberName);
        return true;
    }

    private static bool TryRead(JsonObject module, string moduleName, [NotNullWhen(true)] out WorldExports? exports, out string reason) {
        exports = new WorldExports();

        if (
            module.TryGetPropertyValue(
            jsonNode: out var node,
            propertyName: WorldExports.MemberName
        ) &&
            (node is not null)
        ) {
            try {
                exports = (JsonSerializer.Deserialize<WorldExports>(
                    node: node,
                    options: WorldJsonContext.Default.Options
                ) ?? exports);
            } catch (JsonException exception) {
                exports = null;
                reason = $"{moduleName}: '{WorldExports.MemberName}' is malformed: {exception.Message}";

                return false;
            }
        }

        reason = string.Empty;

        return true;
    }
}
