namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary>Runs the passes of a job. Returns true, and does nothing, for a seed from before them.</summary>
    internal static bool Passed(Rows.Passing* job) {
        if (Entered("passes") == 0) return true;
        if (job != null && ((delegate* unmanaged<Rows.Passing*, nint, byte>)Entered("passes"))(job, made.Value.System) == 0) throw new InvalidOperationException("the system gave no memory for the passes over a function");
        return false;
    }

    /// <summary>Has <paramref name="entry"/> work on the tables of a module. Returns whether it did, or else <see cref="Rows.Modular.Text"/> says why.</summary>
    internal static bool Modular(string entry, Rows.Modular* job) =>
        Entered(entry) is not 0 and var at ? ((delegate* unmanaged<Rows.Modular*, nint, long>)at)(job, made.Value.System) == 0 : throw Older("verifier.puck");
}
