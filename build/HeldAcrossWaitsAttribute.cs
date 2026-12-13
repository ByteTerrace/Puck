#nullable enable
namespace Puck;

/// <summary>
/// Marks a lock that is held across waits by design, for a named reason: LOCK001 (<c>LockHoldAnalyzer</c>) lets a wait
/// stand inside a <c>lock</c> statement over the marked field, directly or through calls. Such a lock serialises a span
/// of work that waits (a world's tick under its authority gate, a worker's lifecycle transitions that drain it, a
/// process-wide registration that polls a file lock), and every thread that takes it is one the span may make wait;
/// none of them is the thread the span waits on. LOCK002 still orders it against every other lock.
/// <para>
/// The type is <c>internal</c> and linked into every project as source (see <c>Directory.Build.props</c>): the analyzer
/// matches it by name.
/// </para>
/// </summary>
/// <param name="reason">Why the lock is held across waits, and why no thread the span waits on takes it.</param>
[AttributeUsage(validOn: AttributeTargets.Field | AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
internal sealed class HeldAcrossWaitsAttribute(string reason) : Attribute {
    /// <summary>Gets why the lock is held across waits.</summary>
    public string Reason { get; } = reason;
}
