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

// Only generic model fields with closed scalar expressions qualify. The shape digest covers
// every byte outside them, including imports and surrounding syntax, and the ordered names of
// the holes. Each output's own digest includes every binding it reads, transitively.
internal sealed record WorldCompiledDeclarations(string Shape, bool Imports, long Work, string[] Bindings, WorldCompiledDeclarations.Site[] Sites) {
    internal readonly record struct Site(int Output, int Length, string Digest);
    private sealed record Field(BlockNode Block, PropertyNode? Member, LetNode[] Dependencies, string Digest) {
        public StatementNode Statement => (StatementNode?)Member ?? Block;
    }
    private sealed record Selection(DocumentNode Document, string Shape, string[] Bindings, Field[] Fields);

    public long RetainedBytes => (Shape.Length * sizeof(char)) + Bindings.Sum(static name => (long)name.Length * sizeof(char)) +
        Sites.Sum(static site => 2L * sizeof(int) + (site.Digest.Length * sizeof(char)));

    // The parse and its source text live only during this call, even on the persistent path.
    private static Selection? Select(IReadOnlyList<CompileInput> inputs, DocumentNode? expanded, string[]? allowed) {
        if (inputs.Count == 0 || inputs[0].Kind != CompileInputKind.Content) { return null; }
        var bytes = CompileInputs.ReadAllBytes(inputs[0].Path);
        if (ContentPin.Compute(bytes).Hex != inputs[0].ContentHash || bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) { return null; }
        var text = Encoding.UTF8.GetString(bytes);
        if (!bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text))) { return null; }
        var parse = PuckParser.ParseDocumentWithDiagnostics(text, vocabulary: WorldDocumentVocabulary.Instance);
        if (parse.Value is not { } document || parse.Diagnostics.Any()) { return null; }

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
        if (blocks.Count == 0) { return null; }

        // A binding used outside the projection would also change an unselected declaration.
        // Exclude such bindings and recompute the closure, including uses in other bindings.
        while (true) {
            var fields = new List<Field>();
            var used = new HashSet<LetNode>(ReferenceEqualityComparer.Instance);
            foreach (var block in blocks) {
                var model = WorldModelShape.Of(typeof(WorldDefinition))?.Members.FirstOrDefault(m => m.Name == block.Identifier);
                if (model is null || WorldModelShape.Of(model.Type) is not { } shape) { continue; }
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
            if (fields.Count == 0) { return null; }
            var outside = new StringBuilder();
            var order = new StringBuilder();
            var at = 0;
            foreach (var statement in fields.Select(static field => field.Statement).Concat(used).OrderBy(static item => item.Offset)) {
                if (statement.Offset < at || statement.Length <= 0 || statement.Offset > text.Length - statement.Length) { return null; }
                var gap = text.AsSpan(at, statement.Offset - at);
                outside.Append(gap.Length).Append(':').Append(gap);
                if (statement is LetNode binding) { order.Append('L').Append(binding.Name); }
                else {
                    var slot = fields.Single(f => ReferenceEquals(f.Statement, statement));
                    order.Append('B').Append(slot.Block.Identifier).Append('\0').Append(slot.Member?.Name);
                }
                order.Append('\0');
                at = statement.Offset + statement.Length;
            }
            outside.Append(text.AsSpan(at));
            var gaps = outside.ToString();
            var retry = false;
            foreach (var binding in used) {
                if (!gaps.Contains(binding.Name, StringComparison.Ordinal)) { continue; }
                bindings.Remove(binding.Name);
                retry = true;
            }
            if (!retry && used.Count != 0 && expanded is not null) {
                // Use the compiler's lexical reference walk, including operands, interpolations and
                // exports. A template with a matching name alone does not read a value binding.
                var root = Puck.Abstractions.PuckPaths.Normalize(inputs[0].Path);
                var symbols = new DocumentSymbols(expanded, root, WorldDocumentVocabulary.Instance);
                var own = used.ToDictionary(static binding => binding.Offset);
                symbols.VisitReferences((definition, use) => {
                    if (definition.Kind != "let" || !own.TryGetValue(definition.Span.Offset, out var binding) ||
                        Puck.Abstractions.PuckPaths.Comparer.Equals(Puck.Abstractions.PuckPaths.Normalize(use.Path), root)) { return; }
                    bindings.Remove(binding.Name);
                    retry = true;
                });
                // The imported syntax has now been checked. Subsequent passes only remove bindings.
                expanded = null;
            }
            if (retry) { continue; }
            outside.Append('\0').Append(order);
            return new(document, ContentPin.OfText(outside).Hex, [.. used.Select(static binding => binding.Name).Order(StringComparer.Ordinal)], [.. fields]);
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
                case BinaryExpressionNode or ChainExpressionNode or PrefixChainExpressionNode or ConditionalExpressionNode or UnaryExpressionNode:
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
            if (Select(compiled.Inputs, compilation.Document, null) is not { } selected) { return null; }
            var sites = new Site[selected.Fields.Length];
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) { return null; }
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
                var name = reader.GetString()!;
                if (!reader.Read()) { return null; }
                var field = Array.FindIndex(selected.Fields, item => item.Block.Identifier == name);
                if (field < 0) { reader.Skip(); continue; }
                if (reader.TokenType != JsonTokenType.StartObject) { return null; }
                if (selected.Fields[field].Member is null) {
                    var start = (int)reader.TokenStartIndex;
                    var keys = selected.Fields[field].Block.Statements.Cast<PropertyNode>().Select(static p => p.Name)
                        .ToHashSet(StringComparer.Ordinal);
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
                        if (!keys.Remove(reader.GetString()!) || !reader.Read() || !Scalar(ref reader)) { return null; }
                    }
                    if (keys.Count != 0 || reader.TokenType != JsonTokenType.EndObject) { return null; }
                    sites[field] = new Site(start, (int)reader.BytesConsumed - start, selected.Fields[field].Digest);
                } else {
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
                        var member = reader.GetString()!;
                        var index = Array.FindIndex(selected.Fields, item => item.Block.Identifier == name && item.Member?.Name == member);
                        if (!reader.Read()) { return null; }
                        if (index < 0) { reader.Skip(); continue; }
                        if (!Scalar(ref reader)) { return null; }
                        var start = (int)reader.TokenStartIndex;
                        sites[index] = new Site(start, (int)reader.BytesConsumed - start, selected.Fields[index].Digest);
                    }
                }
            }
            if (sites.Any(static site => site.Length == 0)) { return null; }
            return new(selected.Shape, compilation.Json?["imports"] is not null, compilation.EvaluationWork, selected.Bindings, sites);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) {
            return null;
        }

        static bool Scalar(ref Utf8JsonReader reader) => reader.TokenType is JsonTokenType.True or JsonTokenType.False or JsonTokenType.String or JsonTokenType.Number;
    }

    // Literal edits shift the ranges of following declarations and change the digest of the
    // declaration they belong to. Preserve the rest of the proof without a second JSON walk.
    public WorldCompiledDeclarations? Move(WorldCompiledLiteral[] before, WorldCompiledLiteral[] after, CompileInput[] inputs) {
        if (Select(inputs, null, Bindings) is not { } current || current.Shape != Shape || current.Fields.Length != Sites.Length) { return null; }
        var sites = Sites.ToArray();
        for (var i = 0; i < sites.Length; i++) {
            var old = sites[i];
            var moved = old;
            for (var j = 0; j < before.Length; j++) {
                var delta = after[j].Length - before[j].Length;
                if (before[j].Output < old.Output) { moved = moved with { Output = moved.Output + delta }; }
                else if (before[j].Output - old.Output < old.Length) { moved = moved with { Length = moved.Length + delta, Digest = current.Fields[i].Digest }; }
            }
            sites[i] = moved;
        }
        return this with { Sites = sites };
    }

    public bool TryEdit(WorldCompiledSource prior, Stream source, int length, out WorldCompiledSource? compiled) {
        compiled = null;
        if (prior.Inputs.Count == 0 || prior.Inputs[0].Kind != CompileInputKind.Content) { return false; }
        var inputs = prior.Inputs.ToArray();
        var input = inputs[0].ReadCurrent();
        if (input == inputs[0] || input.Kind != CompileInputKind.Content) { return false; }
        inputs[0] = input;
        if (!CompileInputs.Stand(inputs) || Select(inputs, null, Bindings) is not { } current || current.Shape != Shape ||
            current.Fields.Length != Sites.Length) { return false; }

        var changed = Enumerable.Range(0, Sites.Length).Where(i => Sites[i].Digest != current.Fields[i].Digest).ToArray();
        if (changed.Length == 0) { return false; }
        var selected = changed.Select(i => current.Fields[i]).ToArray();
        var projected = DocumentEvaluationBudget.RunLowering(() => Project(current.Document, selected));
        if (projected is null || Work + projected.Value.Work > DocumentEvaluationBudget.WorkLimit) { return false; }
        var replacements = new Dictionary<int, byte[]>();
        var size = (long)length;
        foreach (var index in changed) {
            var field = current.Fields[index];
            var node = projected.Value.Json[field.Block.Identifier];
            if (field.Member is not null) { node = node?[field.Member.Name]; }
            if (node is null) { return false; }
            var value = WorldDefinitionFileSource.Compact(node);
            replacements[index] = value;
            size += value.Length - Sites[index].Length;
        }
        if (size <= 0 || size > Array.MaxLength) { return false; }

        var bytes = new byte[(int)size];
        var sites = Sites.ToArray();
        var offset = source.Position;
        var from = 0;
        var at = 0;
        foreach (var index in Enumerable.Range(0, Sites.Length).OrderBy(i => Sites[i].Output)) {
            var old = Sites[index];
            if (old.Output < from || old.Length <= 0 || old.Output > length - old.Length) { return false; }
            var start = at + (old.Output - from);
            sites[index] = old with { Output = start };
            if (!replacements.TryGetValue(index, out var value)) { continue; }
            source.ReadExactly(bytes.AsSpan(at, old.Output - from));
            value.CopyTo(bytes.AsSpan(start));
            sites[index] = new Site(start, value.Length, current.Fields[index].Digest);
            at = start + value.Length;
            from = old.Output + old.Length;
            source.Position = offset + from;
        }
        source.ReadExactly(bytes.AsSpan(at));

        // Root source positions have changed. Imported literals outside replaced sections
        // still have their old source positions and follow the same output shifts.
        var literals = new List<WorldCompiledLiteral>();
        foreach (var literal in prior.Literals) {
            if (literal.Input == 0) { continue; }
            var atByte = literal.Output;
            foreach (var index in changed) {
                var old = Sites[index];
                if (literal.Output < old.Output) { continue; }
                if (literal.Output - old.Output < old.Length) { return false; }
                atByte += sites[index].Length - old.Length;
            }
            literals.Add(literal with { Output = atByte });
        }
        compiled = prior with {
            Document = bytes,
            Inputs = inputs,
            Literals = [.. literals],
            Declarations = this with { Work = Work + projected.Value.Work, Sites = sites },
        };
        return true;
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
