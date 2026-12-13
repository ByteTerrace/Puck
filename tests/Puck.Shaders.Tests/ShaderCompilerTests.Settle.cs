using Puck.Abstractions.Waiting;
using Puck.Hosting.Jobs;
using Puck.Testing;

namespace Puck.Shaders.Tests;

/// <summary>
/// A compile on the host's pool holds its worker while its tool runs, so the pool's settlement at shutdown, which waits
/// for the units still running, kills the tool through the token the compile's unit was handed rather than wait for it to
/// finish: a World quit while its shade units still compiled waited out every running tool before it let the render root
/// go.
/// </summary>
public sealed partial class ShaderCompilerTests {
    [Fact]
    public async Task Settling_the_pool_kills_a_compile_whose_tool_runs() {
        using var fixture = new Fixture();
        // The caller's token, cancelled only once the law is done, so a settlement that never reached the tool still lets
        // it end and the pool go.
        using var caller = new CancellationTokenSource();
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));
        var runner = new FakeRunner { Block = true };
        var compiler = new ShaderCompiler(fixture.Path, runner) { Jobs = pool };

        try {
            var compile = compiler.CompileAsync(
                cancellationToken: caller.Token,
                descriptor: new ShaderCompilationRequest(
                    name: "settled",
                    stages: [new ShaderStageSource(ShaderStage.Compute, "settled.hlsl", "[numthreads(8,8,1)] void main() { }")]
                )
            );

            await runner.Started.Task.WaitAsync(timeout: TestLiveness.Bound, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(condition: pool.Settle(deadline: WaitDeadline.In(budget: WaitDeadline.SynchronousBudget)), userMessage: "The settlement waited out a running compile's tool.");
            Assert.True(condition: compile.IsCompleted, userMessage: "The settled compile's outcome has not completed.");
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(testCode: () => compile);
            Assert.False(condition: caller.IsCancellationRequested);
        } finally {
            caller.Cancel();
        }
    }
}
