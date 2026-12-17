using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>
/// Compiles every edit into one assembly beside the original code, each behind a check of its number: a mutant
/// schema. A run names the active edit in <see cref="ActiveVariable"/> and leaves the rest as they were, so one
/// compile serves every edit and no two runs need different binaries. While <see cref="HitsVariable"/> names a
/// directory, each check also records the xUnit test method that reached it (or <c>*</c> outside any test, as in a
/// fixture or a child process), so each edit can be judged by just the tests that execute it.
/// </summary>
public sealed class MutationSchema {
    /// <summary>The environment variable that holds the number of the active edit.</summary>
    public const string ActiveVariable = "PUCK_MUTANT";
    /// <summary>The environment variable that holds the directory for reach records.</summary>
    public const string HitsVariable = "PUCK_MUTANT_HITS";
    /// <summary>The method name a record carries for a check reached outside any test.</summary>
    public const string Unattributed = "*";

    private const string Annotation = "puck-mutant";
    private const string Switch = "global::Puck.MutationSchema.Mutants.Is";

    private MutationSchema(Compilation compilation, IReadOnlyList<Mutation> compiled, IReadOnlyDictionary<int, string> invalid, IReadOnlyDictionary<int, string> unrepresented, int rounds) {
        Compilation = compilation;
        Compiled = compiled;
        Invalid = invalid;
        Rounds = rounds;
        Unrepresented = unrepresented;
    }

    /// <summary>The compilation holding every edit that compiles.</summary>
    public Compilation Compilation { get; }
    /// <summary>The edits the schema holds.</summary>
    public IReadOnlyList<Mutation> Compiled { get; }
    /// <summary>Each edit that does not compile even alone, with its first error: no mutant at all.</summary>
    public IReadOnlyDictionary<int, string> Invalid { get; }
    /// <summary>Each edit that compiles alone but not inside the schema, with the error it caused there: a real mutant this
    /// measurement cannot run.</summary>
    public IReadOnlyDictionary<int, string> Unrepresented { get; }
    /// <summary>How many compilations it took to leave out every edit that does not compile.</summary>
    public int Rounds { get; }

    /// <summary>Builds the schema, leaving out each edit the compiler rejects until the rest compile together.</summary>
    public static MutationSchema Build(Compilation original, IReadOnlyList<Mutation> mutations, CancellationToken cancellationToken) {
        // Warnings stay warnings: a mutant that compiles is a mutant, whatever the project makes of its style.
        var options = original.Options.WithGeneralDiagnosticOption(value: ReportDiagnostic.Default).WithSpecificDiagnosticOptions(ImmutableDictionary<string, ReportDiagnostic>.Empty);
        var baseline = original.WithOptions(options: options).AddSyntaxTrees(trees: CSharpSyntaxTree.ParseText(
            cancellationToken: cancellationToken,
            options: (CSharpParseOptions)original.SyntaxTrees.First().Options,
            path: "PuckMutationSchema.g.cs",
            text: Recorder
        ));
        var active = mutations.ToDictionary(keySelector: static mutation => mutation.Id);
        var left = new Dictionary<int, string>();

        for (var round = 1; ; round++) {
            cancellationToken.ThrowIfCancellationRequested();
            var compilation = baseline;
            var rewritten = new Dictionary<SyntaxTree, SyntaxTree>();

            foreach (var group in active.Values.GroupBy(keySelector: static mutation => mutation.Tree)) {
                var tree = group.Key;
                var root = new Rewriter(mutations: group).Visit(node: tree.GetRoot(cancellationToken: cancellationToken))!;
                var changed = tree.WithRootAndOptions(options: tree.Options, root: root);

                rewritten[changed] = tree;
                compilation = compilation.ReplaceSyntaxTree(newTree: changed, oldTree: tree);
            }

            var blamed = new Dictionary<int, string>();

            foreach (var tree in rewritten.Keys) {
                var root = tree.GetRoot(cancellationToken: cancellationToken);
                var errors = compilation.GetSemanticModel(syntaxTree: tree).GetDiagnostics(cancellationToken: cancellationToken)
                    .Where(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error))
                    .OrderBy(keySelector: static diagnostic => diagnostic.Location.SourceSpan.Start)
                    .ToArray();

                // An error inside an edit is that edit's own, unless it names a variable an edit elsewhere in the member
                // declares. An error outside every edit can be the echo of one inside, so blame it only in a member that
                // has no other error this round, and only the member's first.
                var settled = new HashSet<SyntaxNode>();

                foreach (var error in errors) {
                    var member = Member(error: error, root: root);
                    var owner = Owner(error: error, root: root);
                    var declaring = ((member is null) ? [] : Declaring(error: error, member: member));
                    int[] culprits = ((declaring.Length > 0) && ((owner is null) || !declaring.Contains(value: owner)))
                        ? [.. declaring.Select(selector: Number)]
                        : ((owner is not null) ? [Number(node: owner)] : []);

                    if (culprits.Length == 0) { continue; }
                    foreach (var id in culprits) { _ = blamed.TryAdd(key: id, value: error.ToString()); }
                    if (member is not null) { _ = settled.Add(item: member); }
                }
                foreach (var error in errors.Where(predicate: error => (Owner(error: error, root: root) is null))) {
                    if ((Member(error: error, root: root) is not { } member) || !settled.Add(item: member)) { continue; }
                    foreach (var id in Blame(member: member)) {
                        _ = blamed.TryAdd(key: id, value: error.ToString());
                    }
                }
            }
            if (blamed.Count == 0) {
                var compiled = active.Values.OrderBy(keySelector: static mutation => mutation.Id).ToArray();
                var alone = left.ToDictionary(keySelector: static pair => pair.Key, elementSelector: pair => Alone(cancellationToken: cancellationToken, mutation: mutations.First(predicate: mutation => (mutation.Id == pair.Key)), original: baseline));

                return new MutationSchema(
                    compilation: compilation,
                    compiled: compiled,
                    invalid: left.Where(predicate: pair => (alone[pair.Key] is not null)).ToDictionary(keySelector: static pair => pair.Key, elementSelector: pair => alone[pair.Key]!),
                    rounds: round,
                    unrepresented: left.Where(predicate: pair => (alone[pair.Key] is null)).ToDictionary(keySelector: static pair => pair.Key, elementSelector: static pair => pair.Value)
                );
            }
            foreach (var (id, reason) in blamed) {
                _ = active.Remove(key: id);
                left[id] = reason;
            }
        }
    }
    /// <summary>Writes the schema to <paramref name="assembly"/>, or returns the first error.</summary>
    public string? Emit(string assembly, CancellationToken cancellationToken) {
        using var image = new MemoryStream();
        var result = Compilation.Emit(cancellationToken: cancellationToken, peStream: image);

        if (!result.Success) {
            return result.Diagnostics.First(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error)).ToString();
        }
        AtomicFile.WriteAllBytes(bytes: image.GetBuffer().AsSpan(length: (int)image.Length, start: 0), path: assembly);

        return null;
    }

    // The first error of the edit alone in its own file, or null when it compiles there.
    private static string? Alone(Mutation mutation, Compilation original, CancellationToken cancellationToken) {
        var tree = mutation.Tree.WithChangedText(newText: mutation.Tree.GetText(cancellationToken: cancellationToken).WithChanges(changes: mutation.Edit));
        var compilation = original.ReplaceSyntaxTree(newTree: tree, oldTree: mutation.Tree);

        return compilation.GetSemanticModel(syntaxTree: tree).GetDiagnostics(cancellationToken: cancellationToken)
            .FirstOrDefault(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error))?.ToString();
    }
    private static SyntaxNode? Owner(Diagnostic error, SyntaxNode root) =>
        root.FindToken(position: error.Location.SourceSpan.Start).Parent?.AncestorsAndSelf().FirstOrDefault(predicate: static node => node.HasAnnotations(annotationKind: Annotation));
    private static SyntaxNode? Member(Diagnostic error, SyntaxNode root) =>
        root.FindToken(position: error.Location.SourceSpan.Start).Parent?.AncestorsAndSelf().FirstOrDefault(predicate: static node => node is MemberDeclarationSyntax);
    // The flipped, swapped or skipped code of the member that declares the variable an error names: the edit that left it
    // unassigned or undeclared.
    private static SyntaxNode[] Declaring(Diagnostic error, SyntaxNode member) {
        var name = System.Text.RegularExpressions.Regex.Match(input: error.GetMessage(formatProvider: System.Globalization.CultureInfo.InvariantCulture), pattern: "'([^']+)'").Groups[1].Value;

        return (name.Length == 0) ? [] : [.. member.DescendantNodes().Where(predicate: node => (node.HasAnnotations(annotationKind: Annotation) &&
            (node is ParenthesizedExpressionSyntax or IfStatementSyntax { Statement: BlockSyntax }) &&
            node.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Any(predicate: designation => (designation.Identifier.Text == name))))];
    }
    // An error outside every edit that names no variable an edit declares: the member's flipped loop conditions (a
    // constant one decides whether code after the loop is reachable), or failing that every edit of the member.
    private static IEnumerable<int> Blame(SyntaxNode member) {
        var edits = member.DescendantNodes().Where(predicate: static node => node.HasAnnotations(annotationKind: Annotation)).ToArray();
        var loops = edits.Where(predicate: static node => (node.Parent is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax)).ToArray();

        return ((loops.Length > 0) ? loops : edits).Select(selector: Number);
    }
    private static int Number(SyntaxNode node) => int.Parse(provider: System.Globalization.CultureInfo.InvariantCulture, s: node.GetAnnotations(annotationKind: Annotation).First().Data!);

    // Each edit wraps its node after the node's own descendants have been wrapped. A chosen alternative is built from the
    // original node, so the code inside it is never wrapped twice and the schema grows with depth, not exponentially.
    private sealed class Rewriter(IEnumerable<Mutation> mutations) : CSharpSyntaxRewriter {
        private readonly ILookup<SyntaxNode, Mutation> m_sites = mutations.ToLookup(keySelector: static mutation => mutation.Node);

        public override SyntaxNode? Visit(SyntaxNode? node) {
            var visited = base.Visit(node: node);

            if ((node is null) || (visited is null)) { return visited; }
            // A swap or a choice rebuilds the node itself, so it applies before a flip wraps the result.
            foreach (var mutation in m_sites[node].OrderBy(keySelector: static mutation => (mutation.Form == MutationForm.Flip))) {
                var check = SyntaxFactory.ParseExpression(text: $"{Switch}({mutation.Id})");
                var bare = visited.WithoutTrivia();
                SyntaxNode wrapped = mutation.Form switch {
                    MutationForm.Flip => SyntaxFactory.ParenthesizedExpression(expression: SyntaxFactory.BinaryExpression(
                        kind: SyntaxKind.ExclusiveOrExpression,
                        left: check,
                        right: SyntaxFactory.ParenthesizedExpression(expression: (ExpressionSyntax)bare)
                    )),
                    MutationForm.Choose => SyntaxFactory.ParenthesizedExpression(expression: SyntaxFactory.ConditionalExpression(
                        condition: check,
                        whenFalse: SyntaxFactory.ParenthesizedExpression(expression: (ExpressionSyntax)bare),
                        whenTrue: SyntaxFactory.ParenthesizedExpression(expression: (ExpressionSyntax)mutation.Alternative!.WithoutTrivia())
                    )),
                    MutationForm.Swap => Swap(check: check, expression: (BinaryExpressionSyntax)bare, id: mutation.Id),
                    MutationForm.Skip => SyntaxFactory.IfStatement(
                        condition: SyntaxFactory.PrefixUnaryExpression(kind: SyntaxKind.LogicalNotExpression, operand: check),
                        statement: SyntaxFactory.Block(statements: SyntaxFactory.SingletonList(node: (StatementSyntax)bare))
                    ),
                    // The early exit alone carries the edit's mark, so an error elsewhere in the method is not blamed on it.
                    MutationForm.Leave => ((BlockSyntax)bare).WithStatements(statements: ((BlockSyntax)bare).Statements.Insert(
                        index: 0,
                        node: SyntaxFactory.IfStatement(condition: check, statement: (BlockSyntax)mutation.Alternative!).WithAdditionalAnnotations(annotations: Mark(mutation: mutation))
                    )),
                    _ => throw new InvalidOperationException(message: $"Unknown form {mutation.Form}."),
                };

                visited = wrapped.WithTriviaFrom(node: visited);
                if (mutation.Form != MutationForm.Leave) {
                    visited = visited.WithAdditionalAnnotations(annotations: Mark(mutation: mutation));
                }
            }
            return visited;
        }

        // a && b is (a ? b : a) and a || b is (a ? a : b): flip a's test to swap them, reading a once into a pattern
        // variable of the edit's own, and leave b where the short circuit put it.
        private static ExpressionSyntax Swap(ExpressionSyntax check, BinaryExpressionSyntax expression, int id) {
            var name = $"__mutant{id.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}";
            var held = SyntaxFactory.IdentifierName(identifier: SyntaxFactory.Identifier(text: name));
            var right = SyntaxFactory.ParenthesizedExpression(expression: expression.Right.WithoutTrivia());
            // A var pattern always matches, so the test is the held value's, read after the match.
            var test = SyntaxFactory.ParenthesizedExpression(expression: SyntaxFactory.BinaryExpression(
                kind: SyntaxKind.LogicalAndExpression,
                left: SyntaxFactory.ParenthesizedExpression(expression: SyntaxFactory.IsPatternExpression(
                    expression: SyntaxFactory.ParenthesizedExpression(expression: expression.Left.WithoutTrivia()),
                    pattern: SyntaxFactory.VarPattern(designation: SyntaxFactory.SingleVariableDesignation(identifier: SyntaxFactory.Identifier(text: name)))
                )),
                right: SyntaxFactory.ParenthesizedExpression(expression: SyntaxFactory.BinaryExpression(kind: SyntaxKind.ExclusiveOrExpression, left: held, right: check))
            ));
            var and = expression.IsKind(kind: SyntaxKind.LogicalAndExpression);

            return SyntaxFactory.ParenthesizedExpression(expression: SyntaxFactory.ConditionalExpression(
                condition: test,
                whenFalse: (and ? held : right),
                whenTrue: (and ? right : held)
            ));
        }
        private static SyntaxAnnotation Mark(Mutation mutation) => new(data: mutation.Id.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), kind: Annotation);
    }

    // Compiled into the schema: the switch every edit reads, and in a reach run the record of who reached it. The active
    // number is a field so a law can choose it per load; a run reads it once from the environment.
    private const string Recorder = """
        #nullable enable
        namespace Puck.MutationSchema {
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            internal static class Mutants {
                internal static int Active = Parse(global::System.Environment.GetEnvironmentVariable("PUCK_MUTANT"));
                internal static string? Hits = global::System.Environment.GetEnvironmentVariable("PUCK_MUTANT_HITS");
                private static readonly object s_gate = new object();
                private static readonly global::System.Collections.Concurrent.ConcurrentDictionary<long, byte> s_seen = new global::System.Collections.Concurrent.ConcurrentDictionary<long, byte>();
                private static int s_next;
                private static readonly global::System.Collections.Concurrent.ConcurrentDictionary<string, int> s_tests = new global::System.Collections.Concurrent.ConcurrentDictionary<string, int>(global::System.StringComparer.Ordinal);
                private static global::System.Reflection.PropertyInfo? s_current;
                private static bool s_looked;
                private static global::System.IO.StreamWriter? s_writer;
                [global::System.ThreadStatic] private static object? t_context;
                [global::System.ThreadStatic] private static string? t_test;
                [global::System.ThreadStatic] private static int t_index;

                public static bool Is(int id) {
                    if (Hits is not null) { Hit(id); }
                    return (id == Active);
                }

                private static int Parse(string? value) => int.TryParse(value, global::System.Globalization.NumberStyles.None, global::System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : -1;

                private static void Hit(int id) {
                    if (!s_looked) {
                        s_current = global::System.Type.GetType("Xunit.TestContext, xunit.v3.core", false)?.GetProperty("Current", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Static);
                        s_looked = true;
                    }
                    var context = s_current?.GetValue(null);

                    if ((context is null) || !ReferenceEquals(context, t_context) || (t_test is null)) {
                        t_context = context;
                        t_test = Name(context);
                        t_index = s_tests.GetOrAdd(t_test, static _ => global::System.Threading.Interlocked.Increment(ref s_next));
                    }
                    if (s_seen.TryAdd(((long)t_index << 32) | (uint)id, 0)) {
                        lock (s_gate) {
                            s_writer ??= new global::System.IO.StreamWriter(new global::System.IO.FileStream(
                                global::System.IO.Path.Combine(Hits!, global::System.Environment.ProcessId.ToString(global::System.Globalization.CultureInfo.InvariantCulture) + "-" + global::System.Guid.NewGuid().ToString("N") + ".hits"),
                                global::System.IO.FileMode.CreateNew, global::System.IO.FileAccess.Write, global::System.IO.FileShare.Read)) { AutoFlush = true };
                            s_writer.Write(id);
                            s_writer.Write('\t');
                            s_writer.WriteLine(t_test);
                        }
                    }
                }

                private static string Name(object? context) {
                    var method = Read(context, "TestMethod");
                    var name = Read(method, "MethodName") as string;
                    var type = Read(Read(method, "TestClass"), "TestClassName") as string;

                    return ((name is null) || (type is null)) ? "*" : (type + "." + name);
                }

                private static object? Read(object? value, string name) {
                    if (value is null) { return null; }
                    var type = value.GetType();
                    var property = type.GetProperty(name);

                    if (property is null) {
                        foreach (var face in type.GetInterfaces()) {
                            if ((property = face.GetProperty(name)) is not null) { break; }
                        }
                    }
                    return property?.GetValue(value);
                }
            }
        }
        """;
}
