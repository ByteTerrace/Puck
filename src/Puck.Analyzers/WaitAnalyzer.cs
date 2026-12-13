using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Puck.Analyzers.NamedTypes;

namespace Puck.Analyzers;

/// <summary>
/// WAIT001: a thread blocks outside the engine's one wait door, <c>Puck.Abstractions.Waiting.HostWaits</c>. A project
/// is held to the rule when it sets the MSBuild property <c>PuckWaitRule</c> to <c>true</c>; a test assembly (one that
/// references xUnit v3) never is.
/// <para>
/// The rule reports any reference to a blocking member, read from the compiler's symbols: a call, a method group or
/// delegate conversion (<c>Action&lt;TimeSpan&gt; sleep = Thread.Sleep</c>), or a property read. The members are every
/// managed wait family (<c>Task.Wait</c>, <c>WaitAll</c>, <c>WaitAny</c>, a task's <c>Result</c> and its awaiters'
/// <c>GetResult</c>, <c>WaitHandle.WaitOne</c>, <c>WaitAll</c>, <c>WaitAny</c> and <c>SignalAndWait</c>,
/// <c>ManualResetEventSlim.Wait</c>, <c>SemaphoreSlim.Wait</c>, <c>CountdownEvent.Wait</c>,
/// <c>Barrier.SignalAndWait</c>, <c>Monitor.Wait</c>, <c>Thread.Join</c>, <c>Thread.Sleep</c>, <c>Thread.SpinWait</c>,
/// <c>SpinWait.SpinUntil</c> and <c>SpinOnce</c>, <c>BlockingCollection&lt;T&gt;.Take</c> and its timed
/// <c>TryTake</c>) and the engine members beneath the door that block (<c>ConfinedDirectory.AcquireLock</c>,
/// <c>FileLock.Acquire</c> and <c>FileLockWait.Acquire</c>).
/// </para>
/// <para>
/// The native wait entry points are held too: Win32's <c>WaitForSingleObject</c>, <c>WaitForSingleObjectEx</c>,
/// <c>WaitForMultipleObjects</c> and <c>WaitForMultipleObjectsEx</c> (a P/Invoke declaration or CsWin32's
/// <c>Windows.Win32</c> members), and Vulkan's <c>vkWaitForFences</c>, <c>vkWaitForPresentKHR</c>,
/// <c>vkQueueWaitIdle</c>, <c>vkDeviceWaitIdle</c> and <c>vkWaitSemaphores</c> (with its <c>KHR</c> alias), whether a
/// P/Invoke declaration or a call through a function pointer read from a field of that name, with or without the
/// <c>vk</c> prefix. A member marked <c>[WaitBinding]</c> (<c>build/WaitBindingAttribute.cs</c>) binds one for managed
/// callers: calls inside it pass, and a call to it is held as the entry point is. A call to the slice contract's
/// <c>IWaitSlices.WaitSlice</c> is held the same way. These pass inside the door, inside a type implementing
/// <c>IWaitSlices</c> (whose slices the door drives, handing each no more than its deadline leaves), and inside a
/// binding.
/// </para>
/// <para>
/// Two shapes pass. A call whose timeout argument (a parameter named for a timeout, its milliseconds or its slice; a
/// Vulkan entry point's last argument) is the constant zero polls and does not block. A task's
/// <c>Result</c> or <c>GetResult</c> passes where the task is proven complete on the path: inside the true branch of an
/// <c>if</c> or conditional, or to the right of <c>&amp;&amp;</c>, whose condition tests the same expression's
/// <c>IsCompleted</c>, <c>IsCompletedSuccessfully</c>, <c>IsFaulted</c> or <c>IsCanceled</c> (directly or through
/// <c>&amp;&amp;</c>, never negated), or matches it with a property pattern such as <c>{ IsCompleted: true }</c>. The
/// proof compares expressions by their text, so a proof made in another method or after an early return is not seen.
/// </para>
/// The rule cannot see a wait reached through reflection, through a delegate bound in an assembly the rule does not
/// hold, or inside native code.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WaitAnalyzer : DiagnosticAnalyzer {
    /// <summary>The MSBuild property, surfaced to the analyzer as a compiler-visible property, that holds a project to
    /// the rule.</summary>
    public const string RuleProperty = "build_property.PuckWaitRule";

    private const string Category = "Puck.Waits";
    private const string DoorNamespace = "Puck.Abstractions.Waiting";
    private const string DoorType = "HostWaits";
    // The door's slice contract: a native wait the door drives a bounded slice at a time.
    private const string SlicesType = "IWaitSlices";
    private const string SliceMember = "WaitSlice";
    // The mark linked into every project as source (build/WaitBindingAttribute.cs), matched by name.
    private const string WaitBindingMark = "Puck.WaitBindingAttribute";

    // Win32's blocking waits on kernel objects, each with its timeout in milliseconds.
    private static readonly ImmutableHashSet<string> Win32Waits = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "WaitForSingleObject",
        "WaitForSingleObjectEx",
        "WaitForMultipleObjects",
        "WaitForMultipleObjectsEx"
    );
    // Vulkan's blocking waits, named without the vk prefix and compared ignoring case (a command table spells
    // WaitForPresentKhr), each with whether its last argument is a timeout.
    private static readonly ImmutableDictionary<string, bool> VulkanWaits = ImmutableDictionary.CreateRange(
        keyComparer: StringComparer.OrdinalIgnoreCase,
        items: [
            new KeyValuePair<string, bool>(key: "WaitForFences", value: true),
            new KeyValuePair<string, bool>(key: "WaitForPresentKHR", value: true),
            new KeyValuePair<string, bool>(key: "QueueWaitIdle", value: false),
            new KeyValuePair<string, bool>(key: "DeviceWaitIdle", value: false),
            new KeyValuePair<string, bool>(key: "WaitSemaphores", value: true),
            new KeyValuePair<string, bool>(key: "WaitSemaphoresKHR", value: true),
        ]
    );
    // The parameter names a timeout argument goes by, matched ignoring case: a poll passes its constant zero.
    private static readonly ImmutableArray<string> TimeoutParameterNames = ImmutableArray.Create("timeout", "milliseconds", "slice");

    private static readonly ImmutableHashSet<string> CompletionTests = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "IsCompleted",
        "IsCompletedSuccessfully",
        "IsFaulted",
        "IsCanceled"
    );

    /// <summary>WAIT001: a thread blocks outside the wait door.</summary>
    public static readonly DiagnosticDescriptor Wait001BlocksOutsideTheDoor = new(
        id: "WAIT001",
        title: "A thread blocks outside HostWaits",
        messageFormat: "'{0}' blocks the thread outside HostWaits; wait through the door with a deadline and a reason (or as a queue's consumer), or prove the task complete on this path",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Every wait on another subsystem's progress takes a deadline and a named reason through Puck.Abstractions.Waiting.HostWaits, so the host loop's control plane is read at least once a wait budget and an expiry is a value the waiter handles."
    );

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(item: Wait001BlocksOutsideTheDoor);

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
            start.RegisterOperationAction(action: AnalyzeFunctionPointerInvocation, operationKinds: OperationKind.FunctionPointerInvocation);
            start.RegisterOperationAction(action: AnalyzeMethodReference, operationKinds: OperationKind.MethodReference);
            start.RegisterOperationAction(action: AnalyzePropertyReference, operationKinds: OperationKind.PropertyReference);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context) {
        var invocation = ((IInvocationOperation)context.Operation);
        var method = invocation.TargetMethod;

        if (!IsBlocking(method: method) || Exempt(symbol: context.ContainingSymbol) || PollsWithZeroTimeout(invocation: invocation)) {
            return;
        }
        if (IsAwaiterGetResult(method: method) && (invocation.Instance is IInvocationOperation { TargetMethod.Name: "GetAwaiter" } awaiter) && ProvenComplete(node: invocation.Syntax, receiver: awaiter.Instance)) {
            return;
        }

        Report(context: context, location: invocation.Syntax.GetLocation(), symbol: method);
    }
    // A call through a function pointer read from a Vulkan command table's wait (or a local initialised from one).
    private static void AnalyzeFunctionPointerInvocation(OperationAnalysisContext context) {
        var invocation = ((IFunctionPointerInvocationOperation)context.Operation);

        if ((VulkanWaitOf(target: invocation.Target) is not { } name) || Exempt(symbol: context.ContainingSymbol)) {
            return;
        }
        if (VulkanWaits[name] && (invocation.Arguments.Length > 0) && IsConstantZero(value: invocation.Arguments[invocation.Arguments.Length - 1].Value)) {
            return;
        }

        context.ReportDiagnostic(diagnostic: Diagnostic.Create(
            descriptor: Wait001BlocksOutsideTheDoor,
            location: invocation.Syntax.GetLocation(),
            messageArgs: $"vk{name}"
        ));
    }
    private static void AnalyzeMethodReference(OperationAnalysisContext context) {
        var reference = ((IMethodReferenceOperation)context.Operation);

        if (IsBlocking(method: reference.Method) && !Exempt(symbol: context.ContainingSymbol)) {
            Report(context: context, location: reference.Syntax.GetLocation(), symbol: reference.Method);
        }
    }
    private static void AnalyzePropertyReference(OperationAnalysisContext context) {
        var reference = ((IPropertyReferenceOperation)context.Operation);
        var property = reference.Property;

        if (
            (property.Name != "Result") ||
            !(Is(type: property.ContainingType, @namespace: "System.Threading.Tasks", name: "Task") || Is(type: property.ContainingType, @namespace: "System.Threading.Tasks", name: "ValueTask")) ||
            Exempt(symbol: context.ContainingSymbol) ||
            ProvenComplete(node: reference.Syntax, receiver: reference.Instance)
        ) {
            return;
        }

        Report(context: context, location: reference.Syntax.GetLocation(), symbol: property);
    }
    private static void Report(OperationAnalysisContext context, Location location, ISymbol symbol) =>
        context.ReportDiagnostic(diagnostic: Diagnostic.Create(
            descriptor: Wait001BlocksOutsideTheDoor,
            location: location,
            messageArgs: $"{symbol.ContainingType?.Name}.{symbol.Name}"
        ));
    private static bool IsBlocking(IMethodSymbol method) {
        for (var current = method.OriginalDefinition; (current is not null); current = current.OverriddenMethod?.OriginalDefinition) {
            if (IsBlockingDefinition(method: current)) {
                return true;
            }
        }

        return false;
    }
    private static bool IsBlockingDefinition(IMethodSymbol method) {
        var type = method.ContainingType;
        var name = method.Name;

        if (
            IsAwaiterGetResult(method: method) ||
            IsNativeEntryPoint(method: method) ||
            Carries(attribute: WaitBindingMark, symbol: method) ||
            BindsAnInterfaceWait(method: method)
        ) {
            return true;
        }

        return name switch {
            "Wait" => (
                Is(name: "Task", @namespace: "System.Threading.Tasks", type: type) ||
                Is(name: "ManualResetEventSlim", @namespace: "System.Threading", type: type) ||
                Is(name: "SemaphoreSlim", @namespace: "System.Threading", type: type) ||
                Is(name: "CountdownEvent", @namespace: "System.Threading", type: type) ||
                Is(name: "Monitor", @namespace: "System.Threading", type: type)
            ),
            "WaitAll" or "WaitAny" => (
                Is(name: "Task", @namespace: "System.Threading.Tasks", type: type) ||
                Is(name: "WaitHandle", @namespace: "System.Threading", type: type)
            ),
            "WaitOne" => Is(name: "WaitHandle", @namespace: "System.Threading", type: type),
            "SignalAndWait" => (
                Is(name: "WaitHandle", @namespace: "System.Threading", type: type) ||
                Is(name: "Barrier", @namespace: "System.Threading", type: type)
            ),
            "Join" or "Sleep" => Is(name: "Thread", @namespace: "System.Threading", type: type),
            "SpinWait" => Is(name: "Thread", @namespace: "System.Threading", type: type),
            "SpinUntil" or "SpinOnce" => Is(name: "SpinWait", @namespace: "System.Threading", type: type),
            "Take" => Is(name: "BlockingCollection", @namespace: "System.Collections.Concurrent", type: type),
            "TryTake" => (Is(name: "BlockingCollection", @namespace: "System.Collections.Concurrent", type: type) && (method.Parameters.Length > 1)),
            "AcquireLock" => Is(name: "ConfinedDirectory", @namespace: "Puck.Confinement", type: type),
            "Acquire" => (Is(name: "FileLockWait", @namespace: "Puck.Confinement", type: type) || Is(name: "FileLock", @namespace: "Puck.Abstractions", type: type)),
            SliceMember => ImplementsSlices(type: type),
            _ => false,
        };
    }
    // A P/Invoke declaration of a native wait, or CsWin32's member over one (its friendly overloads are not extern).
    private static bool IsNativeEntryPoint(IMethodSymbol method) {
        var declared = (method.IsExtern || (method.GetDllImportData() is not null) || Carries(attribute: "System.Runtime.InteropServices.LibraryImportAttribute", symbol: method));
        var name = method.Name;

        if (Win32Waits.Contains(item: name)) {
            return (declared || (method.ContainingNamespace?.ToDisplayString() is { } space && space.StartsWith(value: "Windows.Win32", comparisonType: StringComparison.Ordinal)));
        }

        return (declared && name.StartsWith(value: "vk", comparisonType: StringComparison.Ordinal) && VulkanWaits.ContainsKey(key: name.Substring(startIndex: 2)));
    }
    // Whether the method implements an interface member marked [WaitBinding]: a call to an implementation is held as a
    // call through the interface is.
    private static bool BindsAnInterfaceWait(IMethodSymbol method) {
        if (method.ContainingType is not { } type) {
            return false;
        }

        foreach (var implemented in method.ExplicitInterfaceImplementations) {
            if (Carries(attribute: WaitBindingMark, symbol: implemented)) {
                return true;
            }
        }
        foreach (var contract in type.AllInterfaces) {
            foreach (var member in contract.GetMembers(name: method.Name)) {
                if (
                    (member is IMethodSymbol candidate) &&
                    Carries(attribute: WaitBindingMark, symbol: candidate) &&
                    SymbolEqualityComparer.Default.Equals(x: type.FindImplementationForInterfaceMember(interfaceMember: candidate)?.OriginalDefinition, y: method.OriginalDefinition)
                ) {
                    return true;
                }
            }
        }

        return false;
    }
    private static bool ImplementsSlices(INamedTypeSymbol? type) {
        if (type is null) {
            return false;
        }
        if (Is(name: SlicesType, @namespace: DoorNamespace, type: type)) {
            return true;
        }
        foreach (var contract in type.AllInterfaces) {
            if (Is(name: SlicesType, @namespace: DoorNamespace, type: contract)) {
                return true;
            }
        }

        return false;
    }
    // The Vulkan wait a function pointer is read from: a field or property of a command table, or a local initialised
    // from one, named for the entry point with or without its vk prefix. Answers the name without the prefix.
    private static string? VulkanWaitOf(IOperation target) {
        while (target is IConversionOperation conversion) {
            target = conversion.Operand;
        }

        var name = target switch {
            IFieldReferenceOperation field => field.Field.Name,
            IPropertyReferenceOperation property => property.Property.Name,
            ILocalReferenceOperation local => InitialisedFrom(local: local),
            _ => ((string?)null),
        };

        if (name is null) {
            return null;
        }
        if (name.StartsWith(value: "vk", comparisonType: StringComparison.OrdinalIgnoreCase) && VulkanWaits.ContainsKey(key: name.Substring(startIndex: 2))) {
            return name.Substring(startIndex: 2);
        }

        return (VulkanWaits.ContainsKey(key: name) ? name : null);
    }
    // The field or property a local's declaration reads it from, as in `var wait = device.WaitForFences;`.
    private static string? InitialisedFrom(ILocalReferenceOperation local) {
        foreach (var reference in local.Local.DeclaringSyntaxReferences) {
            if (
                (reference.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value }) &&
                (local.SemanticModel?.GetOperation(node: value) is { } initial)
            ) {
                var operation = initial;

                while (operation is IConversionOperation conversion) {
                    operation = conversion.Operand;
                }

                return operation switch {
                    IFieldReferenceOperation field => field.Field.Name,
                    IPropertyReferenceOperation property => property.Property.Name,
                    _ => null,
                };
            }
        }

        return null;
    }
    private static bool IsAwaiterGetResult(IMethodSymbol method) =>
        ((method.Name == "GetResult") &&
        (method.ContainingType is { } awaiter) &&
        awaiter.Name.EndsWith(comparisonType: StringComparison.Ordinal, value: "Awaiter") &&
        (Outermost(type: awaiter).ContainingNamespace?.ToDisplayString() == "System.Runtime.CompilerServices"));
    private static INamedTypeSymbol Outermost(INamedTypeSymbol type) {
        while (type.ContainingType is { } outer) {
            type = outer;
        }

        return type;
    }
    // Inside the door, inside a type the door drives as slices, or inside a binding of a native wait (its own member, one
    // it overrides, or an interface member it implements carrying the mark), at any depth of lambda or local function.
    private static bool Exempt(ISymbol? symbol) {
        if (IsWithin(symbol: symbol, @namespace: DoorNamespace, name: DoorType)) {
            return true;
        }
        for (var type = ((symbol as INamedTypeSymbol) ?? symbol?.ContainingType); (type is not null); type = type.ContainingType) {
            if (ImplementsSlices(type: type)) {
                return true;
            }
        }
        for (var current = symbol; (current is IMethodSymbol method); current = current.ContainingSymbol) {
            for (var overridden = method.OriginalDefinition; (overridden is not null); overridden = overridden.OverriddenMethod?.OriginalDefinition) {
                if (Carries(attribute: WaitBindingMark, symbol: overridden) || BindsAnInterfaceWait(method: overridden)) {
                    return true;
                }
            }
        }

        return false;
    }
    private static bool PollsWithZeroTimeout(IInvocationOperation invocation) {
        foreach (var argument in invocation.Arguments) {
            if ((argument.Parameter is not { } parameter) || !NamesATimeout(name: parameter.Name)) {
                continue;
            }
            if (IsConstantZero(value: argument.Value)) {
                return true;
            }
        }

        return false;
    }
    private static bool NamesATimeout(string name) {
        foreach (var timeout in TimeoutParameterNames) {
            if (name.IndexOf(value: timeout, comparisonType: StringComparison.OrdinalIgnoreCase) >= 0) {
                return true;
            }
        }

        return false;
    }
    // A constant zero of any integral type (a literal, or a const such as a poll's timeout), or TimeSpan.Zero.
    private static bool IsConstantZero(IOperation value) {
        while (value is IConversionOperation conversion) {
            if (conversion.ConstantValue is { HasValue: true } converted) {
                return IsZero(constant: converted.Value);
            }
            value = conversion.Operand;
        }
        if (value.ConstantValue is { HasValue: true } constant) {
            return IsZero(constant: constant.Value);
        }

        return ((value is IFieldReferenceOperation { Field.Name: "Zero" } field) && Is(type: field.Field.ContainingType, @namespace: "System", name: "TimeSpan"));
    }
    private static bool IsZero(object? constant) => constant switch {
        int value => (value == 0),
        uint value => (value == 0U),
        long value => (value == 0L),
        ulong value => (value == 0UL),
        short value => (value == 0),
        ushort value => (value == 0),
        _ => false,
    };
    // Whether `node` reads `receiver` only where a condition on its way up has proven `receiver` complete.
    private static bool ProvenComplete(SyntaxNode node, IOperation? receiver) {
        if (receiver is null) {
            return false;
        }

        var key = Key(node: receiver.Syntax);

        if (key.Length == 0) {
            return false;
        }

        var child = node;

        for (var parent = node.Parent; (parent is not null); child = parent, parent = parent.Parent) {
            var condition = parent switch {
                IfStatementSyntax ifStatement when (ifStatement.Statement == child) => ifStatement.Condition,
                ConditionalExpressionSyntax conditional when (conditional.WhenTrue == child) => conditional.Condition,
                BinaryExpressionSyntax binary when (binary.IsKind(kind: SyntaxKind.LogicalAndExpression) && (binary.Right == child)) => binary.Left,
                _ => ((ExpressionSyntax?)null),
            };

            if ((condition is not null) && Proves(condition: condition, key: key)) {
                return true;
            }
            if (parent is MemberDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax) {
                return false;
            }
        }

        return false;
    }
    private static bool Proves(ExpressionSyntax condition, string key) {
        foreach (var descendant in condition.DescendantNodesAndSelf()) {
            switch (descendant) {
                case MemberAccessExpressionSyntax access when CompletionTests.Contains(item: access.Name.Identifier.ValueText):
                    if ((Key(node: access.Expression) == key) && ReachesConditionThroughAnd(condition: condition, node: access)) {
                        return true;
                    }
                    break;
                case RecursivePatternSyntax pattern when ((pattern.Designation is SingleVariableDesignationSyntax designation) && (designation.Identifier.ValueText == key)):
                    if (pattern.PropertyPatternClause is { } clause) {
                        foreach (var subpattern in clause.Subpatterns) {
                            if (
                                (subpattern.NameColon?.Name.Identifier.ValueText is { } name) &&
                                CompletionTests.Contains(item: name) &&
                                (subpattern.Pattern is ConstantPatternSyntax { Expression: LiteralExpressionSyntax literal }) &&
                                literal.IsKind(kind: SyntaxKind.TrueLiteralExpression) &&
                                ReachesConditionThroughAnd(condition: condition, node: pattern)
                            ) {
                                return true;
                            }
                        }
                    }
                    break;
            }
        }

        return false;
    }
    // Whether a test sits under nothing but parentheses, `&&`, `is` and the pattern's own syntax on its way to the
    // condition: a test under `!` or `||` proves nothing about the true branch.
    private static bool ReachesConditionThroughAnd(SyntaxNode node, ExpressionSyntax condition) {
        for (var current = node; (current != condition); current = current.Parent!) {
            var parent = current.Parent;

            if (parent is null) {
                return false;
            }
            if (
                !(parent is ParenthesizedExpressionSyntax or IsPatternExpressionSyntax) &&
                !((parent is BinaryExpressionSyntax binary) && binary.IsKind(kind: SyntaxKind.LogicalAndExpression))
            ) {
                return false;
            }
        }

        return true;
    }
    private static string Key(SyntaxNode node) {
        var text = node.WithoutTrivia().ToString();
        var builder = new System.Text.StringBuilder(capacity: text.Length);

        foreach (var character in text) {
            if (!char.IsWhiteSpace(c: character)) {
                _ = builder.Append(value: character);
            }
        }

        return builder.ToString();
    }
}
