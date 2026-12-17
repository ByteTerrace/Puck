namespace Puck.Cli.Analysis;

/// <summary>What a service does next about its own life.</summary>
public enum CodeServiceStep {
    /// <summary>Goes on as it is.</summary>
    Stay,
    /// <summary>Lets go of what it compiled, and serves on.</summary>
    Release,
    /// <summary>Ends.</summary>
    Exit,
}

/// <summary>What a service knows when it decides.</summary>
/// <param name="Idle">How long no question has been asked or answered.</param>
/// <param name="Held">The bytes its heap holds.</param>
/// <param name="Limit">The bytes it may hold between questions.</param>
/// <param name="Strained">Whether the machine is short of memory.</param>
/// <param name="Wanted">Whether the checkout is still there and still names this service as its own.</param>
public readonly record struct CodeServiceCondition(TimeSpan Idle, long Held, long Limit, bool Strained, bool Wanted);

/// <summary>When a service lets go and when it ends. It is never needed, so it yields early: to the machine, to a newer
/// service, and to nobody asking.</summary>
public static class CodeServiceLifetime {
    /// <summary>How long it waits for another question.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(minutes: 15);
    /// <summary>How long it waits while the machine is short of memory.</summary>
    public static readonly TimeSpan StrainedPatience = TimeSpan.FromMinutes(minutes: 1);

    /// <summary>Decides. A service in the middle of a question has no idle time and only ever stays.</summary>
    public static CodeServiceStep Next(CodeServiceCondition condition) => condition switch {
        { Idle.Ticks: <= 0 } => CodeServiceStep.Stay,
        { Wanted: false } => CodeServiceStep.Exit,
        { Strained: true } when (condition.Idle >= StrainedPatience) => CodeServiceStep.Exit,
        _ when (condition.Idle >= Patience) => CodeServiceStep.Exit,
        _ when (condition.Held > condition.Limit) => CodeServiceStep.Release,
        _ => CodeServiceStep.Stay,
    };
    /// <summary>The memory a service may hold between questions: a share of what the machine could spare for it, so that
    /// services of several checkouts, each judging what the others left, together leave most of it alone.</summary>
    /// <param name="free">The machine's free memory in bytes, or what is left of this process's share of it.</param>
    /// <param name="held">The bytes the service holds now.</param>
    public static long LimitOf(long free, long held) => ((free + held) / 4);
}
