using System.Text.RegularExpressions;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Puck.Cli.Source;

namespace Puck.Cli.Scan.Analyzers;

// Emits one JSONL record per lock site, each tagged with a `kind`:
//   lock                — a `lock (expr) {...}` statement; text is the lock-object EXPRESSION (the field
//                         that drives lock ordering and the lock-on-this/typeof/public/string smells),
//                         NOT the body.
//   lock-type/semaphore/mutex/rwlock/rwlock-slim/spinlock
//                       — a field/local/using/for/property DECLARATION of an instance primitive (Lock is
//                         System.Threading.Lock, net9+).
//   monitor/interlocked — a Monitor.* / Interlocked.* member call (a static-class call IS the lock site;
//                         there is no instance to anchor on).
//   synchronized-method — a [MethodImpl(MethodImplOptions.Synchronized)] attribute.
// Two kinds are read from a `lock` statement's body, as far as it runs on the thread that holds the lock (not into a
// lambda, an anonymous method or a local function it declares), and add to its `lock` record:
//   held-wait           — a call that blocks while the lock is held (text `<lock> held across <call>`, at the call's
//                         line): a wait door's member other than the three that wait on the monitor they hold
//                         (`HostWaits.OnCondition`, `IdleOnCondition`, `OnDelegatedWork`), a fork's join
//                         (`PoolFork.Run`, `RunRanges`, `For`, a pool's `Fork` or `Join`), a task's, an event's, a
//                         semaphore's or a thread's wait (`Wait`, `WaitAll`, `WaitAny`, `WaitOne`, `SignalAndWait`,
//                         `Join`, `GetResult`), a sleep or spin, a build's or a ticket's (`WaitFinished`,
//                         `CancelAndWait`, `WaitOut`, `Reclaim`), or a file lock's acquisition. `Monitor.Wait` releases
//                         the lock it waits on and is left out.
//   nested              — a `lock` statement inside another's body (text `<outer> -> <inner>`, at the inner header),
//                         an order two threads must agree on.
// Detection is purely syntactic (no semantic model): a field typed `object` only surfaces through the
// `lock (_gate)` that uses it, and a fully-aliased/using-static primitive may slip through. A held-wait or a nesting
// reached through a call the body makes, or under a `Lock.EnterScope` scope, is not seen; a member named like a wait
// that does not block is reported. The site axes are disjoint, so no node is counted twice (a Lock field and the
// lock() that uses it are two distinct sites).
internal sealed class LockAnalyzer : ISourceAnalyzer {
    // Static synchronization classes whose member calls are themselves the lock site.
    private static readonly Dictionary<string, string> StaticLockClasses = new(comparer: StringComparer.Ordinal) {
        ["Monitor"] = "monitor",
        ["Interlocked"] = "interlocked",
    };
    // Instance synchronization types, recorded where they are DECLARED.
    private static readonly Dictionary<string, string> InstanceLockTypes = new(comparer: StringComparer.Ordinal) {
        ["Lock"] = "lock-type",
        ["SemaphoreSlim"] = "semaphore",
        ["Mutex"] = "mutex",
        ["ReaderWriterLock"] = "rwlock",
        ["ReaderWriterLockSlim"] = "rwlock-slim",
        ["SpinLock"] = "spinlock",
    };
    private static readonly Regex WhitespaceRun = new(pattern: "\\s+");
    // Members, by name, that block until another thread's progress or a time: a task's, an event's, a semaphore's, a
    // thread's or a fork's wait or join, a sleep or spin, a build's or a ticket's wait, a directory lock.
    private static readonly HashSet<string> BlockingMembers = new(comparer: StringComparer.Ordinal) {
        "AcquireLock", "CancelAndWait", "Fork", "GetResult", "Join", "Reclaim", "SignalAndWait", "Sleep", "SpinUntil",
        "Wait", "WaitAll", "WaitAny", "WaitFinished", "WaitOne", "WaitOut",
    };
    // Receivers whose members of those names do not block: a string's and a path's Join, and the monitor's Wait, which
    // releases the lock it waits on.
    private static readonly HashSet<string> NonBlockingReceivers = new(comparer: StringComparer.Ordinal) {
        "Monitor", "Path", "String", "string",
    };
    // The wait door's members that do not block under a held lock: the three that wait on the monitor they are handed,
    // releasing it, and those that wait for nothing.
    private static readonly HashSet<string> NonBlockingDoorMembers = new(comparer: StringComparer.Ordinal) {
        "BeginPumpIteration", "ClaimConsumer", "DescribeStanding", "EndPump", "Expired", "IdleOnCondition", "OnCondition",
        "OnDelegatedWork", "Serve", "Standing", "TakeServiceOverrun", "ThrowIfPending",
    };

    // Pure-syntax classification of one node into a lock site, or null for anything that is not one. The
    // cases are mutually exclusive node shapes, so a node is recorded at most once.
    private static (string Kind, string Text, int StartLine, int EndLine)? Classify(SyntaxNode node) {
        switch (node) {
            // `lock (expr) {...}` — record only the header span and the lock-object expression; the body
            // would bloat the record and the target is the signal.
            case LockStatementSyntax lockStatement: {
                    var (start, end) = ScanJsonl.LineRange(
                        start: lockStatement.LockKeyword.GetLocation(),
                        end: lockStatement.CloseParenToken.GetLocation()
                    );

                    return ("lock", Condense(text: lockStatement.Expression.ToString()), start, end);
                }

            // Monitor.Enter(...) / Interlocked.Increment(...), including a qualified receiver like
            // System.Threading.Monitor.Enter (rightmost name is matched).
            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax memberAccess } invocation
                when ((ReceiverTypeName(expression: memberAccess.Expression) is { } receiver)
                    && StaticLockClasses.TryGetValue(
            key: receiver,
            value: out var staticKind
        )): {
                    var (start, end) = ScanJsonl.LineRange(location: invocation.GetLocation());

                    return (staticKind, Condense(text: invocation.ToString()), start, end);
                }

            // Field / local / using / for declaration of an instance primitive.
            case VariableDeclarationSyntax variableDeclaration
                when InstanceLockTypes.TryGetValue(
            key: SimpleTypeName(type: variableDeclaration.Type),
            value: out var declaredKind
        ): {
                    var (start, end) = ScanJsonl.LineRange(location: variableDeclaration.GetLocation());

                    return (declaredKind, Condense(text: variableDeclaration.ToString()), start, end);
                }

            // Property of an instance primitive (rare; PropertyDeclaration is not a VariableDeclaration,
            // so it needs its own case).
            case PropertyDeclarationSyntax propertyDeclaration
                when InstanceLockTypes.TryGetValue(
            key: SimpleTypeName(type: propertyDeclaration.Type),
            value: out var propertyKind
        ): {
                    var (start, end) = ScanJsonl.LineRange(location: propertyDeclaration.GetLocation());

                    return (propertyKind, Condense(text: $"{propertyDeclaration.Type} {propertyDeclaration.Identifier.ValueText}"), start, end);
                }

            // [MethodImpl(MethodImplOptions.Synchronized)] — a whole-method monitor lock.
            case AttributeSyntax attribute
                when ((SimpleTypeName(type: attribute.Name) is "MethodImpl" or "MethodImplAttribute")
                    && attribute.ToString().Contains(
            comparisonType: StringComparison.Ordinal,
            value: "Synchronized"
        )): {
                    var (start, end) = ScanJsonl.LineRange(location: attribute.GetLocation());

                    return ("synchronized-method", Condense(text: attribute.ToString()), start, end);
                }

            default:
                return null;
        }
    }
    // Collapses a node's source text to a trimmed single line and caps the length, so every record is a
    // readable one-liner rather than a wrapped, indented fragment.
    private static string Condense(string text) {
        var condensed = WhitespaceRun.Replace(
            input: text.Trim(),
            replacement: " "
        );

        return ((condensed.Length <= 200)
            ? condensed
            : string.Concat(
                str0: condensed.AsSpan(
                    length: 197,
                    start: 0
                ),
                str1: "..."
            )
        );
    }
    // Rightmost identifier of an invocation receiver: Monitor -> Monitor, System.Threading.Monitor ->
    // Monitor, string -> string. Anything else (a call result, an indexer) yields null and is not a static lock class.
    private static string? ReceiverTypeName(ExpressionSyntax expression) => expression switch {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        PredefinedTypeSyntax predefined => predefined.Keyword.ValueText,
        _ => null
    };
    // Rightmost identifier of a possibly-qualified/nullable type name: System.Threading.Lock -> Lock,
    // SemaphoreSlim? -> SemaphoreSlim. Generics and arrays keep their suffix and simply fail to match the
    // lock-type set, as intended.
    private static string SimpleTypeName(TypeSyntax type) {
        var name = type.ToString();
        var lastDot = name.LastIndexOf(value: '.');

        if (lastDot >= 0) {
            name = name[(lastDot + 1)..];
        }

        return name.TrimEnd(
            '?',
            ' '
        );
    }

    // The call an invocation makes when it blocks the thread that makes it, spelled `Receiver.Member` (or `Member` for
    // a call with no named receiver), or null.
    private static string? BlockingCall(InvocationExpressionSyntax invocation) {
        var receiver = ((invocation.Expression is MemberAccessExpressionSyntax access) ? ReceiverTypeName(expression: access.Expression) : null);
        var name = invocation.Expression switch {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };

        if (name is null) {
            return null;
        }

        var blocks = receiver switch {
            "HostWaits" => !NonBlockingDoorMembers.Contains(item: name),
            "PoolFork" => (name is "Run" or "RunRanges" or "For"),
            "FileLock" or "FileLockWait" => (name == "Acquire"),
            _ => (BlockingMembers.Contains(item: name) && ((receiver is null) || !NonBlockingReceivers.Contains(item: receiver))),
        };

        return (!blocks ? null : ((receiver is null) ? name : $"{receiver}.{name}"));
    }
    // The nodes a lock statement's body runs on the thread that holds the lock: not a lambda's, an anonymous method's or
    // a local function's body, which may run later or elsewhere.
    private static IEnumerable<SyntaxNode> HeldNodes(LockStatementSyntax lockStatement) =>
        lockStatement.Statement.DescendantNodesAndSelf(descendIntoChildren: static node => (node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)));
    // The nearest lock statement whose held body holds this one, or null.
    private static LockStatementSyntax? OuterLock(LockStatementSyntax lockStatement) {
        for (var node = lockStatement.Parent; (node is not null); node = node.Parent) {
            switch (node) {
                case LockStatementSyntax outer:
                    return outer;
                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax:
                    return null;
            }
        }

        return null;
    }

    public (string Jsonl, string Grouped) Analyze(SourceCorpus corpus, ScanOptions options) {
        var sites = new ScanSites();

        foreach (var parsed in corpus.Files) {
            foreach (var node in parsed.Root.DescendantNodes()) {
                if (Classify(node: node) is not { } site) {
                    continue;
                }

                sites.Add(
                    endLine: site.EndLine,
                    file: parsed.Relative,
                    kind: site.Kind,
                    line: site.StartLine,
                    text: site.Text
                );

                if (node is not LockStatementSyntax lockStatement) {
                    continue;
                }

                if (OuterLock(lockStatement: lockStatement) is { } outer) {
                    sites.Add(
                        endLine: site.EndLine,
                        file: parsed.Relative,
                        kind: "nested",
                        line: site.StartLine,
                        text: $"{Condense(text: outer.Expression.ToString())} -> {site.Text}"
                    );
                }

                foreach (var held in HeldNodes(lockStatement: lockStatement)) {
                    if ((held is not InvocationExpressionSyntax invocation) || (BlockingCall(invocation: invocation) is not { } call)) {
                        continue;
                    }

                    var (start, end) = ScanJsonl.LineRange(location: invocation.GetLocation());

                    sites.Add(
                        endLine: end,
                        file: parsed.Relative,
                        kind: "held-wait",
                        line: start,
                        text: $"{site.Text} held across {call}"
                    );
                }
            }
        }

        return sites.Finish(
            digest: $"scan[locks]: {sites.Count} lock records ({sites.Breakdown()}) across {sites.FileCount} files (of {corpus.FileCount} scanned).",
            maxPerChunk: options.MaxPerChunk
        );
    }
}
