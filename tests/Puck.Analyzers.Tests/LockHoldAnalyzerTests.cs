using System.Collections.Immutable;
using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>
/// Exercises <see cref="LockHoldAnalyzer"/>: a lock held across a wait is reported, directly or through calls at any
/// depth, while the waits that give their lock back pass; two locks taken in both orders, directly or through calls, are
/// reported where each order closes the cycle, and one order is not; a lambda's body is read as running elsewhere; a
/// project that does not set the property is not held at all.
/// </summary>
public sealed class LockHoldAnalyzerTests {
    private const string Machinery = """
        namespace Puck.Abstractions.Waiting {
            public static class HostWaits {
                public static void Wait(System.TimeSpan deadline, string reason) { }
                public static void OnCondition(object gate, System.Func<bool> condition, string reason) { }
                public static void ThrowIfPending() { }
            }
        }

        """;

    private static readonly ImmutableDictionary<string, string> Held = ImmutableDictionary<string, string>.Empty.Add(key: LockHoldAnalyzer.RuleProperty, value: "true");

    private static AnalysisResult Analyze(string source, ImmutableDictionary<string, string>? options = null) {
        var compilation = Harness.Compile(Harness.DefaultAssemblyName, new SourceFile(Name: "Machinery.cs", Text: Machinery), new SourceFile(Name: "Subject.cs", Text: source));
        var result = Harness.Analyze(
            analyzer: new LockHoldAnalyzer(),
            // A compilation that references xUnit is a test assembly, which the rules never hold.
            compilation: compilation.WithReferences(references: Harness.RuntimeReferences.Where(predicate: static reference => !(reference.Display ?? string.Empty).Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: "xunit"))),
            globalOptions: (options ?? Held)
        );

        Assert.True(condition: result.CompilesCleanly, userMessage: result.CompilerErrorText);
        return result;
    }

    [Fact]
    public void AWaitUnderALockIsReported() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_gate = new();

                public void Hold(Task task, ManualResetEventSlim signal) {
                    lock (m_gate) {
                        Thread.Sleep(1);
                        task.Wait();
                        signal.Wait();
                        Puck.Abstractions.Waiting.HostWaits.Wait(System.TimeSpan.FromSeconds(1), "reason");
                    }
                }
            }
            """);

        Assert.Equal(expected: 4, actual: result.WithId(id: "LOCK001").Length);
    }
    [Fact]
    public void AWaitReachedThroughCallsIsReportedAtTheCallUnderTheLock() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_gate = new();

                public void Hold() {
                    lock (m_gate) {
                        First();
                    }
                }
                private void First() => Second();
                private void Second() => Thread.Sleep(1);
            }
            """);
        var reported = Assert.Single(collection: result.WithId(id: "LOCK001"));

        Assert.Contains(expectedSubstring: "Second", actualString: reported.GetMessage());
    }
    [Fact]
    public void TheWaitsThatGiveTheirLockBackPass() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_gate = new();

                public void Hold() {
                    lock (m_gate) {
                        _ = Monitor.Wait(m_gate, 10);
                        Puck.Abstractions.Waiting.HostWaits.OnCondition(m_gate, () => true, "reason");
                    }
                }
            }
            """);

        Assert.Empty(collection: result.WithId(id: "LOCK001"));
    }
    [Fact]
    public void ALambdasBodyIsReadAsRunningElsewhere() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_gate = new();
                private Action? m_later;

                public void Hold() {
                    lock (m_gate) {
                        m_later = () => Thread.Sleep(1);
                    }
                }
            }
            """);

        Assert.Empty(collection: result.WithId(id: "LOCK001"));
    }
    [Fact]
    public void TwoLocksTakenInBothOrdersAreReported() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_first = new();
                private readonly object m_second = new();

                public void Forward() {
                    lock (m_first) {
                        lock (m_second) { }
                    }
                }
                public void Backward() {
                    lock (m_second) {
                        lock (m_first) { }
                    }
                }
            }
            """);

        Assert.Equal(expected: 2, actual: result.WithId(id: "LOCK002").Length);
    }
    [Fact]
    public void AnOrderReachedThroughCallsIsReported() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_first = new();
                private readonly object m_second = new();

                public void Forward() {
                    lock (m_first) {
                        TakeSecond();
                    }
                }
                public void Backward() {
                    lock (m_second) {
                        TakeFirst();
                    }
                }
                private void TakeFirst() { lock (m_first) { } }
                private void TakeSecond() { lock (m_second) { } }
            }
            """);

        Assert.Equal(expected: 2, actual: result.WithId(id: "LOCK002").Length);
    }
    [Fact]
    public void OneOrderIsNotReported() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_first = new();
                private readonly object m_second = new();

                public void Forward() {
                    lock (m_first) {
                        lock (m_second) { }
                    }
                }
                public void Again() {
                    lock (m_first) {
                        lock (m_second) { }
                    }
                }
            }
            """);

        Assert.Empty(collection: result.WithId(id: "LOCK002"));
    }
    [Fact]
    public void ALockHeldAcrossWaitsByDesignPassesAndALockInsideItIsStillJudged() {
        var result = Analyze(source: """
            namespace Puck {
                [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Property)]
                internal sealed class HeldAcrossWaitsAttribute(string reason) : System.Attribute { public string Reason { get; } = reason; }
            }
            public sealed class Subject {
                [Puck.HeldAcrossWaits(reason: "the span it serialises waits on nothing that takes it")]
                private readonly object m_span = new();
                private readonly object m_inner = new();

                [Puck.HeldAcrossWaits(reason: "the same span, read through a property")]
                public object Span => m_span;

                public void Hold() {
                    lock (m_span) {
                        Thread.Sleep(1);
                    }
                    lock (Span) {
                        Thread.Sleep(1);
                        lock (m_inner) {
                            Thread.Sleep(1);
                        }
                    }
                }
            }
            """);
        var reported = Assert.Single(collection: result.WithId(id: "LOCK001"));

        Assert.Contains(expectedSubstring: "Subject.m_inner", actualString: reported.GetMessage());
    }
    [Fact]
    public void ALockReadThroughAPropertyIsOrdered() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_first = new();
                private readonly object m_second = new();

                public object Second => m_second;

                public void One() {
                    lock (m_first) {
                        lock (Second) { }
                    }
                }
                public void Other() {
                    lock (Second) {
                        lock (m_first) { }
                    }
                }
            }
            """);

        Assert.Equal(expected: 2, actual: result.WithId(id: "LOCK002").Length);
    }
    [Fact]
    public void ADoorMemberThatOnlyReadsItsStandingDoesNotBlock() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_gate = new();

                public void Hold() {
                    lock (m_gate) {
                        Puck.Abstractions.Waiting.HostWaits.ThrowIfPending();
                    }
                }
            }
            """);

        Assert.Empty(collection: result.WithId(id: "LOCK001"));
    }
    [Fact]
    public void AProjectThatDoesNotSetThePropertyIsNotHeld() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_gate = new();

                public void Hold() {
                    lock (m_gate) {
                        Thread.Sleep(1);
                    }
                }
            }
            """, options: ImmutableDictionary<string, string>.Empty);

        Assert.Empty(collection: result.Analyzer);
    }
}
