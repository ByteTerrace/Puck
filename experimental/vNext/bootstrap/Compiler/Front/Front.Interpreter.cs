using System.Collections.Concurrent;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary>Arenas of modules that ran, for the next ones.</summary>
    static readonly ConcurrentBag<nint> ran = [];

    /// <summary>A <c>Front.Running</c> of its own, until <see cref="Ran"/>.</summary>
    internal static nint Running() {
        if (ran.TryTake(out var one)) return one;
        if (Entered("running") == 0) throw Older("interpreter.puck");
        return ((delegate* unmanaged<nint, nint>)Entered("running"))(made.Value.System) is not 0 and var at ? at : throw new InvalidOperationException("the system gave no memory for a module that runs");
    }

    /// <summary>Whether the seed has the function <paramref name="entry"/> of <c>Front</c>.</summary>
    internal static bool Has(string entry) => Entered(entry) != 0;
    internal static void Ran(nint running) => ran.Add(running);
    internal static bool Ready(nint running) => ((delegate* unmanaged<nint, byte>)Entered("ready"))(running) != 0;
    /// <summary>Has a function of <c>Front</c> that takes a number work on a <c>Front.Running</c>.</summary>
    internal static nint Entered(string entry, nint running, uint number) => ((delegate* unmanaged<nint, uint, nint>)Entered(entry))(running, number);
    internal static nint Peeked(nint running, ulong at, ulong count) => ((delegate* unmanaged<nint, ulong, ulong, nint>)Entered("peek"))(running, at, count);
}
