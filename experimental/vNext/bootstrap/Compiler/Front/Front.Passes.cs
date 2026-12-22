namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary>Runs the passes of a job. Returns true, and does nothing, for a seed from before them.</summary>
    internal static bool Passed(Rows.Passing* job) {
        if (made.Value.Passes == 0) return true;
        if (job != null && ((delegate* unmanaged<Rows.Passing*, nint, byte>)made.Value.Passes)(job, made.Value.System) == 0) throw new InvalidOperationException("the system gave no memory for the passes over a function");
        return false;
    }
}
