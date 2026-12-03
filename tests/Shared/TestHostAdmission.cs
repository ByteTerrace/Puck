[assembly: Xunit.v3.TestPipelineStartup(typeof(Puck.Testing.TestHostAdmission))]

namespace Puck.Testing;

/// <summary>
/// Admits a suite's process before any law is discovered or run: an apphost run (<see cref="SharedTestHost"/>) and stale
/// binaries (<see cref="BuildMatchesTree"/>) end the process with their exit code and a line on standard error naming why.
/// The refusal runs at the test pipeline's start, after every module initializer has finished, never inside one: an exit
/// from a module initializer runs the process-exit handlers earlier initializers registered while the module is still
/// initializing, and a handler whose work runs on another thread (a <see cref="TemporaryDirectory"/> teardown worker)
/// blocks on that initialization forever, so the refused host hangs idle instead of exiting.
/// </summary>
internal sealed class TestHostAdmission : Xunit.v3.ITestPipelineStartup {
    /// <summary>Ends the process when it may not run the suite; returns otherwise.</summary>
    /// <param name="diagnosticMessageSink">The sink for diagnostic messages, which the refusal does not use.</param>
    /// <returns>A completed task.</returns>
    public ValueTask StartAsync(Xunit.Sdk.IMessageSink diagnosticMessageSink) {
        Refuse(exitCode: SharedTestHost.RefusedExitCode, refusal: SharedTestHost.Refusal());
        Refuse(exitCode: BuildMatchesTree.RefusedExitCode, refusal: BuildMatchesTree.Refusal());
        return ValueTask.CompletedTask;
    }
    /// <summary>Does nothing: admission holds no state.</summary>
    /// <returns>A completed task.</returns>
    public ValueTask StopAsync() => ValueTask.CompletedTask;

    private static void Refuse(int exitCode, string? refusal) {
        if (refusal is null) { return; }
        Console.Error.WriteLine(value: $"Refused: {typeof(TestHostAdmission).Assembly.GetName().Name}: {refusal}");
        Environment.Exit(exitCode: exitCode);
    }
}
