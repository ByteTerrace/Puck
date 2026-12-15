using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfSpecializationBudgetLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryStartSpecialization")]
    private static extern bool Start<T>(SdfWorldPipelineCatalog catalog, SdfShadeKernels request, BackgroundBuild<T> build,
        Func<int, CancellationToken, Task<T>> start) where T : class;

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ObserveShading")]
    private static extern void Observe(SdfWorldPipelineCatalog catalog, SdfWorldResidency reader);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_SpecializationRoom")]
    private static extern (long Released, int Room) Status(SdfWorldPipelineCatalog catalog);

    [Fact]
    public async Task WhileOneResidencyBakesAnotherCanWarmUpWithoutTakingEveryWorker() {
        using var jobs = new JobPool(new JobWorkers(requested: 5));
        var catalog = SdfTestPipelines.Cache(jobs: jobs);
        var kernels = SdfTestPipelines.Kernels();
        var frame = SdfTestFrames.Of(SdfTestFrames.UnitSphere(), 32);
        using var reader = new SdfWorldResidency(catalog, new FixedFrameSource(frame), kernels, "baking", 32, 32);
        using var dresser = new SdfMeshDresser(reader.MeshPathBake);
        _ = dresser.Dress(frame with { ProgramChanged = true });
        Assert.True(reader.MeshPathBake.StillPending);
        Observe(catalog, reader);

        // Hold the compiler calls as a driver or a tool can, until a bake job runs on the same pool.
        var token = TestContext.Current.CancellationToken;
        using var entered = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var boot = new BackgroundBuild<string>(jobs);
        var next = new BackgroundBuild<string>(jobs);
        var request = new SdfShadeKernels([], kernels);
        Assert.True(Start(catalog, request, boot, async (width, cancellation) => {
            return await jobs.Run(JobClass.Bake, work: hold => {
                entered.Set();
                Assert.True(finish.Wait(TestLiveness.Bound, hold));
                return $"boot-{width}";
            }, cancellationToken: cancellation).Outcome.OnJobs();
        }));
        try {
            Assert.True(entered.Wait(TestLiveness.Bound, token));
            var other = new SdfShadeKernels([], kernels, SdfShadeHlsl.ReadyViewsBinned, SdfShadeVariant.Final);
            Assert.False(Start(catalog, other, next, static (_, _) => Task.FromResult("next")));
            var geometry = jobs.Run(JobClass.Bake, _ => "geometry", token);
            Assert.Equal("geometry", await geometry.Outcome.WaitAsync(TestLiveness.Bound, token));
            Assert.False(boot.IsCompleted);
        } finally {
            finish.Set();
        }
        await boot.Completion!.WaitAsync(TestLiveness.Bound, token);
        Assert.True(boot.TryTake(out var result, out _));
        Assert.Equal("boot-1", result);
        TestLiveness.Until(() => Status(catalog).Released == 1);
        Assert.Equal(1, Status(catalog).Room);
        reader.Dispose();
        Assert.Equal(jobs.WorkerThreads, Status(catalog).Room);
    }

    [Fact]
    public async Task AnEqualOutputWaitsOffPoolAndCanStartAfterTheFirstBuilderIsWithdrawn() {
        using var jobs = new JobPool(new JobWorkers(requested: 5));
        var catalog = SdfTestPipelines.Cache(jobs: jobs);
        var kernels = SdfTestPipelines.Kernels();
        var first = new BackgroundBuild<string>(jobs);
        var second = new BackgroundBuild<string>(jobs);
        var needed = SdfShadeHlsl.ReadyGlass | SdfShadeHlsl.ReadyViewsBinned;
        var boot = new SdfShadeKernels([], kernels, needed);
        var variant = new SdfShadeKernels([], kernels, needed, SdfShadeVariant.Final);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = TestContext.Current.CancellationToken;
        Assert.True(Start(catalog, boot, first, async (width, cancellation) => {
            started.SetResult();
            Assert.Equal(2, width);
            await Task.Delay(Timeout.Infinite, cancellation).OnJobs();
            return "retired";
        }));
        try {
            await started.Task.WaitAsync(TestLiveness.Bound, token);
            Assert.Equal(2, Status(catalog).Room);
            // A view variant has a different request identity, but still compiles exactly the same glass output.
            Assert.False(Start(catalog, variant, second, static (_, _) => Task.FromResult("duplicate")));
            Assert.False(second.IsPending);
        } finally {
            first.CancelAndWait();
        }
        TestLiveness.Until(() => Status(catalog).Room == jobs.WorkerThreads);
        Assert.True(Start(catalog, variant, second, static (_, _) => Task.FromResult("replacement")));
        await second.Completion!.WaitAsync(TestLiveness.Bound, token);
        Assert.True(second.TryTake(out var result, out _));
        Assert.Equal("replacement", result);
        TestLiveness.Until(() => Status(catalog).Released == 2);
    }

    [Fact]
    public async Task CancellingBeforeTheOnlyWorkerStartsAlsoRestoresItsTurn() {
        using var jobs = new JobPool(new JobWorkers(requested: 1));
        var catalog = SdfTestPipelines.Cache(jobs: jobs);
        var token = TestContext.Current.CancellationToken;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocker = jobs.Run(JobClass.Bake, hold => {
            entered.Set();
            return release.Wait(TestLiveness.Bound, hold);
        }, token);
        var ran = false;
        try {
            Assert.True(entered.Wait(TestLiveness.Bound, token));
            var waiting = new BackgroundBuild<string>(jobs);
            Assert.True(Start(catalog, new SdfShadeKernels([], SdfTestPipelines.Kernels()), waiting, (_, _) => {
                ran = true;
                return Task.FromResult("withdrawn");
            }));
            Assert.Equal(0, Status(catalog).Room);
            waiting.CancelAndWait();
        } finally {
            release.Set();
        }
        Assert.True(await blocker.Outcome.WaitAsync(TestLiveness.Bound, token));
        TestLiveness.Until(() => Status(catalog).Released == 1);
        Assert.Equal(1, Status(catalog).Room);
        Assert.False(ran);
    }
}
