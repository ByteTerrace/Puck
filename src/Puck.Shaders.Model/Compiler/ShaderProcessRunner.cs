using Puck.Abstractions;
using System.Diagnostics;

namespace Puck.Shaders;

// Each tool's standard input is closed rather than inherited: a build host speaks to its compiler over that stream, and
// no compile step reads it.
//
// A compile outside a runtime turn (a build's outputs) runs below normal priority: it only needs to finish, and up to a
// processor's worth of tools at the inherited normal class would hold every core above the process's own background
// threads, which a garbage collection then waits for to reach a safe point while they cannot run.
//
// A compile inside a runtime turn (ShaderCompileTurns: a World's shade units, on-demand kernels and reloads) is work a
// frame waits on, and runs at normal priority. Below normal, it ranks under the World's background threads
// (HostThreadClass.Background and Machine: below-normal threads of a normal process), so a cold boot's bake and machines
// starved it to a fraction of a core until the bake ended. The turnstile caps these tools at ShaderCompileTurns.Compiles,
// the processors the driver's translations leave, so they never take every core and the safe-point stall above cannot
// arise.
internal sealed class ShaderProcessRunner : IShaderProcessRunner {
    public Task<ChildProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        ChildProcess.RunAsync(
            arguments: arguments,
            cancellationToken: cancellationToken,
            fileName: fileName,
            input: string.Empty,
            priority: (ShaderCompileTurns.Held ? ProcessPriorityClass.Normal : ProcessPriorityClass.BelowNormal)
        );
}
