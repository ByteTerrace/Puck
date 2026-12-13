using System.Collections.Immutable;
using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>
/// Exercises <see cref="WaitAnalyzer"/>: a project held to the rule is refused every blocking member it reaches
/// outside the door, including through a method group, and its proven-complete task reads and zero-timeout polls pass;
/// a project that does not set the property is not held at all.
/// </summary>
public sealed class WaitAnalyzerTests {
    private const string Door = """
        namespace Puck.Abstractions.Waiting {
            public static class HostWaits {
                public static void Through(System.Threading.ManualResetEventSlim signal) => signal.Wait();
            }
            public interface IWaitSlices {
                bool WaitSlice(System.TimeSpan slice);
            }
        }
        namespace Puck {
            [System.AttributeUsage(System.AttributeTargets.Method)]
            internal sealed class WaitBindingAttribute : System.Attribute { }
        }

        """;

    private static readonly ImmutableDictionary<string, string> Held = ImmutableDictionary<string, string>.Empty.Add(key: WaitAnalyzer.RuleProperty, value: "true");

    private static AnalysisResult Analyze(string source, ImmutableDictionary<string, string>? options = null) {
        var compilation = Harness.Compile(Harness.DefaultAssemblyName, new SourceFile(Name: "Door.cs", Text: Door), new SourceFile(Name: "Subject.cs", Text: source));
        var result = Harness.Analyze(
            analyzer: new WaitAnalyzer(),
            // A compilation that references xUnit is a test assembly, which the rule never holds. Unsafe code lets a
            // subject call through a function pointer, as a Vulkan command table does.
            compilation: compilation
                .WithOptions(options: compilation.Options.WithAllowUnsafe(enabled: true))
                .WithReferences(references: Harness.RuntimeReferences.Where(predicate: static reference => !(reference.Display ?? string.Empty).Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: "xunit"))),
            globalOptions: (options ?? Held)
        );

        Assert.True(condition: result.CompilesCleanly, userMessage: result.CompilerErrorText);
        return result;
    }

    [Fact]
    public void EveryBlockingFamilyOutsideTheDoorIsReported() {
        var result = Analyze(source: """
            public sealed class Subject {
                private readonly object m_gate = new();
                public int Block(Task<int> task, WaitHandle handle, SemaphoreSlim semaphore, Thread thread) {
                    task.Wait();
                    _ = handle.WaitOne(10);
                    semaphore.Wait();
                    thread.Join();
                    Thread.Sleep(1);
                    lock (m_gate) { _ = Monitor.Wait(m_gate); }
                    _ = Task.WaitAny(task);
                    return (task.Result + task.GetAwaiter().GetResult());
                }
            }
            """);

        Assert.Equal(expected: 9, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void LockWaitEntryPointsCannotBypassTheDoor() {
        var result = Analyze(source: """
            namespace Puck.Confinement {
                public sealed class ConfinedDirectory { public void AcquireLock() { } }
                public static class FileLockWait { public static void Acquire() { } }
            }
            namespace Puck.Abstractions {
                public static class FileLock { public static void Acquire() { } }
            }
            public sealed class Subject {
                public void Block(Puck.Confinement.ConfinedDirectory directory) {
                    directory.AcquireLock();
                    Puck.Confinement.FileLockWait.Acquire();
                    Puck.Abstractions.FileLock.Acquire();
                }
            }
            """);

        Assert.Equal(expected: 3, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void ALockPollsOwnBodyPasses() {
        var result = Analyze(source: """
            namespace Puck.Confinement {
                public sealed class ConfinedDirectory {
                    public void AcquireLock(TimeSpan timeout) => FileLockWait.Acquire(timeout);
                }
                public static class FileLockWait {
                    public static void Acquire(TimeSpan delay) => Thread.Sleep(delay);
                }
            }
            public sealed class Subject {
                public void Block() => Puck.Confinement.FileLockWait.Acquire(TimeSpan.FromMilliseconds(1));
            }
            """);

        var diagnostic = result.Single(id: "WAIT001");

        Assert.Contains(expectedSubstring: "FileLockWait.Acquire", actualString: diagnostic.GetMessage(formatProvider: System.Globalization.CultureInfo.InvariantCulture));
    }
    [Fact]
    public void NativeWaitEntryPointsOutsideTheDoorAreReportedUnlessTheyPoll() {
        var result = Analyze(source: """
            namespace Windows.Win32 {
                public static class PInvoke { public static uint WaitForSingleObject(nint hHandle, uint dwMilliseconds) => 0U; }
            }
            public static class Native {
                [System.Runtime.InteropServices.DllImport("kernel32")]
                public static extern uint WaitForMultipleObjects(uint nCount, nint lpHandles, int bWaitAll, uint dwMilliseconds);
                [System.Runtime.InteropServices.DllImport("vulkan-1")]
                public static extern int vkDeviceWaitIdle(nint device);
            }
            public sealed unsafe class Commands {
                public delegate* unmanaged[Cdecl]<nint, uint, nint, uint, ulong, int> WaitForFences;
                public delegate* unmanaged[Cdecl]<nint, nint, ulong, ulong, int> WaitForPresentKhr;
                public delegate* unmanaged[Cdecl]<nint, int> QueueWaitIdle;
            }
            public sealed unsafe class Subject {
                private const ulong Poll = 0UL;
                public void Block(Commands commands, nint handle) {
                    _ = Windows.Win32.PInvoke.WaitForSingleObject(handle, 16U);
                    _ = Native.WaitForMultipleObjects(1U, handle, 0, 16U);
                    _ = Native.vkDeviceWaitIdle(handle);
                    _ = commands.WaitForFences(handle, 1U, handle, 1U, 1000UL);
                    var present = commands.WaitForPresentKhr;
                    _ = present(handle, handle, 1UL, 1000UL);
                    _ = commands.QueueWaitIdle(handle);
                    _ = Windows.Win32.PInvoke.WaitForSingleObject(handle, 0U);
                    _ = commands.WaitForFences(handle, 1U, handle, 1U, Poll);
                }
            }
            """);

        Assert.Equal(expected: 6, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void AnImageAcquireIsAWaitUnlessItPolls() {
        var result = Analyze(source: """
            public static class Native {
                [System.Runtime.InteropServices.DllImport("vulkan-1")]
                public static extern int vkAcquireNextImageKHR(nint device, nint swapchain, ulong timeout, nint semaphore, nint fence, out uint imageIndex);
            }
            public sealed unsafe class Commands {
                public delegate* unmanaged[Cdecl]<nint, nint, ulong, nint, nint, out uint, int> AcquireNextImageKhr;
            }
            public sealed unsafe class Subject {
                public void Acquire(Commands commands, nint handle) {
                    _ = commands.AcquireNextImageKhr(handle, handle, 100_000_000UL, handle, 0, out _);
                    _ = Native.vkAcquireNextImageKHR(handle, handle, 100_000_000UL, handle, 0, out _);
                    var acquire = commands.AcquireNextImageKhr;
                    _ = acquire(handle, handle, 0UL, handle, 0, out _);
                    _ = Native.vkAcquireNextImageKHR(handle, handle, 0UL, handle, 0, out _);
                }
            }
            """);

        Assert.Equal(expected: 2, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void ABindingAndTheSliceContractHoldTheirCallersAndPassInside() {
        var result = Analyze(source: """
            public interface IFenceApi {
                [Puck.WaitBinding]
                int WaitForFence(nint fence, ulong timeout);
            }
            public sealed unsafe class FenceApi : IFenceApi {
                public delegate* unmanaged[Cdecl]<nint, uint, nint, uint, ulong, int> WaitForFences;
                public int WaitForFence(nint fence, ulong timeout) => WaitForFences(fence, 1U, fence, 1U, timeout);
            }
            public struct Slices(IFenceApi api, nint fence) : Puck.Abstractions.Waiting.IWaitSlices {
                public bool WaitSlice(TimeSpan slice) => (api.WaitForFence(fence, (ulong)slice.Ticks) == 0);
            }
            public sealed class Subject {
                public void Block(IFenceApi api, FenceApi concrete, Slices slices) {
                    _ = api.WaitForFence(1, 1000UL);
                    _ = concrete.WaitForFence(1, 1000UL);
                    _ = slices.WaitSlice(TimeSpan.FromMilliseconds(1));
                    _ = api.WaitForFence(1, 0UL);
                    _ = slices.WaitSlice(TimeSpan.Zero);
                }
            }
            """);

        Assert.Equal(expected: 3, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void AMethodGroupBoundToABlockingMemberIsReported() {
        var result = Analyze(source: """
            public sealed class Recovery {
                private readonly Action<TimeSpan> m_sleep;
                public Recovery(Action<TimeSpan>? sleep) { m_sleep = (sleep ?? Thread.Sleep); }
                public void Back() => m_sleep(TimeSpan.FromMilliseconds(250));
            }
            """);

        var diagnostic = result.Single(id: "WAIT001");

        Assert.Contains(expectedSubstring: "Thread.Sleep", actualString: diagnostic.GetMessage(formatProvider: System.Globalization.CultureInfo.InvariantCulture));
    }
    [Fact]
    public void ProvenCompleteReadsAndZeroTimeoutPollsPass() {
        var result = Analyze(source: """
            public sealed class Subject {
                public sealed class Observation { public Task<int>? Pending; }
                public int Read(Task<int> task, Observation observation, WaitHandle handle, SemaphoreSlim semaphore) {
                    var total = 0;
                    if (task.IsCompleted) { total += task.Result; }
                    if (task.IsCompletedSuccessfully && (task.Result > 0)) { total++; }
                    if (observation.Pending is { IsCompleted: true } pending) { total += pending.GetAwaiter().GetResult(); }
                    if (task.IsFaulted) { task.GetAwaiter().GetResult(); }
                    total += (task.IsCompleted ? task.Result : 0);
                    _ = handle.WaitOne(0);
                    _ = semaphore.Wait(TimeSpan.Zero);
                    return total;
                }
            }
            """);

        Assert.Empty(collection: result.WithId(id: "WAIT001"));
    }
    [Fact]
    public void ANegatedOrDisjunctiveTestProvesNothing() {
        var result = Analyze(source: """
            public sealed class Subject {
                public int Read(Task<int> task, bool other) {
                    var total = 0;
                    if (!task.IsCompleted) { total += task.Result; }
                    if (task.IsCompleted || other) { total += task.Result; }
                    if (task.IsCompleted) { } else { total += task.Result; }
                    return total;
                }
            }
            """);

        Assert.Equal(expected: 3, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void AnEarlierExitUnlessCompleteProvesTheReadsAfterIt() {
        var result = Analyze(source: """
            public sealed class Subject {
                public sealed class Request { public Task<int> Completion = Task.FromResult(1); }
                public Request? Pending;
                public int Read(Task<int> task, Task<int>? maybe, Task<int>[] tasks) {
                    var total = 0;
                    if (Pending is not { Completion.IsCompleted: true } pending) { return 0; }
                    total += pending.Completion.GetAwaiter().GetResult();
                    if (!task.IsCompletedSuccessfully || (total < 0)) { throw new InvalidOperationException(); }
                    try { total += task.Result; } finally { total++; }
                    foreach (var each in tasks) {
                        if (each is not { IsCompleted: true } landed) {
                            total--;
                            continue;
                        }
                        total += landed.Result;
                    }
                    if (maybe is { IsCompleted: true }) { total += maybe.Result; }
                    return total;
                }
            }
            """);

        Assert.Empty(collection: result.WithId(id: "WAIT001"));
    }
    [Fact]
    public void AnEarlierIfThatFallsThroughOrDoesNotTestTheTaskProvesNothing() {
        var result = Analyze(source: """
            public sealed class Subject {
                public int Read(Task<int> task, Task<int> other, bool flag) {
                    var total = 0;
                    if (!task.IsCompleted) { total++; }
                    total += task.Result;
                    if (!other.IsCompleted && flag) { return 0; }
                    total += other.Result;
                    if (other is { IsCompleted: true }) { return 1; }
                    return (total + task.GetAwaiter().GetResult());
                }
                public int Later(Task<int> task) {
                    var total = task.Result;
                    if (!task.IsCompleted) { return 0; }
                    return total;
                }
            }
            """);

        Assert.Equal(expected: 4, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void AContinuationReadsItsAntecedentButNoOtherTask() {
        var result = Analyze(source: """
            public sealed class Subject {
                public void Watch(Task<int> task, Task<int> other) {
                    _ = task.ContinueWith(continuationAction: completed => Console.WriteLine(completed.Result));
                    _ = task.ContinueWith(continuationAction: static (completed, state) => Console.WriteLine(completed.GetAwaiter().GetResult()), state: null);
                    _ = task.ContinueWith(continuationAction: landed => Task.Run(() => Console.WriteLine(landed.Result)));
                    _ = task.ContinueWith(continuationAction: completed => Console.WriteLine(other.Result));
                    _ = task.ContinueWith(continuationAction: completed => Console.WriteLine(task.Result));
                }
            }
            """);

        Assert.Equal(expected: 2, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void AToolIsHeldToTheNativeWaitsAlone() {
        var result = Analyze(
            options: ImmutableDictionary<string, string>.Empty.Add(key: WaitAnalyzer.RuleProperty, value: WaitAnalyzer.ToolRule),
            source: """
                namespace Puck.Abstractions {
                    public static class FileLock { public static void Acquire() { } }
                }
                public interface IFenceApi {
                    [Puck.WaitBinding]
                    int WaitForFence(nint fence, ulong timeout);
                }
                public static class Native {
                    [System.Runtime.InteropServices.DllImport("kernel32")]
                    public static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);
                }
                public sealed unsafe class Commands {
                    public delegate* unmanaged[Cdecl]<nint, uint, nint, uint, ulong, int> WaitForFences;
                }
                public sealed unsafe class Tool {
                    private readonly Action<int> m_sleep = Thread.Sleep;
                    public int Run(Task<int> task, Thread thread, IFenceApi api, Commands commands, nint handle, Puck.Abstractions.Waiting.IWaitSlices slices) {
                        task.Wait();
                        thread.Join();
                        Thread.Sleep(1);
                        Puck.Abstractions.FileLock.Acquire();
                        m_sleep(1);
                        _ = Native.WaitForSingleObject(handle, 16U);
                        _ = api.WaitForFence(handle, 1000UL);
                        _ = commands.WaitForFences(handle, 1U, handle, 1U, 1000UL);
                        _ = slices.WaitSlice(TimeSpan.FromMilliseconds(1));
                        return (task.Result + task.GetAwaiter().GetResult());
                    }
                }
                """
        );

        Assert.Equal(expected: 4, actual: result.WithId(id: "WAIT001").Length);
    }
    [Fact]
    public void TheDoorItselfAndAProjectNotHeldAreNotReported() {
        Assert.Empty(collection: Analyze(source: "public static class Empty { }").WithId(id: "WAIT001"));
        Assert.Empty(collection: Analyze(
            options: ImmutableDictionary<string, string>.Empty,
            source: "public static class Sleeper { public static void Nap() => Thread.Sleep(1); }"
        ).WithId(id: "WAIT001"));
    }
}
