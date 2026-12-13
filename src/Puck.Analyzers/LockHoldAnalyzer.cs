using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Puck.Analyzers;

/// <summary>
/// LOCK001 and LOCK002: what a held lock may do. A project is held to the rules when it sets the MSBuild property
/// <c>PuckLockRule</c> to <c>true</c>; a test assembly (one that references xUnit v3) never is.
/// <para>
/// LOCK001: a <c>lock</c> statement's body blocks its thread, so every thread that takes the lock waits out the wait
/// too. A body blocks where it makes a call WAIT001 reads as a wait (<see cref="WaitAnalyzer"/>: a managed wait, a native
/// entry point or its binding, a task's unproven <c>Result</c>) or a call to the wait door
/// (<c>Puck.Abstractions.Waiting.HostWaits</c>), and where it calls a method of the same compilation that blocks, at any
/// depth of calls. The waits that give their lock back while they wait (<c>Monitor.Wait</c>,
/// <c>HostWaits.OnCondition</c>, <c>IdleOnCondition</c> and <c>OnDelegatedWork</c>) pass, and so does a lock whose field
/// or property is marked <c>[HeldAcrossWaits(reason)]</c>: one that serialises a span of work that waits (a world's tick
/// under its authority gate), where no thread the span waits on takes it. A lock held inside such a one is still judged.
/// </para>
/// <para>
/// LOCK002: two locks are taken in both orders, so two threads, each holding one, can wait on each other for ever. A lock
/// is named by the field or property its statement locks; a lock taken inside another's body, directly or through calls
/// at any depth, orders the two, and a cycle among those orders is reported at each acquisition that closes it. A lock
/// held across waits by design is ordered like any other.
/// </para>
/// <para>
/// The rules read the compilation's own methods: a call into another assembly blocks only where it is a wait by name, a
/// virtual or interface call is read as its declared target, and the body of a lambda is read as running elsewhere, since
/// nothing tells where it runs. A lock taken through <c>Lock.EnterScope</c> in a <c>using</c> is not seen; a
/// <c>lock</c> statement over a <c>Lock</c> is.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LockHoldAnalyzer : DiagnosticAnalyzer {
    /// <summary>The MSBuild property, surfaced to the analyzer as a compiler-visible property, that holds a project to
    /// the rules.</summary>
    public const string RuleProperty = "build_property.PuckLockRule";

    private const string Category = "Puck.Locks";
    // The waits that give their lock back while they wait, as WaitAnalyzer.BlockingMember names them.
    private static readonly ImmutableHashSet<string> ReleasingWaits = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Monitor.Wait",
        "HostWaits.OnCondition",
        "HostWaits.IdleOnCondition",
        "HostWaits.OnDelegatedWork"
    );

    /// <summary>LOCK001: a lock is held across a blocking wait.</summary>
    public static readonly DiagnosticDescriptor Lock001HeldAcrossAWait = new(
        id: "LOCK001",
        title: "A lock is held across a blocking wait",
        messageFormat: "'{0}' is held across '{1}', which blocks{2}; leave the lock before the wait, or wait on its condition (Monitor.Wait, HostWaits.OnCondition)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Every thread that takes a lock waits out whatever its holder waits on, so a lock held across a wait spreads the wait to every taker: the frame thread behind a worker's lock waits on the worker's fence, file or join.",
        customTags: WellKnownDiagnosticTags.CompilationEnd
    );
    /// <summary>LOCK002: two locks are taken in both orders.</summary>
    public static readonly DiagnosticDescriptor Lock002TakenInBothOrders = new(
        id: "LOCK002",
        title: "Two locks are taken in both orders",
        messageFormat: "'{0}' is taken here while '{1}' is held, and '{1}' is taken while '{0}' is held{2}; take them in one order",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Two threads that take the same two locks in opposite orders can each hold one and wait on the other for ever.",
        customTags: WellKnownDiagnosticTags.CompilationEnd
    );

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Lock001HeldAcrossAWait, Lock002TakenInBothOrders);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context) {
        context.ConfigureGeneratedCodeAnalysis(analysisMode: GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(action: start => {
            if (
                !start.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(key: RuleProperty, value: out var rule) ||
                !string.Equals(a: rule?.Trim(), b: "true", comparisonType: StringComparison.OrdinalIgnoreCase) ||
                (start.Compilation.GetTypeByMetadataName(fullyQualifiedMetadataName: "Xunit.v3.IFactAttribute") is not null)
            ) {
                return;
            }

            var reader = new Reader(compilation: start.Compilation);

            start.RegisterOperationAction(action: reader.Read, operationKinds: [OperationKind.Invocation, OperationKind.FunctionPointerInvocation, OperationKind.PropertyReference, OperationKind.ObjectCreation, OperationKind.Lock]);
            start.RegisterCompilationEndAction(action: reader.Judge);
        });
    }

    // A lock as the rules name it: the field or property its statement locks, or, for any other expression, its text,
    // which orders nothing; and whether it is held across waits by design ([HeldAcrossWaits], which LOCK001 lets stand).
    private readonly record struct Held(ISymbol? Field, string Name, bool Exempt);
    private const string ExemptionAttribute = "HeldAcrossWaitsAttribute";
    // What a method does, as its operations are read: the waits it makes, the calls it makes and the locks it takes, each
    // with the locks held where it stands.
    private sealed class Summary {
        public readonly ConcurrentBag<(string Member, Location Location, ImmutableArray<Held> Held)> Waits = [];
        public readonly ConcurrentBag<(IMethodSymbol Callee, Location Location, ImmutableArray<Held> Held)> Calls = [];
        public readonly ConcurrentBag<(Held Lock, Location Location, ImmutableArray<Held> Held)> Takes = [];
    }

    private sealed class Reader(Compilation compilation) {
        private readonly ConcurrentDictionary<ISymbol, Summary> m_summaries = new(comparer: SymbolEqualityComparer.Default);

        public void Read(OperationAnalysisContext context) {
            var operation = context.Operation;

            if (Owner(operation: operation, containing: context.ContainingSymbol) is not { } owner) {
                return;
            }

            var held = HeldAt(operation: operation);
            var summary = m_summaries.GetOrAdd(key: owner, valueFactory: static _ => new Summary());

            switch (operation) {
                case ILockOperation take:
                    summary.Takes.Add(item: (Name(locked: take.LockedValue), take.LockedValue.Syntax.GetLocation(), held));
                    return;
                case IObjectCreationOperation { Constructor: { } constructor } creation:
                    Call(summary: summary, callee: constructor, location: creation.Syntax.GetLocation(), held: held);
                    return;
                case IPropertyReferenceOperation reference when (reference.Property.GetMethod is { } getter) && !IsWrite(reference: reference):
                    if (WaitAnalyzer.BlockingMember(operation: reference) is { } blocking) {
                        summary.Waits.Add(item: (blocking, reference.Syntax.GetLocation(), held));
                    } else {
                        Call(summary: summary, callee: getter, location: reference.Syntax.GetLocation(), held: held);
                    }
                    return;
            }
            if (WaitAnalyzer.BlockingMember(operation: operation) is { } member) {
                if (!ReleasingWaits.Contains(item: member)) {
                    summary.Waits.Add(item: (member, operation.Syntax.GetLocation(), held));
                }
                return;
            }
            if (operation is IInvocationOperation invocation) {
                Call(summary: summary, callee: invocation.TargetMethod, location: invocation.Syntax.GetLocation(), held: held);
            }
        }
        private void Call(Summary summary, IMethodSymbol callee, Location location, ImmutableArray<Held> held) {
            var target = ((callee.ReducedFrom ?? callee).OriginalDefinition);

            if (SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, compilation.Assembly)) {
                summary.Calls.Add(item: (target, location, held));
            }
        }

        public void Judge(CompilationAnalysisContext context) {
            var blocks = Blocking();
            var takes = Taken();

            foreach (var pair in m_summaries) {
                foreach (var wait in pair.Value.Waits) {
                    if (TryBlame(held: wait.Held, blamed: out var blamed)) {
                        context.ReportDiagnostic(diagnostic: Diagnostic.Create(descriptor: Lock001HeldAcrossAWait, location: wait.Location, messageArgs: [blamed.Name, wait.Member, string.Empty]));
                    }
                }
                foreach (var call in pair.Value.Calls) {
                    if (TryBlame(held: call.Held, blamed: out var blamed) && blocks.TryGetValue(key: call.Callee, value: out var path)) {
                        context.ReportDiagnostic(diagnostic: Diagnostic.Create(descriptor: Lock001HeldAcrossAWait, location: call.Location, messageArgs: [blamed.Name, call.Callee.Name, $" through {path}"]));
                    }
                }
            }

            // The order every acquisition makes: each lock held where another is taken, directly or through calls.
            var orders = new Dictionary<ISymbol, Dictionary<ISymbol, (Location Location, string Held, string Taken)>>(comparer: SymbolEqualityComparer.Default);

            void Order(Held outer, Held inner, Location location) {
                if ((outer.Field is not { } from) || (inner.Field is not { } to) || SymbolEqualityComparer.Default.Equals(from, to)) {
                    return;
                }
                if (!orders.TryGetValue(key: from, value: out var after)) {
                    orders[from] = after = new Dictionary<ISymbol, (Location, string, string)>(comparer: SymbolEqualityComparer.Default);
                }
                if (!after.ContainsKey(key: to)) {
                    after[to] = (location, outer.Name, inner.Name);
                }
            }

            foreach (var pair in m_summaries) {
                foreach (var take in pair.Value.Takes) {
                    foreach (var outer in take.Held) {
                        Order(outer: outer, inner: take.Lock, location: take.Location);
                    }
                }
                foreach (var call in pair.Value.Calls) {
                    if ((call.Held.Length == 0) || !takes.TryGetValue(key: call.Callee, value: out var inners)) {
                        continue;
                    }
                    foreach (var outer in call.Held) {
                        foreach (var inner in inners) {
                            Order(outer: outer, inner: inner, location: call.Location);
                        }
                    }
                }
            }
            foreach (var pair in orders) {
                foreach (var edge in pair.Value) {
                    if (Reaches(orders: orders, from: edge.Key, to: pair.Key, through: out var back)) {
                        context.ReportDiagnostic(diagnostic: Diagnostic.Create(descriptor: Lock002TakenInBothOrders, location: edge.Value.Location, messageArgs: [edge.Value.Taken, edge.Value.Held, (back is null ? string.Empty : $" ({back})")]));
                    }
                }
            }
        }
        // The methods that block, each with the shortest path of calls to its wait.
        private Dictionary<ISymbol, string> Blocking() {
            var blocks = new Dictionary<ISymbol, string>(comparer: SymbolEqualityComparer.Default);

            foreach (var pair in m_summaries) {
                foreach (var wait in pair.Value.Waits) {
                    blocks[pair.Key] = wait.Member;
                    break;
                }
            }
            for (var changed = true; changed;) {
                changed = false;
                foreach (var pair in m_summaries) {
                    if (blocks.ContainsKey(key: pair.Key)) {
                        continue;
                    }
                    foreach (var call in pair.Value.Calls) {
                        if (blocks.TryGetValue(key: call.Callee, value: out var path)) {
                            blocks[pair.Key] = $"{call.Callee.Name} → {path}";
                            changed = true;
                            break;
                        }
                    }
                }
            }

            return blocks;
        }
        // The named locks each method takes, itself or through its calls.
        private Dictionary<ISymbol, HashSet<Held>> Taken() {
            var taken = new Dictionary<ISymbol, HashSet<Held>>(comparer: SymbolEqualityComparer.Default);

            foreach (var pair in m_summaries) {
                foreach (var take in pair.Value.Takes) {
                    if (take.Lock.Field is not null) {
                        if (!taken.TryGetValue(key: pair.Key, value: out var set)) {
                            taken[pair.Key] = set = [];
                        }
                        _ = set.Add(item: take.Lock);
                    }
                }
            }
            for (var changed = true; changed;) {
                changed = false;
                foreach (var pair in m_summaries) {
                    foreach (var call in pair.Value.Calls) {
                        if (!taken.TryGetValue(key: call.Callee, value: out var inner)) {
                            continue;
                        }
                        if (!taken.TryGetValue(key: pair.Key, value: out var set)) {
                            taken[pair.Key] = set = [];
                        }
                        foreach (var held in inner) {
                            changed |= set.Add(item: held);
                        }
                    }
                }
            }

            return taken;
        }
    }

    // Whether the order graph leads from one lock back to another, and the lock it returns through.
    private static bool Reaches(Dictionary<ISymbol, Dictionary<ISymbol, (Location Location, string Held, string Taken)>> orders, ISymbol from, ISymbol to, out string? through) {
        var seen = new HashSet<ISymbol>(comparer: SymbolEqualityComparer.Default);
        var pending = new Stack<(ISymbol Lock, string? Via)>();

        pending.Push(item: (from, null));
        while (pending.Count != 0) {
            var (current, via) = pending.Pop();

            if (!seen.Add(item: current) || !orders.TryGetValue(key: current, value: out var after)) {
                continue;
            }
            foreach (var edge in after) {
                if (SymbolEqualityComparer.Default.Equals(edge.Key, to)) {
                    through = via;
                    return true;
                }
                pending.Push(item: (edge.Key, (via ?? edge.Value.Taken)));
            }
        }

        through = null;
        return false;
    }
    // The method an operation runs in: the member that contains it, or the local function it stands in. An operation
    // inside a lambda runs wherever the lambda is called, which nothing tells, so it is read as no method's.
    private static ISymbol? Owner(IOperation operation, ISymbol containing) {
        for (var current = operation.Parent; (current is not null); current = current.Parent) {
            switch (current) {
                case IAnonymousFunctionOperation:
                    return null;
                case ILocalFunctionOperation local:
                    return local.Symbol.OriginalDefinition;
            }
        }

        return containing switch {
            IMethodSymbol method => method.OriginalDefinition,
            IPropertySymbol { GetMethod: { } getter } => getter.OriginalDefinition,
            _ => null,
        };
    }
    // The locks held where an operation stands, outermost first: each lock statement whose body contains it, up to the
    // method it runs in.
    private static ImmutableArray<Held> HeldAt(IOperation operation) {
        var held = ImmutableArray.CreateBuilder<Held>();
        var child = operation;

        for (var current = operation.Parent; (current is not null); child = current, current = current.Parent) {
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation) {
                break;
            }
            if ((current is ILockOperation take) && ReferenceEquals(objA: take.Body, objB: child)) {
                held.Insert(index: 0, item: Name(locked: take.LockedValue));
            }
        }

        return held.ToImmutable();
    }
    private static Held Name(IOperation locked) {
        while (locked is IConversionOperation conversion) {
            locked = conversion.Operand;
        }

        return locked switch {
            IFieldReferenceOperation field => Of(member: field.Field.OriginalDefinition),
            IPropertyReferenceOperation property => Of(member: property.Property.OriginalDefinition),
            _ => new Held(Field: null, Name: locked.Syntax.ToString(), Exempt: false),
        };
    }
    private static Held Of(ISymbol member) {
        var exempt = false;

        foreach (var attribute in member.GetAttributes()) {
            exempt |= (attribute.AttributeClass?.Name == ExemptionAttribute);
        }

        return new Held(Field: member, Name: $"{member.ContainingType?.Name}.{member.Name}", Exempt: exempt);
    }
    // The innermost lock held that is not held across waits by design, or none.
    private static bool TryBlame(ImmutableArray<Held> held, out Held blamed) {
        for (var index = (held.Length - 1); (index >= 0); index--) {
            if (!held[index].Exempt) {
                blamed = held[index];
                return true;
            }
        }

        blamed = default;
        return false;
    }
    private static bool IsWrite(IPropertyReferenceOperation reference) =>
        ((reference.Parent is IAssignmentOperation assignment) && ReferenceEquals(objA: assignment.Target, objB: reference));
}
