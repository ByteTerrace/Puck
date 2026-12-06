using Puck.Abstractions.Documents;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Modules;

namespace Puck.World.Transpiler.Validation;

/// <summary>Reads world declarations and uses from the compiler's composed world and its authored origins.</summary>
public static class WorldDocumentSymbols {
    /// <summary>Visits effective definitions, then references paired with the definition their composition resolves.</summary>
    public static void Visit(string path, Action<string, DocumentSymbolSite> declare, Action<DocumentSymbolSite, DocumentSymbolSite>? reference = null, DiagnosticBag? diagnostics = null) {
        var session = WorldCompileSession.Shared;
        var compilation = session.CompileFile(path: path, diagnostics: diagnostics, includeTests: false);
        if (!compilation.Success || (compilation.Json is not { } root)) { return; }

        var origins = new WorldDocumentOrigins();
        if (!session.TryCompose(composed: out var world, origins: origins, reason: out var reason, retainRoot: false, rootBytes: Encoding.UTF8.GetBytes(s: root.ToJsonString()), rootResolvedPath: path)) {
            diagnostics?.ReportError(code: PuckDiagnosticCodes.CompositionRefused, message: reason, span: compilation.Document?.Statements.OfType<Puck.Transpiler.Ast.ImportNode>().FirstOrDefault()?.Span ?? SourceSpan.None);
            return;
        }
        if (world is null) { return; }

        var definitions = new Dictionary<(WorldNameKind Kind, string Name), JsonNode>();
        var uses = new List<(WorldNameKind Kind, string Name, JsonNode Value)>();

        WorldModuleNamespace.Visit(node: world, type: typeof(WorldDefinition), visitor: (_, _, value, field, _) => {
            if (field.Kind is not (WorldNameKind.Prototype or WorldNameKind.State)) { return; }
            if (field.Role == WorldNameRole.Declares) {
                if (value is JsonValue leaf && leaf.TryGetValue<string>(out var name)) { definitions.TryAdd(key: (field.Kind, name), value: leaf); }
            } else if ((field.Role == WorldNameRole.Names) && (reference is not null)) {
                switch (value) {
                    case JsonArray list:
                        foreach (var item in list) { AddUse(kind: field.Kind, value: item); }
                        break;
                    case JsonObject map:
                        foreach (var item in map) { AddUse(kind: field.Kind, value: item.Value); }
                        break;
                    default:
                        AddUse(kind: field.Kind, value: value);
                        break;
                }
            }
        });

        var sites = new Dictionary<(WorldNameKind Kind, string Name), DocumentSymbolSite>();
        foreach (var (key, value) in definitions) {
            if (Locate(kind: key.Kind, value: value, declaration: true) is { } site) {
                sites.Add(key: key, value: site);
                declare(key.Name, site);
            }
        }
        foreach (var (kind, name, value) in uses) {
            if (sites.TryGetValue(key: (kind, name), value: out var target) && (Locate(kind: kind, value: value, declaration: false) is { } use)) {
                reference?.Invoke(target, use);
            }
        }

        void AddUse(WorldNameKind kind, JsonNode? value) {
            if (value is JsonValue leaf && leaf.TryGetValue<string>(out var name)) { uses.Add(item: (kind, name, leaf)); }
        }

        DocumentSymbolSite? Locate(WorldNameKind kind, JsonNode value, bool declaration) {
            if (WorldFindingLocator.OriginOf(node: value, origins: origins, rootPath: path, rootMap: compilation.SourceMap) is not { SourcePath: { } source } origin) { return null; }

            return new DocumentSymbolSite(Path: source, Span: (declaration ? origin.Span : (origin.ValueSpan ?? origin.Span)), Kind: (kind == WorldNameKind.Prototype ? "prototype" : "row"));
        }
    }
}
