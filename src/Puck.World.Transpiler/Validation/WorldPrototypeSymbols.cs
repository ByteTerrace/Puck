using Puck.Abstractions.Documents;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Modules;

namespace Puck.World.Transpiler.Validation;

/// <summary>Reads prototype declarations and uses from the compiler's composed world and its authored origins.</summary>
public static class WorldPrototypeSymbols {
    /// <summary>Visits effective definitions, then references paired with the definition their composition resolves.</summary>
    public static void Visit(string path, Action<string, DocumentSymbolSite> declare, Action<DocumentSymbolSite, DocumentSymbolSite>? reference = null, DiagnosticBag? diagnostics = null) {
        var session = WorldCompileSession.Shared;
        var compilation = session.CompileFile(path: path, diagnostics: diagnostics, includeTests: false);
        if (!compilation.Success || (compilation.Json is not { } root)) { return; }

        var origins = new WorldDocumentOrigins();
        if (!session.TryCompose(composed: out var world, origins: origins, reason: out var reason, retainRoot: false, rootBytes: Encoding.UTF8.GetBytes(s: root.ToJsonString()), rootResolvedPath: path)) {
            diagnostics?.ReportError(code: PuckDiagnosticCodes.CompositionRefused, message: reason, span: compilation.Document?.BasisSpan ?? SourceSpan.None);
            return;
        }
        if (world is null) { return; }

        var definitions = new Dictionary<string, JsonNode>(comparer: StringComparer.Ordinal);
        var uses = new List<(string Name, JsonNode Value)>();

        WorldModuleNamespace.Visit(node: world, type: typeof(WorldDefinition), visitor: (_, _, value, field, _) => {
            if (field.Kind != WorldNameKind.Prototype) { return; }
            if (field.Role == WorldNameRole.Declares) {
                if (value is JsonValue leaf && leaf.TryGetValue<string>(out var name)) { definitions.TryAdd(key: name, value: leaf); }
            } else if ((field.Role == WorldNameRole.Names) && (reference is not null)) {
                switch (value) {
                    case JsonArray list:
                        foreach (var item in list) { AddUse(value: item); }
                        break;
                    case JsonObject map:
                        foreach (var item in map) { AddUse(value: item.Value); }
                        break;
                    default:
                        AddUse(value: value);
                        break;
                }
            }
        });

        var sites = new Dictionary<string, DocumentSymbolSite>(comparer: StringComparer.Ordinal);
        foreach (var (name, value) in definitions) {
            if (Locate(value: value, declaration: true) is { } site) {
                sites.Add(key: name, value: site);
                declare(name, site);
            }
        }
        foreach (var (name, value) in uses) {
            if (sites.TryGetValue(key: name, value: out var target) && (Locate(value: value, declaration: false) is { } use)) {
                reference?.Invoke(target, use);
            }
        }

        void AddUse(JsonNode? value) {
            if (value is JsonValue leaf && leaf.TryGetValue<string>(out var name)) { uses.Add(item: (name, leaf)); }
        }

        DocumentSymbolSite? Locate(JsonNode value, bool declaration) {
            if (WorldFindingLocator.OriginOf(node: value, origins: origins, rootPath: path, rootMap: compilation.SourceMap) is not { SourcePath: { } source } origin) { return null; }

            return new DocumentSymbolSite(Path: source, Span: (declaration ? origin.Span : (origin.ValueSpan ?? origin.Span)), Kind: "prototype");
        }
    }
}
