namespace Puck.Cli.Analysis;

/// <summary>How much of a checkout a service holds ready.</summary>
public enum CodeServiceHolding {
    /// <summary>Each project's facts, the texts and what generators made. A question parses and compiles what it needs.</summary>
    Facts,
    /// <summary>The parsed sources as well. A question compiles what it needs.</summary>
    Parsed,
    /// <summary>The compiled projects as well.</summary>
    Compiled,
}

/// <summary>What a service does next about its own life.</summary>
public enum CodeServiceStep {
    /// <summary>Goes on as it is.</summary>
    Stay,
    /// <summary>Lets go of the compiled projects, and serves on.</summary>
    Trim,
    /// <summary>Lets go of everything but the facts, and serves on.</summary>
    Release,
    /// <summary>Ends.</summary>
    Exit,
}

/// <summary>What a service knows when it decides.</summary>
/// <param name="Idle">How long no question has been asked or answered.</param>
/// <param name="Holding">What it holds ready.</param>
/// <param name="Held">The bytes its heap holds.</param>
/// <param name="Limit">The bytes it may hold between questions.</param>
/// <param name="Strained">Whether the machine is short of memory.</param>
/// <param name="Wanted">Whether the checkout is still there and still names this service as its own.</param>
public readonly record struct CodeServiceCondition(TimeSpan Idle, CodeServiceHolding Holding, long Held, long Limit, bool Strained, bool Wanted);

/// <summary>When a service lets go and when it ends. It is never needed, so it yields early: to the machine, to a newer
/// service, and to nobody asking.</summary>
public static class CodeServiceLifetime {
    /// <summary>How long it keeps the projects compiled for another question. Compiling them again from the parsed sources
    /// takes a moment, and they are most of what it holds.</summary>
    public static readonly TimeSpan Cooling = TimeSpan.FromMinutes(minutes: 2);
    /// <summary>How long it waits for another question.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(minutes: 15);
    /// <summary>How long it waits while the machine is short of memory.</summary>
    public static readonly TimeSpan StrainedPatience = TimeSpan.FromMinutes(minutes: 1);

    /// <summary>Decides. A service in the middle of a question has no idle time and only ever stays.</summary>
    /// <param name="condition">What it knows.</param>
    /// <returns>The step.</returns>
    public static CodeServiceStep Next(CodeServiceCondition condition) => condition switch {
        { Idle.Ticks: <= 0 } => CodeServiceStep.Stay,
        { Wanted: false } => CodeServiceStep.Exit,
        { Strained: true } when (condition.Idle >= StrainedPatience) => CodeServiceStep.Exit,
        _ when (condition.Idle >= Patience) => CodeServiceStep.Exit,
        { Holding: CodeServiceHolding.Facts } => CodeServiceStep.Stay,
        { Strained: true } => CodeServiceStep.Release,
        { Holding: CodeServiceHolding.Compiled } when ((condition.Held > condition.Limit) || (condition.Idle >= Cooling)) => CodeServiceStep.Trim,
        { Holding: CodeServiceHolding.Parsed } when (condition.Held > condition.Limit) => CodeServiceStep.Release,
        _ => CodeServiceStep.Stay,
    };
    /// <summary>The memory a service may hold between questions: a share of what the machine could spare for it, so that
    /// services of several checkouts, each judging what the others left, together leave most of it alone.</summary>
    /// <param name="free">The machine's free memory in bytes, or what is left of this process's share of it.</param>
    /// <param name="held">The bytes the service holds now.</param>
    public static long LimitOf(long free, long held) => ((free + held) / 4);
    /// <summary>Whether to compile the rest of a checkout's projects before anyone asks about them: not when the machine is
    /// short of memory, nor when what it came to last time would only be let go of again.</summary>
    /// <param name="strained">Whether the machine is short of memory.</param>
    /// <param name="limit">The bytes the service may hold between questions.</param>
    /// <param name="warm">The bytes it held the last time everything was compiled, or 0.</param>
    public static bool MayWarm(bool strained, long limit, long warm) => (!strained && (warm <= limit));
}
