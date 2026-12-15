using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Puck.Transpiler.Modules;
using Puck.World.Transpiler.Lowering;
using Puck.World.Transpiler.Vocabulary;

namespace Puck.World.Transpiler.Composition;

// A closed model section owns its entire output. The other sections retain the exact
// syntax outside their indexed properties. Each output's digest includes every binding
// it reads, transitively. All positions refer to the previous canonical UTF-8 image.
internal sealed record WorldCompiledDeclarations(string Shape, bool Imports, long Work, string[] Bindings,
    WorldCompiledDeclarations.Section[] Sections, WorldCompiledDeclarations.Site[] Sites) {
    internal readonly record struct Section(string Name, int Output, int Length);
    internal readonly record struct Site(string Key, int Output, int Length, string Digest);
    private sealed record Field(BlockNode Block, PropertyNode? Member, LetNode[] Dependencies, string Digest) {
        public StatementNode Statement => (StatementNode?)Member ?? Block;
        public string Key => Member is null ? Block.Identifier : Block.Identifier + "." + Member.Name;
    }
    private sealed record Selection(DocumentNode Document, string Shape, string[] Bindings, Field[] Fields);

    public long RetainedBytes => (Shape.Length * sizeof(char)) + Bindings.Sum(static name => (long)name.Length * sizeof(char)) +
        Sections.Sum(static section => 2L * sizeof(int) + section.Name.Length * sizeof(char)) +
        Sites.Sum(static site => 2L * sizeof(int) + (site.Key.Length + site.Digest.Length) * sizeof(char));

    // A source made solely of the indexed sections and their bindings has no outside
    // consumers or imported names. Its declarations can be introduced, renamed and removed.
    private const string Closed = "closed";
    private string[]? Allowed => Shape == Closed ? null : Bindings;

    // The parse and its source text live only during this call, even on the persistent path.
    private static Selection? Select(IReadOnlyList<CompileInput> inputs, DocumentNode? expanded, string[]? allowed) {
        if (inputs.Count == 0 || inputs[0].Kind != CompileInputKind.Content) { return null; }
        var bytes = CompileInputs.ReadAllBytes(inputs[0].Path);
        if (ContentPin.Compute(bytes).Hex != inputs[0].ContentHash || bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) { return null; }
        var text = Encoding.UTF8.GetString(bytes);
        if (!bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text))) { return null; }
        var parse = PuckParser.ParseDocumentWithDiagnostics(text, vocabulary: WorldDocumentVocabulary.Instance);
        if (parse.Value is not { } document || parse.Diagnostics.Any()) { return null; }

        if (!WorldSourceDeclaration.Of(document).EmitsDocument) { return null; }
        var bindings = new Dictionary<string, LetNode>(StringComparer.Ordinal);
        foreach (var binding in document.Statements.OfType<LetNode>()) {
            if (allowed is not null && !allowed.Contains(binding.Name, StringComparer.Ordinal)) { continue; }
            if (!bindings.TryAdd(binding.Name, binding)) { return null; }
        }

        var blocks = new List<BlockNode>();
        foreach (var statement in document.Statements) {
            if (statement is BlockNode { Name: null, Target: null, NameExpression: null, IdentifierQuoted: false } block &&
                WorldConstructs.Table.RootArmOf(block.Identifier) is null or WorldRootArm.Field) { blocks.Add(block); }
        }
        if (blocks.DistinctBy(static block => block.Identifier).Count() != blocks.Count) { return null; }

        // A binding used outside the projection would also change an unselected declaration.
        // Exclude such bindings and recompute the closure, including uses in other bindings.
        while (true) {
            var fields = new List<Field>();
            var used = new HashSet<LetNode>(ReferenceEqualityComparer.Instance);
            foreach (var block in blocks) {
                var model = WorldModelShape.Of(typeof(WorldDefinition))?.Members.FirstOrDefault(m => m.Name == block.Identifier);
                if (model is null || WorldModelShape.Of(model.Type) is not { } shape) { continue; }
                if (block.Statements.Any(static item => item is LetNode or TemplateNode)) { continue; }
                var first = fields.Count;
                foreach (var property in block.Statements.OfType<PropertyNode>()) {
                    if (property.NameExpression is not null ||
                        shape.Members.FirstOrDefault(m => m.Name == property.Name) is not { } member ||
                        !IsScalar(member) || Reads(property.Value, bindings) is not { } dependencies) { continue; }
                    fields.Add(new(block, property, dependencies, Digest(property, dependencies)));
                    used.UnionWith(dependencies);
                }
                if (fields.Count > first && fields.Count - first == block.Statements.Count) {
                    // Owning every property lets a field gain, lose or reorder properties.
                    var dependencies = fields.Skip(first).SelectMany(static field => field.Dependencies)
                        .DistinctBy(static binding => binding.Name).OrderBy(static binding => binding.Offset).ToArray();
                    fields.RemoveRange(first, fields.Count - first);
                    fields.Add(new(block, null, dependencies, Digest(block, dependencies)));
                }
            }
            if (fields.DistinctBy(static field => field.Key).Count() != fields.Count) { return null; }
            var covered = fields.Select(static field => field.Statement).Concat(used).ToArray();
            if (covered.Any(node => node.Length <= 0 || node.Offset < 0 || node.Offset > text.Length - node.Length)) { return null; }
            if (document.Schema == WorldDefinition.SchemaVersion && document.Statements.All(statement =>
                covered.Any(node => ReferenceEquals(node, statement)))) {
                return new(document, Closed, [], [.. fields]);
            }
            if (used.Count != 0 && expanded is not null) {
                // The previous successful compile proves the lexical closure. In particular
                // a short name in a comment or an unrelated identifier is not a reference.
                // Repeat after an exclusion: a binding read by the excluded one can now escape.
                var root = Puck.Abstractions.PuckPaths.Normalize(inputs[0].Path);
                var symbols = new DocumentSymbols(expanded, root, WorldDocumentVocabulary.Instance);
                var own = used.ToDictionary(static binding => binding.Offset);
                var retry = false;
                symbols.VisitReferences((definition, use) => {
                    if (definition.Kind != "let" || !own.TryGetValue(definition.Span.Offset, out var binding) ||
                        !Puck.Abstractions.PuckPaths.Comparer.Equals(Puck.Abstractions.PuckPaths.Normalize(definition.Path), root)) { return; }
                    if (Puck.Abstractions.PuckPaths.Comparer.Equals(Puck.Abstractions.PuckPaths.Normalize(use.Path), root) &&
                        covered.Any(node => use.Span.Offset >= node.Offset && use.Span.Offset + use.Span.Length <= node.Offset + node.Length)) { return; }
                    retry |= bindings.Remove(binding.Name);
                });
                if (retry) { continue; }
            }

            // Hash the retained statements in order. A closed section occupies no position
            // here: its key in the canonical document, not its source ordinal, identifies it.
            var outside = new StringBuilder().Append(document.Schema).Append('\0');
            foreach (var statement in document.Statements) {
                if (statement is LetNode binding && used.Contains(binding)) {
                    outside.Append('L').Append(binding.Name).Append('\0');
                    continue;
                }
                if (statement.Length <= 0 || statement.Offset < 0 || statement.Offset > text.Length - statement.Length) { return null; }
                if (statement is BlockNode block) {
                    var selected = fields.Where(field => ReferenceEquals(field.Block, block)).ToArray();
                    if (selected is [{ Member: null }]) { continue; }
                    if (selected.Length > 0) {
                        var pos = statement.Offset;
                        outside.Append('B').Append(block.Identifier).Append('\0');
                        foreach (var field in selected) {
                            if (field.Statement.Offset < pos) { return null; }
                            Append(pos, field.Statement.Offset);
                            outside.Append('P').Append(field.Key).Append('\0');
                            pos = field.Statement.Offset + field.Statement.Length;
                        }
                        if (pos > statement.Offset + statement.Length) { return null; }
                        Append(pos, statement.Offset + statement.Length);
                        continue;
                    }
                }
                outside.Append('S');
                Append(statement.Offset, statement.Offset + statement.Length);
            }
            return new(document, ContentPin.OfText(outside).Hex, [.. used.Select(static binding => binding.Name).Order(StringComparer.Ordinal)], [.. fields]);

            void Append(int start, int end) => outside.Append(end - start).Append(':').Append(text.AsSpan(start, end - start));
        }

        string Digest(SyntaxNode node, LetNode[] dependencies) {
            var content = new StringBuilder().Append(text.AsSpan(node.Offset, node.Length));
            foreach (var binding in dependencies) {
                content.Append('\0').Append(text.AsSpan(binding.Offset, binding.Length));
            }
            return ContentPin.OfText(content).Hex;
        }
    }

    private static bool IsScalar(WorldModelMember member) {
        if (member.NameField is not null) { return false; }
        var type = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
        return type == typeof(string) ? member.TextPurpose == "literal text" :
            type == typeof(bool) || type == typeof(int) || type == typeof(long) || type == typeof(float) || type == typeof(double);
    }

    private static LetNode[]? Reads(ExpressionNode expression, Dictionary<string, LetNode> bindings) {
        var used = new HashSet<LetNode>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<SyntaxNode>();
        pending.Push(expression);
        while (pending.TryPop(out var next)) {
            switch (next) {
                case LiteralExpressionNode { Unit: null, Value: not null }: break;
                case IdentifierExpressionNode reference when bindings.TryGetValue(reference.Name, out var binding):
                    if (used.Add(binding)) { pending.Push(binding.Value); }
                    break;
                case InterpolatedStringNode or BinaryExpressionNode or ChainExpressionNode or PrefixChainExpressionNode or ConditionalExpressionNode or UnaryExpressionNode:
                    foreach (var child in next.Children()) { pending.Push(child); }
                    break;
                default: return null;
            }
        }
        return [.. used.OrderBy(static item => item.Offset)];
    }

    public static WorldCompiledDeclarations? Index(WorldCompilation compilation, WorldCompiledSource compiled) {
        if (!compiled.EmitsDocument || compiled.Document is not { } json || compilation.Diagnostics.Any() ||
            compiled.Worlds.Count > 0 || compiled.Tests.Count > 0) { return null; }
        try {
            if (Select(compiled.Inputs, compilation.Document, null) is not { } selected ||
                (selected.Fields.Length == 0 && selected.Shape != Closed)) { return null; }
            var sections = new List<Section>();
            var sites = new Site[selected.Fields.Length];
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) { return null; }
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
                var name = reader.GetString()!;
                if (!reader.Read()) { return null; }
                var sectionStart = (int)reader.TokenStartIndex;
                var field = Array.FindIndex(selected.Fields, item => item.Block.Identifier == name);
                if (field < 0) { reader.Skip(); }
                else if (reader.TokenType != JsonTokenType.StartObject) { return null; }
                else if (selected.Fields[field].Member is null) {
                    var start = (int)reader.TokenStartIndex;
                    var keys = selected.Fields[field].Block.Statements.Cast<PropertyNode>().Select(static p => p.Name)
                        .ToHashSet(StringComparer.Ordinal);
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
                        if (!keys.Remove(reader.GetString()!) || !reader.Read() || !Scalar(ref reader)) { return null; }
                    }
                    if (keys.Count != 0 || reader.TokenType != JsonTokenType.EndObject) { return null; }
                    sites[field] = new Site(name, start, (int)reader.BytesConsumed - start, selected.Fields[field].Digest);
                } else {
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
                        var member = reader.GetString()!;
                        var index = Array.FindIndex(selected.Fields, item => item.Block.Identifier == name && item.Member?.Name == member);
                        if (!reader.Read()) { return null; }
                        if (index < 0) { reader.Skip(); continue; }
                        if (!Scalar(ref reader)) { return null; }
                        var start = (int)reader.TokenStartIndex;
                        sites[index] = new Site(selected.Fields[index].Key, start, (int)reader.BytesConsumed - start, selected.Fields[index].Digest);
                    }
                }
                sections.Add(new(name, sectionStart, (int)reader.BytesConsumed - sectionStart));
            }
            if (sites.Any(static site => site.Length == 0)) { return null; }
            return new(selected.Shape, compilation.Json?["imports"] is not null, compilation.EvaluationWork, selected.Bindings, [.. sections], sites);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) {
            return null;
        }

        static bool Scalar(ref Utf8JsonReader reader) => reader.TokenType is JsonTokenType.True or JsonTokenType.False or JsonTokenType.String or JsonTokenType.Number;
    }

    // Literal edits shift the ranges of following declarations and change the digest of the
    // declaration they belong to. Preserve the rest of the proof without a second JSON walk.
    public WorldCompiledDeclarations? Move(WorldCompiledLiteral[] before, WorldCompiledLiteral[] after, CompileInput[] inputs) {
        if (Select(inputs, null, Allowed) is not { } current || current.Shape != Shape || current.Fields.Length != Sites.Length) { return null; }
        var sites = Sites.ToArray();
        for (var i = 0; i < sites.Length; i++) {
            var old = sites[i];
            if (current.Fields.FirstOrDefault(field => field.Key == old.Key) is not { } field) { return null; }
            var start = MoveTo(old.Output);
            sites[i] = new(old.Key, start, MoveTo(old.Output + old.Length) - start, field.Digest);
        }
        var sections = Sections.ToArray();
        for (var i = 0; i < sections.Length; i++) {
            var old = sections[i];
            var start = MoveTo(old.Output);
            sections[i] = new(old.Name, start, MoveTo(old.Output + old.Length) - start);
        }
        return this with { Sites = sites, Sections = sections };

        int MoveTo(int position) {
            var moved = position;
            for (var j = 0; j < before.Length; j++) {
                if (before[j].Output < position) { moved += after[j].Length - before[j].Length; }
            }
            return moved;
        }
    }

    public bool TryEdit(WorldCompiledSource prior, Stream source, int length, out WorldCompiledSource? compiled) {
        compiled = null;
        if (prior.Inputs.Count == 0 || prior.Inputs[0].Kind != CompileInputKind.Content) { return false; }
        var inputs = prior.Inputs.ToArray();
        var input = inputs[0].ReadCurrent();
        if (input == inputs[0] || input.Kind != CompileInputKind.Content) { return false; }
        inputs[0] = input;
        if (!CompileInputs.Stand(inputs) || Select(inputs, null, Allowed) is not { } current || current.Shape != Shape) { return false; }

        var old = Sites.ToDictionary(static site => site.Key, StringComparer.Ordinal);
        var sections = Sections.ToDictionary(static section => section.Name, StringComparer.Ordinal);
        var fields = current.Fields.ToDictionary(static field => field.Key, StringComparer.Ordinal);
        var changed = new List<Field>();
        foreach (var field in current.Fields) {
            if (old.TryGetValue(field.Key, out var site)) {
                if (site.Digest == field.Digest) { continue; }
            } else {
                // An insertion must be an entire new section. A section from any other
                // writer (including a module expansion) would require the ordinary merge.
                if (field.Member is not null || sections.ContainsKey(field.Key)) { return false; }
                sections.Add(field.Key, new Section(field.Key, 0, 0));
            }
            changed.Add(field);
        }
        foreach (var site in Sites) {
            if (!fields.ContainsKey(site.Key) && !sections.Remove(site.Key)) { return false; }
        }

        var replacements = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var work = Work;
        if (changed.Count != 0) {
            var projected = DocumentEvaluationBudget.RunLowering(() => Project(current.Document, [.. changed]));
            if (projected is null || Work + projected.Value.Work > DocumentEvaluationBudget.WorkLimit) { return false; }
            work += projected.Value.Work;
            foreach (var field in changed) {
                var node = projected.Value.Json[field.Block.Identifier];
                if (field.Member is not null) { node = node?[field.Member.Name]; }
                if (node is null) { return false; }
                replacements.Add(field.Key, WorldDefinitionFileSource.Compact(node));
            }
        }

        // Canonicalize the keys once, with empty value slots. Copy the unchanged sections
        // straight from the old stream into the one final document, including on disk hits.
        var keys = new JsonObject();
        foreach (var key in sections.Keys) { keys.Add(key, null); }
        _ = DocumentLowering.Canonicalize(keys);
        var frame = WorldDefinitionFileSource.Compact(keys);
        var size = (long)frame.Length + sections.Values.Sum(static section => (long)section.Length - "null"u8.Length);
        foreach (var (key, value) in replacements) { size += value.Length - old.GetValueOrDefault(key).Length; }
        if (size <= 0 || size > Array.MaxLength) { return false; }

        var bytes = new byte[(int)size];
        var updated = new List<Section>(sections.Count);
        var sites = new List<Site>(current.Fields.Length);
        var literals = new List<WorldCompiledLiteral>();
        var imported = prior.Literals.Where(static literal => literal.Input != 0).ToArray();
        var offset = source.Position;
        var from = 0;
        var at = 0;
        var reader = new Utf8JsonReader(frame);
        if (!reader.Read()) { return false; }
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
            var name = reader.GetString()!;
            if (!reader.Read() || reader.TokenType != JsonTokenType.Null) { return false; }
            var gap = (int)reader.TokenStartIndex - from;
            frame.AsSpan(from, gap).CopyTo(bytes.AsSpan(at));
            at += gap;
            from = (int)reader.BytesConsumed;
            var start = at;
            var section = sections[name];
            if (section.Output < 0 || section.Length < 0 || section.Output > length - section.Length) { return false; }
            if (replacements.TryGetValue(name, out var complete)) {
                sites.Add(new(name, start, complete.Length, fields[name].Digest));
                complete.CopyTo(bytes.AsSpan(at));
                at += complete.Length;
            } else {
                var position = section.Output;
                var end = position + section.Length;
                foreach (var site in Sites.Where(site => site.Output >= section.Output && site.Output < end).OrderBy(static site => site.Output)) {
                    if (site.Output < position || site.Length <= 0 || site.Output > end - site.Length) { return false; }
                    if (!replacements.TryGetValue(site.Key, out var replacement)) {
                        sites.Add(site with { Output = at + (site.Output - position) });
                        continue;
                    }
                    Copy(position, site.Output);
                    sites.Add(new(site.Key, at, replacement.Length, fields[site.Key].Digest));
                    replacement.CopyTo(bytes.AsSpan(at));
                    at += replacement.Length;
                    position = site.Output + site.Length;
                }
                Copy(position, end);
            }
            updated.Add(new(name, start, at - start));
        }
        if (sites.Count != fields.Count || literals.Count != imported.Length || frame.Length - from != bytes.Length - at) { return false; }
        frame.AsSpan(from).CopyTo(bytes.AsSpan(at));
        compiled = prior with {
            Document = bytes,
            Inputs = inputs,
            Literals = [.. literals],
            Declarations = this with { Work = work, Sections = [.. updated], Sites = [.. sites] },
        };
        return true;

        // A retained imported literal keeps its source position. Local positions may have
        // moved, so later root edits use the declaration index until the next full compile.
        void Copy(int begin, int end) {
            if (begin == end) { return; }
            source.Position = offset + begin;
            source.ReadExactly(bytes.AsSpan(at, end - begin));
            foreach (var literal in imported) {
                if (literal.Output >= begin && literal.Output <= end - literal.Length) {
                    literals.Add(literal with { Output = at + (literal.Output - begin) });
                }
            }
            at += end - begin;
        }
    }

    // Use the ordinary lowering, model conversion and diagnostics for the selected declarations.
    // A refusal always repeats the complete compilation for its original file and source spans.
    private (JsonObject Json, long Work)? Project(DocumentNode document, Field[] changed) {
        var selected = new List<StatementNode>();
        foreach (var statement in document.Statements) {
            if (statement is LetNode binding && changed.Any(field => field.Dependencies.Any(dependency => ReferenceEquals(dependency, binding)))) {
                selected.Add(binding);
            } else if (statement is BlockNode block) {
                var affected = changed.Where(item => ReferenceEquals(item.Block, block)).ToArray();
                if (affected.Length == 0) { continue; }
                selected.Add(affected[0].Member is null ? block : block with { Statements = [.. affected.Select(static field => field.Statement)] });
            }
        }
        var diagnostics = new DiagnosticBag();
        var map = new SourceMap();
        var lower = WorldDocumentEmitter.LowerWithDiagnostics(document with { Statements = selected }, diagnostics: diagnostics, sourceMap: map);
        if (lower.Value is not { } json || diagnostics.Any()) { return null; }
        if (Imports) { json["imports"] = new JsonArray(); }
        WorldDocumentMembers.Canonicalize(json, map, diagnostics, basePath: null, programs: new Dictionary<string, WorldShadeLowering.ProgramJson>());
        return diagnostics.Any() ? null : (json, lower.EvaluationWork);
    }
}
