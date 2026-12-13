using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Puck.Analyzers.NamedTypes;

namespace Puck.Analyzers;

/// <summary>
/// SCHED001: CPU work starts, or is sized, beside the engine's one job pool, <c>Puck.Hosting.Jobs.JobPool</c>. A project is
/// held to the rule when it sets the MSBuild property <c>PuckSchedulerRule</c> to <c>true</c>; a test assembly (one that
/// references xUnit v3) never is.
/// <para>
/// The rule reports, from the compiler's symbols, a call or a method group of <c>Task.Run</c>, a task's <c>Start</c>,
/// <c>TaskFactory.StartNew</c> (<c>Task.Factory.StartNew</c>), any member of <c>Parallel</c> (<c>For</c>,
/// <c>ForEach</c>, <c>Invoke</c> and their asynchronous forms), <c>ThreadPool.QueueUserWorkItem</c> and
/// <c>UnsafeQueueUserWorkItem</c>, and the engine's thread door <c>HostThreads.Create</c> and <c>Start</c>; the creation
/// of a <c>System.Threading.Thread</c>; and a read of <c>Environment.ProcessorCount</c>, the figure a parallel loop or a
/// private pool sizes itself from beside the pool's own (<c>JobWorkers</c>).
/// </para>
/// <para>
/// These pass inside the pool's own implementation (any type of the <c>Puck.Hosting.Jobs</c> namespace), inside
/// <c>Puck.Abstractions.Jobs.PoolFork</c>, whose fork falls back to the runtime's thread pool for a thread no job pool
/// runs, and inside <c>Puck.Abstractions.Jobs.HostThreads</c>, the thread door itself; and inside a member, a local
/// function or a lambda marked <c>[OffPool(reason)]</c> (<c>build/OffPoolAttribute.cs</c>), at any depth of lambda or
/// local function, a property's accessors and a field's initializer included: I/O, a dedicated thread, a verb-driven
/// tool, or a reading of the machine.
/// </para>
/// The rule cannot see concurrency reached through reflection, through a delegate an assembly the rule does not hold
/// starts, or through a library that starts threads of its own.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SchedulerAnalyzer : DiagnosticAnalyzer {
    /// <summary>The MSBuild property, surfaced to the analyzer as a compiler-visible property, that holds a project to
    /// the rule.</summary>
    public const string RuleProperty = "build_property.PuckSchedulerRule";

    private const string Category = "Puck.Scheduler";
    private const string PoolNamespace = "Puck.Hosting.Jobs";
    private const string ForkNamespace = "Puck.Abstractions.Jobs";
    // The mark linked into every project as source (build/OffPoolAttribute.cs), matched by name.
    private const string OffPoolMark = "Puck.OffPoolAttribute";

    /// <summary>SCHED001: CPU work starts or is sized beside the job pool.</summary>
    public static readonly DiagnosticDescriptor Sched001BesideThePool = new(
        id: "SCHED001",
        title: "CPU work runs beside the job pool",
        messageFormat: "'{0}' starts or sizes CPU work beside the engine's job pool; fork through PoolFork or IForkPool, submit through IBackgroundJobs or JobPool, or mark the member [OffPool] with its reason (I/O, a dedicated thread, a tool)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Every piece of the engine's CPU work runs on Puck.Hosting.Jobs.JobPool, whose class order, bounded units and cap protect the frame; a thread-pool task, a parallel loop, a thread or a worker count sized from the processor count beside it competes with the frame unseen. I/O, a dedicated thread and a verb-driven tool stand beside the pool by name."
    );

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(item: Sched001BesideThePool);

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
            start.RegisterOperationAction(action: AnalyzeMethodReference, operationKinds: OperationKind.MethodReference);
            start.RegisterOperationAction(action: AnalyzeObjectCreation, operationKinds: OperationKind.ObjectCreation);
            start.RegisterOperationAction(action: AnalyzePropertyReference, operationKinds: OperationKind.PropertyReference);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context) {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;

        if (StartsWork(method: method) && !Exempt(context: context)) {
            Report(context: context, symbol: method);
        }
    }
    private static void AnalyzeMethodReference(OperationAnalysisContext context) {
        var method = ((IMethodReferenceOperation)context.Operation).Method;

        if (StartsWork(method: method) && !Exempt(context: context)) {
            Report(context: context, symbol: method);
        }
    }
    private static void AnalyzeObjectCreation(OperationAnalysisContext context) {
        var created = ((IObjectCreationOperation)context.Operation).Type;

        if (Is(type: created, @namespace: "System.Threading", name: "Thread") && !Exempt(context: context)) {
            context.ReportDiagnostic(diagnostic: Diagnostic.Create(
                descriptor: Sched001BesideThePool,
                location: context.Operation.Syntax.GetLocation(),
                messageArgs: "new Thread"
            ));
        }
    }
    private static void AnalyzePropertyReference(OperationAnalysisContext context) {
        var property = ((IPropertyReferenceOperation)context.Operation).Property;

        if ((property.Name == "ProcessorCount") && Is(type: property.ContainingType, @namespace: "System", name: "Environment") && !Exempt(context: context)) {
            Report(context: context, symbol: property);
        }
    }
    private static void Report(OperationAnalysisContext context, ISymbol symbol) =>
        context.ReportDiagnostic(diagnostic: Diagnostic.Create(
            descriptor: Sched001BesideThePool,
            location: context.Operation.Syntax.GetLocation(),
            messageArgs: $"{symbol.ContainingType?.Name}.{symbol.Name}"
        ));
    // Whether the method hands work to a thread the pool does not run: a thread-pool task, a parallel loop, a queued
    // work item, or a thread the engine's thread door starts.
    private static bool StartsWork(IMethodSymbol method) {
        var type = method.ContainingType;

        if (Is(type: type, @namespace: "System.Threading.Tasks", name: "Parallel")) {
            return true;
        }
        if ((method.Name is "Create" or "Start") && Is(type: type, @namespace: ForkNamespace, name: "HostThreads")) {
            return true;
        }

        return method.Name switch {
            "Run" or "Start" => Is(type: type, @namespace: "System.Threading.Tasks", name: "Task"),
            "StartNew" => Is(type: type, @namespace: "System.Threading.Tasks", name: "TaskFactory"),
            "QueueUserWorkItem" or "UnsafeQueueUserWorkItem" => Is(type: type, @namespace: "System.Threading", name: "ThreadPool"),
            _ => false,
        };
    }
    // Inside the pool, inside the fork's runtime-pool fallback or the thread door, or inside a member, a local function or a
    // lambda marked [OffPool], at any depth. An operation's containing symbol is the member whose body holds it, so the
    // local functions and lambdas between the two are read from the operation's ancestors.
    private static bool Exempt(OperationAnalysisContext context) {
        for (var current = context.Operation.Parent; (current is not null); current = current.Parent) {
            var function = current switch {
                ILocalFunctionOperation local => local.Symbol,
                IAnonymousFunctionOperation lambda => lambda.Symbol,
                _ => null,
            };

            if ((function is not null) && Carries(attribute: OffPoolMark, symbol: function)) {
                return true;
            }
        }

        return Exempt(symbol: context.ContainingSymbol);
    }
    private static bool Exempt(ISymbol? symbol) {
        if (
            IsWithin(symbol: symbol, @namespace: ForkNamespace, name: "PoolFork") ||
            IsWithin(symbol: symbol, @namespace: ForkNamespace, name: "HostThreads")
        ) {
            return true;
        }
        for (var current = symbol; ((current is not null) && (current is not INamespaceSymbol)); current = current.ContainingSymbol) {
            if (current is INamedTypeSymbol type) {
                if (InPool(type: type)) {
                    return true;
                }
                continue;
            }
            if (Carries(attribute: OffPoolMark, symbol: current)) {
                return true;
            }
            if ((current is IMethodSymbol { AssociatedSymbol: { } associated }) && Carries(attribute: OffPoolMark, symbol: associated)) {
                return true;
            }
        }

        return false;
    }
    private static bool InPool(INamedTypeSymbol type) =>
        (type.ContainingNamespace?.ToDisplayString() is { } space) &&
        (string.Equals(a: space, b: PoolNamespace, comparisonType: StringComparison.Ordinal) || space.StartsWith(value: PoolNamespace + ".", comparisonType: StringComparison.Ordinal));
}
