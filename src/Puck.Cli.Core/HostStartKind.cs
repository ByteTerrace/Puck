namespace Puck.Cli;

/// <summary>What a start is, which sets how much commit it is expected to peak at: the host admission
/// (<c>HostAdmission</c>) admits a start only when the commit headroom covers that peak
/// (<c>HostLoadThresholds.DefaultPeakGb</c>) and what the starts it already admitted still have to grow. The kind comes
/// from the caller for a start it names and from the running process's own arguments for one already running
/// (<c>HostProcesses.RunningStart</c>).</summary>
public enum HostStartKind {
    /// <summary>An ordinary step (a build, a verb that boots no World): its peak is small, and the host does not track it
    /// once it runs.</summary>
    Step,
    /// <summary>A World booted headless (<c>--headless true</c>, or a test batch's single scenarios).</summary>
    HeadlessWorld,
    /// <summary>A World that opens a window and a GPU device.</summary>
    WindowedWorld,
    /// <summary>A heavy test suite (<c>HostProcesses.IsHeavyTestAssembly</c>) or the machine's one heavy lease.</summary>
    HeavySuite,
    /// <summary>A World worker running a test batch, the shape every replica of <c>puck test --reproduce</c> and
    /// <c>--workers</c> takes.</summary>
    ReproduceReplica,
    /// <summary>A verb that bakes or audits meshes offline in its own process (<c>mesh audit</c>, <c>mesh preview</c>,
    /// <c>mesh scene</c>): it is admitted under the heavy lease, and no test suite's peak stands in for its own.</summary>
    OfflineBake,
    /// <summary>The browser engine's ahead-of-time publish (<c>puck official engine</c>, or a command under
    /// <c>puck lease heavy --kind EnginePublish</c>): Mono's ahead-of-time compiler, Emscripten's link and
    /// <c>wasm-opt</c>, which holds the whole linked module at once. It is admitted under the heavy lease and measured by
    /// its whole process tree, apart from every heavy suite.</summary>
    EnginePublish,
}
