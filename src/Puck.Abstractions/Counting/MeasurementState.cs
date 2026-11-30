namespace Puck.Abstractions.Counting;

/// <summary>
/// Whether what a reading measures is at rest: the one answer every instrument that stamps a reading shares, so a lane
/// never compares a reading taken while a bake, a lighting settle, a history fill, a shader specialization or a lowered
/// GPU clock was still moving with one taken after. The host that knows what moves registers one; an instrument reads
/// it when it prints, never when it records, and names the reading's window beside it.
/// </summary>
public interface IMeasurementState {
    /// <summary>Returns what is still moving, or <see langword="null"/> when nothing is. It builds a string, so an
    /// instrument reads it only when it prints.</summary>
    /// <returns>The parts still moving, separated by <c>; </c>, or <see langword="null"/>.</returns>
    string? PartialReason();
}

/// <summary>Spells a reading's settled state.</summary>
public static class MeasurementState {
    /// <summary>The stamp of a reading taken at rest.</summary>
    public const string Settled = "settled";
    /// <summary>The stamp of a reading from a host that registers nothing to ask.</summary>
    public const string Unknown = "settled=unknown";

    /// <summary>Returns the stamp a reading carries: <c>settled</c>, or <c>partial(&lt;what is still moving&gt;)</c>,
    /// or <see cref="Unknown"/> for a host that registers no <see cref="IMeasurementState"/>.</summary>
    /// <param name="state">The host's answer, or <see langword="null"/>.</param>
    /// <returns>The stamp.</returns>
    public static string Stamp(IMeasurementState? state) => ((state is null)
        ? Unknown
        : ((state.PartialReason() is { Length: > 0 } reason) ? $"partial({reason})" : Settled));
}
