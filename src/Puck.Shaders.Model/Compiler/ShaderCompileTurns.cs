namespace Puck.Shaders;

/// <summary>The shared runtime compile turnstile. Reloads and authored specializations compete for the same processor
/// budget; callers order a batch by its plans' recorded durations before requesting turns.</summary>
public static class ShaderCompileTurns {
    /// <summary>Gets the most pipelines a driver translates at once (the pass-pipeline cache's build concurrency): one
    /// fewer than the machine's processors, from one to four, so the thread that pumps frames keeps a processor.</summary>
    public static int Translations { get; } = Math.Clamp(
        max: 4,
        min: 1,
        value: (Environment.ProcessorCount - 1)
    );
    /// <summary>Gets the most compiler tools that run at once: the processors the driver's translations leave, at least one.
    /// A cold boot compiles while the driver translates, and a compiler that takes a translation's processor delays the
    /// pipelines the first frame waits on.</summary>
    public static int Compiles { get; } = Math.Max(
        val1: 1,
        val2: (Environment.ProcessorCount - Translations)
    );

    private static readonly SemaphoreSlim Turns = new(Compiles, Compiles);
    private static readonly AsyncLocal<bool> Turn = new();

    /// <summary>Gets whether the calling flow holds a turn: a runtime compile that a frame waits on, of which at most
    /// <see cref="Compiles"/> run at once.</summary>
    public static bool Held => Turn.Value;

    /// <summary>Compiles one plan while holding a shared turn, releasing it on every outcome.</summary>
    public static async Task<ShaderOutputResult> CompileAsync(ShaderCompiler compiler, ShaderOutputPlan plan, CancellationToken cancellationToken) {
        await Turns.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            Turn.Value = true;
            return await compiler.CompileOutputAsync(plan, cancellationToken).ConfigureAwait(false);
        } finally { Turns.Release(); }
    }
}
