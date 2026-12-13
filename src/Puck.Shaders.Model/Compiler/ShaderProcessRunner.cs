using Puck.Abstractions;
using System.Diagnostics;

namespace Puck.Shaders;

// Each tool's standard input is closed rather than inherited: a build host speaks to its compiler over that stream, and
// no compile step reads it.
//
// A compile a job pool's worker runs (ShaderCompiler.CompileAsync and CompileOutputAsync, each a Bake job that holds its
// worker while its tool runs: a World's shade units, on-demand kernels and reloads, and a build's outputs) runs its tools
// at normal priority. Below normal, it ranks under the World's background threads (HostThreadClass.Background and
// Machine: below-normal threads of a normal process), so a cold boot's bake and machines starved it to a fraction of a
// core until the bake ended. The pool's workers bound these tools: never more at once than the processors the frame
// thread, the step thread and the audio render thread leave, and fewer while the frame needs its workers, so they never
// take every core and a garbage collection never waits for threads they starve to reach a safe point.
//
// A compile on a thread no pool runs (a tool's synchronous compile) runs below normal priority: it only needs to finish,
// and nothing bounds how many such threads hold a tool at once.
internal sealed class ShaderProcessRunner : IShaderProcessRunner {
    public Task<ChildProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        ChildProcess.RunAsync(
            arguments: arguments,
            cancellationToken: cancellationToken,
            fileName: fileName,
            input: string.Empty,
            priority: (ShaderCompiler.OnPoolTurn ? ProcessPriorityClass.Normal : ProcessPriorityClass.BelowNormal)
        );
}
