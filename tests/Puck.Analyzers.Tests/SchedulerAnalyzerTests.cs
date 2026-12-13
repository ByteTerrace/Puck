using System.Collections.Immutable;
using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>
/// Exercises <see cref="SchedulerAnalyzer"/>: a project held to the rule is refused every way of starting or sizing CPU
/// work beside the job pool, through a method group too; the pool's own namespace, the fork's runtime-pool fallback, the
/// thread door and a member marked <c>[OffPool]</c> pass; a project that does not set the property is not held at all.
/// </summary>
public sealed class SchedulerAnalyzerTests {
    private const string Machinery = """
        namespace Puck.Abstractions.Jobs {
            public static class HostThreads {
                public static Thread Create(ThreadStart start, string name) => new Thread(start) { IsBackground = true, Name = name };
                public static Thread Start(ThreadStart start, string name) {
                    var thread = Create(start, name);

                    thread.Start();
                    return thread;
                }
            }
            public static class PoolFork {
                public static void Run(int partitions, Action<int> body) {
                    for (var helper = 1; (helper < Math.Min(partitions, Environment.ProcessorCount)); helper++) {
                        _ = ThreadPool.UnsafeQueueUserWorkItem(_ => { }, null);
                    }
                    for (var partition = 0; (partition < partitions); partition++) { body(partition); }
                }
            }
        }
        namespace Puck {
            internal enum OffPoolReason { Io, DedicatedThread, Tool, MachineReading }
            [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor | System.AttributeTargets.Property | System.AttributeTargets.Field)]
            internal sealed class OffPoolAttribute(OffPoolReason reason) : System.Attribute { public OffPoolReason Reason { get; } = reason; }
        }

        """;

    private static readonly ImmutableDictionary<string, string> Held = ImmutableDictionary<string, string>.Empty.Add(key: SchedulerAnalyzer.RuleProperty, value: "true");

    private static AnalysisResult Analyze(string source, ImmutableDictionary<string, string>? options = null) {
        var compilation = Harness.Compile(Harness.DefaultAssemblyName, new SourceFile(Name: "Machinery.cs", Text: Machinery), new SourceFile(Name: "Subject.cs", Text: source));
        var result = Harness.Analyze(
            analyzer: new SchedulerAnalyzer(),
            // A compilation that references xUnit is a test assembly, which the rule never holds.
            compilation: compilation.WithReferences(references: Harness.RuntimeReferences.Where(predicate: static reference => !(reference.Display ?? string.Empty).Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: "xunit"))),
            globalOptions: (options ?? Held)
        );

        Assert.True(condition: result.CompilesCleanly, userMessage: result.CompilerErrorText);
        return result;
    }

    [Fact]
    public void EveryWayBesideThePoolIsReported() {
        var result = Analyze(source: """
            public sealed class Subject {
                public async Task Spread(int[] items) {
                    await Task.Run(() => { });
                    await Task.Factory.StartNew(() => { });
                    new Task(() => { }).Start();
                    _ = Parallel.For(0, items.Length, _ => { });
                    _ = Parallel.ForEach(items, _ => { });
                    Parallel.Invoke(() => { }, () => { });
                    new Thread(() => { }).Start();
                    _ = ThreadPool.QueueUserWorkItem(_ => { });
                    _ = ThreadPool.UnsafeQueueUserWorkItem(_ => { }, null);
                    _ = Puck.Abstractions.Jobs.HostThreads.Start(() => { }, "worker");
                    _ = Puck.Abstractions.Jobs.HostThreads.Create(() => { }, "worker");
                    var workers = Math.Max(1, (Environment.ProcessorCount / 2));
                }
            }
            """);

        Assert.Equal(expected: 12, actual: result.WithId(id: "SCHED001").Length);
    }
    [Fact]
    public void AMethodGroupThatStartsWorkIsReported() {
        var result = Analyze(source: """
            public sealed class Launcher {
                private readonly Func<Action, Task> m_run;
                public Launcher(Func<Action, Task>? run) { m_run = (run ?? Task.Run); }
                public Task Go() => m_run(() => { });
            }
            """);

        var diagnostic = result.Single(id: "SCHED001");

        Assert.Contains(expectedSubstring: "Task.Run", actualString: diagnostic.GetMessage(formatProvider: System.Globalization.CultureInfo.InvariantCulture));
    }
    [Fact]
    public void ThePoolTheForkFallbackAndTheThreadDoorPass() {
        var result = Analyze(source: """
            namespace Puck.Hosting.Jobs {
                public sealed class Pool {
                    public int Workers { get; } = Math.Max(2, (Environment.ProcessorCount - 3));
                    public void Start() {
                        for (var index = 0; (index < Workers); index++) { new Thread(() => { }).Start(); }
                    }
                    public void Queue() => _ = ThreadPool.UnsafeQueueUserWorkItem(_ => { }, null);
                }
            }
            namespace Puck.Hosting.Jobs.Lanes {
                public static class Lane { public static Thread Start() => Puck.Abstractions.Jobs.HostThreads.Start(() => { }, "lane"); }
            }
            namespace Puck.Hosting.JobsBeside {
                public static class Beside { public static Task Go() => Task.Run(() => { }); }
            }
            """);

        // Only the type beside the pool's namespace, whose name merely begins with it, is held.
        Assert.Single(collection: result.WithId(id: "SCHED001"));
    }
    [Fact]
    public void AMarkedMemberPassesAtAnyDepth() {
        var result = Analyze(source: """
            public sealed class Subject {
                [Puck.OffPool(Puck.OffPoolReason.MachineReading)]
                private static readonly int Processors = Environment.ProcessorCount;
                private readonly Thread m_render;

                [Puck.OffPool(Puck.OffPoolReason.DedicatedThread)]
                public Subject() { m_render = new Thread(() => { }) { IsBackground = true }; }

                [Puck.OffPool(Puck.OffPoolReason.MachineReading)]
                public static string Machine => $"{Environment.ProcessorCount} cpus beside {Processors}";

                [Puck.OffPool(Puck.OffPoolReason.Io)]
                public Task<int> Read() {
                    return Task.Run(async () => {
                        await Task.Yield();
                        return Local();

                        static int Local() {
                            Parallel.Invoke(() => { }, () => { });
                            return 1;
                        }
                    });
                }

                public Thread Render => m_render;
                public Task Unmarked() => Task.Run(() => { });

                public Func<Task> Boot() {
                    Func<Task> start = [Puck.OffPool(Puck.OffPoolReason.Io)] () => Task.Run(() => { });

                    _ = Warm();
                    return start;

                    [Puck.OffPool(Puck.OffPoolReason.DedicatedThread)]
                    static Thread Warm() => new Thread(() => { });
                }
            }
            """);

        var location = result.Single(id: "SCHED001").Location;
        var line = location.SourceTree!.GetText(cancellationToken: TestContext.Current.CancellationToken).Lines[location.GetLineSpan().StartLinePosition.Line].ToString();

        Assert.Contains(expectedSubstring: "Unmarked", actualString: line);
    }
    [Fact]
    public void AProjectNotHeldIsNotReported() =>
        Assert.Empty(collection: Analyze(
            options: ImmutableDictionary<string, string>.Empty,
            source: "public static class Spreader { public static Task Go() => Task.Run(() => { }); }"
        ).WithId(id: "SCHED001"));
}
