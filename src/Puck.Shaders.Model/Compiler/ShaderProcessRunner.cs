using Puck.Abstractions;

namespace Puck.Shaders;

// Each tool's standard input is closed rather than inherited: a build host speaks to its compiler over that stream, and
// no compile step reads it. Each tool runs below normal priority: a compile is work that only needs to finish (a World's
// specializations, a build's outputs), and up to a processor's worth of them at the inherited normal class would hold
// every core above the process's own background threads (HostThreadClass.Background, the mesh bake's workers), which a
// garbage collection then waits for to reach a safe point while they cannot run.
internal sealed class ShaderProcessRunner : IShaderProcessRunner {
    public Task<ChildProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        ChildProcess.RunAsync(
            arguments: arguments,
            cancellationToken: cancellationToken,
            fileName: fileName,
            input: string.Empty,
            priority: System.Diagnostics.ProcessPriorityClass.BelowNormal
        );
}
