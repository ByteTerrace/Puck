using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Puck.Analyzers.NamedTypes;

namespace Puck.Analyzers;

/// <summary>
/// HOT001, HOT002 and HOT003: allocations a runtime path makes on every call or every pass of a loop that the code's
/// shape alone proves. A project is held to the rules when it sets the MSBuild property <c>PuckHotPathRule</c> to
/// <c>true</c>; a test assembly (one that references xUnit v3) never is.
/// <para>
/// HOT001 reports a lambda passed to <c>List&lt;T&gt;.Sort</c>, <c>Array.Sort</c> or <c>MemoryExtensions.Sort</c> that
/// captures a local, a parameter or <c>this</c> from outside it: such a lambda allocates its delegate, and with a
/// captured local its closure, on every call. A lambda that captures nothing is cached by the compiler and passes.
/// </para>
/// <para>
/// HOT002 reports a string that is new on every pass of a loop's body and is used only as a lookup key (a
/// dictionary's <c>TryGetValue</c>, <c>ContainsKey</c> or indexer read, a set's <c>Contains</c>) or as one side of a
/// string comparison. Such a string is garbage as soon as the lookup returns. A string is new when it is the
/// <c>ToString</c> of a floating-point number, a decimal or a <c>Guid</c>, whose spellings the runtime never caches, or an
/// interpolation formatted through the default handler (it has a hole of a type other than string) whose text cannot be
/// empty. A string that is kept, written or returned passes, since the rule cannot tell output from waste. An
/// interpolation the compiler hands to another interpolated-string handler passes. So does a string made in an async
/// method, whose loops wait on I/O; under a branch of the body (an <c>if</c> or <c>?:</c> arm, a switch case, the right
/// side of <c>&amp;&amp;</c>, <c>||</c> or <c>??</c>), a <c>throw</c> or a <c>catch</c>; or inside a lambda or local
/// function, which the loop does not run itself.
/// </para>
/// <para>
/// HOT003 reports a LINQ materialisation (<c>ToArray</c>, <c>ToList</c>, <c>ToHashSet</c>, <c>ToDictionary</c>,
/// <c>ToLookup</c>, <c>Distinct</c>, <c>OrderBy</c>, <c>OrderByDescending</c>) that runs on every call of a method a
/// method marked <c>[HotPath]</c> reaches on every call of it. The mark (<c>build/HotPathAttribute.cs</c>) names an
/// entry point of the work a steady frame or tick repeats; the rule follows its calls to methods of the same
/// compilation, each made outside any branch, lambda, <c>throw</c> or <c>catch</c>, so a call or a materialisation a
/// frame may skip never reports. A method that is not asked for every frame carries no mark and is not held.
/// </para>
/// The rules read the compiler's operations, so they report only shapes that allocate on every call or pass. HOT001 and
/// HOT002 cannot see an allocation behind a call, and read a loop's body only, never its condition or increment; HOT003
/// follows direct calls to methods of its own compilation and no virtual, interface or delegate call.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HotPathAllocationAnalyzer : DiagnosticAnalyzer {
    /// <summary>The MSBuild property, surfaced to the analyzer as a compiler-visible property, that holds a project to
    /// the rules.</summary>
    public const string RuleProperty = "build_property.PuckHotPathRule";

    private const string Category = "Puck.HotPath";
    // The mark linked into every project as source (build/HotPathAttribute.cs), matched by name.
    private const string HotPathMark = "Puck.HotPathAttribute";

    /// <summary>HOT001: a capturing lambda is passed to a sort.</summary>
    public static readonly DiagnosticDescriptor Hot001CapturingSortComparison = new(
        id: "HOT001",
        title: "A sort takes a capturing lambda",
        messageFormat: "The comparison passed to '{0}' captures '{1}', so every call allocates its delegate; sort by precomputed keys or pass a struct IComparer<T>",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A lambda that captures state allocates a delegate, and for a captured local a closure, each time the sort runs. Precomputing each element's key and sorting keys with items, or a struct comparer through Span.Sort, sorts with no allocation."
    );
    /// <summary>HOT002: a loop makes a string on every pass only to look it up or compare it.</summary>
    public static readonly DiagnosticDescriptor Hot002StringInLoop = new(
        id: "HOT002",
        title: "A loop makes a string only to look it up or compare it",
        messageFormat: "{0} makes a new string on every pass of the loop only for {1}; key by the value itself, look up a span (GetAlternateLookup), or build the text once outside the loop",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A string that ToString or an interpolation makes and that is used only as a lookup key or one side of a comparison is garbage the moment the lookup returns. Keying by the value, an alternate span lookup, or a string made once outside the loop does the same work without allocating."
    );

    /// <summary>HOT003: a method reached on every call of a method marked as run every frame materialises a LINQ result on
    /// every call.</summary>
    public static readonly DiagnosticDescriptor Hot003MaterialisedEveryFrame = new(
        id: "HOT003",
        title: "A method run every frame materialises a LINQ result",
        messageFormat: "'{0}' in '{1}' builds a buffer, a set or an iterator on every call, and '{1}' runs on every call of the every-frame method '{2}'; walk the source with a foreach, or fill a list or set the owner keeps and clears",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd],
        description: "A method marked [HotPath] runs every frame or tick. A LINQ ToArray, ToList, ToHashSet, ToDictionary, ToLookup, Distinct, OrderBy or OrderByDescending that it, or a method it calls on every call, makes outside any branch, lambda, throw or catch allocates on every frame. Walking the source directly, or filling a collection the owner keeps and clears, does the same work with no steady allocation."
    );

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Hot001CapturingSortComparison, Hot002StringInLoop, Hot003MaterialisedEveryFrame);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context) {
        context.ConfigureGeneratedCodeAnalysis(analysisMode: GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(action: start => {
            if (
                !start.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(key: RuleProperty, value: out var held) ||
                !string.Equals(a: held?.Trim(), b: "true", comparisonType: StringComparison.OrdinalIgnoreCase)
            ) {
                return;
            }
            if (start.Compilation.GetTypeByMetadataName(fullyQualifiedMetadataName: "Xunit.v3.IFactAttribute") is not null) {
                return;
            }

            start.RegisterOperationAction(action: AnalyzeInvocation, operationKinds: OperationKind.Invocation);
            start.RegisterOperationAction(action: AnalyzeInterpolation, operationKinds: OperationKind.InterpolatedString);
            RegisterEveryFrame(start: start);
        });
    }

    // HOT003 reads the compilation whole: each method's calls and materialisations that run on every call of it, and the
    // methods marked as run every frame, then at the end the materialisations reachable from a mark through those calls.
    private static void RegisterEveryFrame(CompilationStartAnalysisContext start) {
        var roots = new ConcurrentBag<IMethodSymbol>();
        var calls = new ConcurrentBag<(IMethodSymbol Caller, IMethodSymbol Callee)>();
        var sites = new ConcurrentBag<(IMethodSymbol Method, Location Location, string Name)>();

        start.RegisterSymbolAction(action: symbol => {
            if ((symbol.Symbol is IMethodSymbol method) && Carries(symbol: method, attribute: HotPathMark)) {
                roots.Add(item: method.OriginalDefinition);
            }
        }, symbolKinds: SymbolKind.Method);
        start.RegisterOperationAction(action: operation => {
            var invocation = ((IInvocationOperation)operation.Operation);

            if (
                (operation.ContainingSymbol is not IMethodSymbol { IsAsync: false } caller) ||
                !RunsEveryCall(operation: invocation)
            ) {
                return;
            }

            var method = invocation.TargetMethod;

            calls.Add(item: (caller.OriginalDefinition, method.OriginalDefinition));
            if (Materialises(method: method)) {
                sites.Add(item: (caller.OriginalDefinition, invocation.Syntax.GetLocation(), method.Name));
            }
        }, operationKinds: OperationKind.Invocation);
        start.RegisterCompilationEndAction(action: end => {
            if (roots.IsEmpty || sites.IsEmpty) {
                return;
            }

            // Breadth first from every mark, naming for each method the mark it was first reached from.
            var edges = new Dictionary<IMethodSymbol, List<IMethodSymbol>>(comparer: SymbolEqualityComparer.Default);
            var reached = new Dictionary<IMethodSymbol, IMethodSymbol>(comparer: SymbolEqualityComparer.Default);
            var pending = new Queue<IMethodSymbol>();

            foreach (var (caller, callee) in calls) {
                if (!edges.TryGetValue(key: caller, value: out var callees)) {
                    edges[caller] = (callees = []);
                }
                callees.Add(item: callee);
            }
            foreach (var root in roots.OrderBy(keySelector: static root => root.ToDisplayString(), comparer: StringComparer.Ordinal)) {
                if (!reached.ContainsKey(key: root)) {
                    reached.Add(key: root, value: root);
                    pending.Enqueue(item: root);
                }
            }
            while (pending.Count > 0) {
                var method = pending.Dequeue();

                if (!edges.TryGetValue(key: method, value: out var callees)) {
                    continue;
                }
                foreach (var callee in callees) {
                    if (!reached.ContainsKey(key: callee)) {
                        reached.Add(key: callee, value: reached[method]);
                        pending.Enqueue(item: callee);
                    }
                }
            }
            foreach (var (method, location, name) in sites) {
                if (reached.TryGetValue(key: method, value: out var root)) {
                    end.ReportDiagnostic(diagnostic: Diagnostic.Create(descriptor: Hot003MaterialisedEveryFrame, location: location, messageArgs: [name, method.ToDisplayString(format: SymbolDisplayFormat.CSharpShortErrorMessageFormat), root.ToDisplayString(format: SymbolDisplayFormat.CSharpShortErrorMessageFormat)]));
                }
            }
        });
    }
    // Whether a call is a LINQ operator that builds a buffer, a set or an iterator state each time it is enumerated or
    // taken: the materialisations and the orders and sets that hold their input.
    private static bool Materialises(IMethodSymbol method) =>
        (method.Name is "ToArray" or "ToList" or "ToHashSet" or "ToDictionary" or "ToLookup" or "Distinct" or "OrderBy" or "OrderByDescending") &&
        Is(type: method.ContainingType, @namespace: "System.Linq", name: "Enumerable");

    private static void AnalyzeInvocation(OperationAnalysisContext context) {
        var invocation = ((IInvocationOperation)context.Operation);
        var method = invocation.TargetMethod;

        if ((method.Name == "Sort") && IsSortHost(type: method.ContainingType)) {
            foreach (var argument in invocation.Arguments) {
                if ((Lambda(value: argument.Value) is { } lambda) && (Captured(lambda: lambda) is { } captured)) {
                    context.ReportDiagnostic(diagnostic: Diagnostic.Create(descriptor: Hot001CapturingSortComparison, location: lambda.Syntax.GetLocation(), messageArgs: [method.ToDisplayString(format: SymbolDisplayFormat.CSharpShortErrorMessageFormat), captured]));
                }
            }
            return;
        }
        if (
            !InAsyncMethod(context: context) &&
            (method.Name == "ToString") &&
            (method.ReturnType.SpecialType == SpecialType.System_String) &&
            !method.IsStatic &&
            AlwaysFormatsNew(type: invocation.Instance?.Type) &&
            (TransientUse(operation: invocation) is { } use) &&
            InLoopBody(operation: invocation)
        ) {
            context.ReportDiagnostic(diagnostic: Diagnostic.Create(descriptor: Hot002StringInLoop, location: invocation.Syntax.GetLocation(), messageArgs: ["ToString", use]));
        }
    }
    private static void AnalyzeInterpolation(OperationAnalysisContext context) {
        var interpolation = ((IInterpolatedStringOperation)context.Operation);

        if (
            InAsyncMethod(context: context) ||
            interpolation.ConstantValue.HasValue ||
            (interpolation.Type?.SpecialType != SpecialType.System_String) ||
            HandledInterpolation(operation: interpolation) ||
            !AlwaysBuildsNew(interpolation: interpolation) ||
            (TransientUse(operation: interpolation) is not { } use) ||
            !InLoopBody(operation: interpolation)
        ) {
            return;
        }
        context.ReportDiagnostic(diagnostic: Diagnostic.Create(descriptor: Hot002StringInLoop, location: interpolation.Syntax.GetLocation(), messageArgs: ["An interpolated string", use]));
    }
    // Whether the code runs in an async method, whose loops wait on I/O and so are never a frame's or a tick's.
    private static bool InAsyncMethod(OperationAnalysisContext context) => (context.ContainingSymbol is IMethodSymbol { IsAsync: true });
    // Whether a type's ToString returns a new string for every value: the runtime caches no spelling of a floating-point
    // number, a decimal or a Guid. An integer below a few hundred, a bool, an enum's named value and any type returning a
    // field all come back cached, so they never report.
    private static bool AlwaysFormatsNew(ITypeSymbol? type) =>
        (type?.SpecialType is SpecialType.System_Double or SpecialType.System_Single or SpecialType.System_Decimal) ||
        Is(type: type, @namespace: "System", name: "Guid");
    // Whether an interpolation formats through the compiler's handler, which a hole of any type but string selects, into
    // text that cannot be empty: such a string is a new allocation whatever its values. One whose holes are all strings
    // is concatenated instead, and concatenation returns an operand unchanged when the others are empty.
    private static bool AlwaysBuildsNew(IInterpolatedStringOperation interpolation) {
        var formatted = false;
        var nonEmpty = false;

        foreach (var part in interpolation.Parts) {
            switch (part) {
                case IInterpolatedStringTextOperation { Text.ConstantValue.Value: string { Length: > 0 } }:
                    nonEmpty = true;
                    break;
                case IInterpolationOperation hole when (hole.Expression.Type?.SpecialType != SpecialType.System_String):
                    formatted = true;
                    // A number, a char or a Guid always spells at least one character, unless a custom format ("#")
                    // spells it as nothing.
                    nonEmpty |= ((hole.FormatString is null) &&
                        ((hole.Expression.Type?.SpecialType is (>= SpecialType.System_Char and <= SpecialType.System_Double)) || Is(type: hole.Expression.Type, @namespace: "System", name: "Guid")));
                    break;
            }
        }
        return (formatted && nonEmpty);
    }
    // What the string is made for when nothing keeps it: a lookup key (a dictionary's TryGetValue, ContainsKey or
    // indexer read, a set's Contains) or one side of a comparison (==, !=, Equals); null for any other use.
    private static string? TransientUse(IOperation operation) {
        var value = operation;

        while (value.Parent is IConversionOperation conversion) {
            value = conversion;
        }
        switch (value.Parent) {
            case IBinaryOperation { OperatorKind: (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals) } comparison when
                (comparison.LeftOperand.Type?.SpecialType == SpecialType.System_String) && (comparison.RightOperand.Type?.SpecialType == SpecialType.System_String):
                return "a comparison";
            case IInvocationOperation { TargetMethod.Name: "Equals" } equals when ReferenceEquals(objA: equals.Instance, objB: value) && (equals.TargetMethod.ContainingType?.SpecialType == SpecialType.System_String):
                return "a comparison";
            case IArgumentOperation { Parent: IInvocationOperation call }:
                var method = call.TargetMethod;

                if ((method.Name == "Equals") && (method.ContainingType?.SpecialType == SpecialType.System_String)) {
                    return "a comparison";
                }
                if (((method.Name is "TryGetValue" or "ContainsKey") && IsKeyedLookup(type: method.ContainingType)) ||
                    ((method.Name == "Contains") && IsSet(type: method.ContainingType))) {
                    return "a lookup";
                }
                return null;
            case IArgumentOperation { Parent: IPropertyReferenceOperation { Property.IsIndexer: true } indexer } when
                IsKeyedLookup(type: indexer.Property.ContainingType) && !IsWritten(operation: indexer):
                return "a lookup";
            default:
                return null;
        }
    }
    private static bool IsKeyedLookup(INamedTypeSymbol? type) => (type?.OriginalDefinition.Name is "Dictionary" or "IDictionary" or "IReadOnlyDictionary" or
        "ConcurrentDictionary" or "FrozenDictionary" or "ImmutableDictionary" or "SortedDictionary") &&
        (type.ContainingNamespace?.ToDisplayString().StartsWith(value: "System.Collections", comparisonType: StringComparison.Ordinal) == true);
    private static bool IsSet(INamedTypeSymbol? type) => (type?.OriginalDefinition.Name is "HashSet" or "ISet" or "IReadOnlySet" or "FrozenSet" or
        "ImmutableHashSet" or "SortedSet") &&
        (type.ContainingNamespace?.ToDisplayString().StartsWith(value: "System.Collections", comparisonType: StringComparison.Ordinal) == true);
    private static bool IsWritten(IOperation operation) => operation.Parent switch {
        IAssignmentOperation assignment => ReferenceEquals(objA: assignment.Target, objB: operation),
        IIncrementOrDecrementOperation => true,
        _ => false,
    };

    private static bool IsSortHost(INamedTypeSymbol? type) => (
        Is(type: type, @namespace: "System.Collections.Generic", name: "List") ||
        Is(type: type, @namespace: "System", name: "Array") ||
        Is(type: type, @namespace: "System", name: "MemoryExtensions")
    );
    // The lambda an argument passes, through the delegate creation and any conversion the compiler wraps it in.
    private static IAnonymousFunctionOperation? Lambda(IOperation value) {
        while (true) {
            switch (value) {
                case IAnonymousFunctionOperation lambda:
                    return lambda;
                case IDelegateCreationOperation creation:
                    value = creation.Target;
                    break;
                case IConversionOperation conversion:
                    value = conversion.Operand;
                    break;
                default:
                    return null;
            }
        }
    }
    // The first local, parameter or this the lambda reads from outside itself; null when it captures nothing.
    private static string? Captured(IAnonymousFunctionOperation lambda) {
        foreach (var operation in lambda.Body.Descendants()) {
            switch (operation) {
                case ILocalReferenceOperation local when !Encloses(owner: lambda.Symbol, symbol: local.Local.ContainingSymbol):
                    return local.Local.Name;
                case IParameterReferenceOperation parameter when !Encloses(owner: lambda.Symbol, symbol: parameter.Parameter.ContainingSymbol):
                    return parameter.Parameter.Name;
                case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }:
                    return "this";
            }
        }
        return null;
    }
    private static bool Encloses(ISymbol owner, ISymbol? symbol) {
        for (var at = symbol; (at is not null); at = at.ContainingSymbol) {
            if (SymbolEqualityComparer.Default.Equals(x: at, y: owner)) {
                return true;
            }
            if (at is INamedTypeSymbol) {
                return false;
            }
        }
        return false;
    }
    private static bool HandledInterpolation(IOperation operation) {
        for (var at = operation.Parent; (at is not null); at = at.Parent) {
            switch (at) {
                case IInterpolatedStringHandlerCreationOperation:
                    return true;
                case IBinaryOperation { OperatorKind: BinaryOperatorKind.Add }:
                    continue;
                default:
                    return false;
            }
        }
        return false;
    }
    // Whether the operation runs on every pass of the nearest loop around it that reaches it: inside that loop's body,
    // with no lambda, local function, throw, catch or branch between them. A branch (an if or ?: arm, a switch case or
    // arm, the right side of && or || or ??, a ?. access) runs on some passes only, which is how a loop reports a
    // fault without making garbage while it does not.
    private static bool InLoopBody(IOperation operation) => RunsEveryTime(operation: operation, loopBody: true);
    // Whether the operation runs on every call of its method, with no lambda, local function, throw, catch or branch
    // between it and the method's body.
    private static bool RunsEveryCall(IOperation operation) => RunsEveryTime(operation: operation, loopBody: false);
    // The walk both questions share, up from the operation: false at the first thing that makes it run on some passes or
    // calls only, and at a loop either true when the operation is in its body (loopBody) or on up the loop's ancestors.
    private static bool RunsEveryTime(IOperation operation, bool loopBody) {
        var span = operation.Syntax.Span;
        var child = operation;

        for (var at = operation.Parent; (at is not null); (child, at) = (at, at.Parent)) {
            switch (at) {
                case IAnonymousFunctionOperation:
                case ILocalFunctionOperation:
                case IThrowOperation:
                case ICatchClauseOperation:
                case ISwitchCaseOperation:
                case ISwitchExpressionArmOperation:
                    return false;
                case IConditionalOperation conditional when !ReferenceEquals(objA: child, objB: conditional.Condition):
                    return false;
                case IBinaryOperation { OperatorKind: (BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr) } logical when ReferenceEquals(objA: child, objB: logical.RightOperand):
                    return false;
                case ICoalesceOperation coalesce when ReferenceEquals(objA: child, objB: coalesce.WhenNull):
                    return false;
                case IConditionalAccessOperation access when ReferenceEquals(objA: child, objB: access.WhenNotNull):
                    return false;
                case ILoopOperation loop when loopBody:
                    return loop.Body.Syntax.Span.Contains(span: span);
            }
        }
        return !loopBody;
    }
}
