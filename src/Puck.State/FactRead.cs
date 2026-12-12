namespace Puck.State;

/// <summary>One host fact a read schedule depends on: a source the host versions (a body's position, its facts, the
/// live-body roster), read for one scope of it, for the body the evaluation in flight binds to <c>$each</c>, or
/// source-wide. The host names its sources by small integers of its own (<see cref="IStateReader.TryScheduleFact"/>),
/// answers their versions (<see cref="IStateReader.TryFactVersion"/>) and reports which moved
/// (<see cref="IStateReader.DrainFactMoves"/>).</summary>
/// <param name="Source">The host's source number.</param>
/// <param name="Body">The scope: a body index, or another scope number the source defines; <see cref="EachBody"/> for
/// the body bound to <c>$each</c>; <see cref="Whole"/> for the source as a whole.</param>
public readonly record struct FactRead(int Source, int Body) {
    /// <summary>The <see cref="Body"/> of a read made for the body the evaluation in flight binds to <c>$each</c>: a
    /// move the host reports for one body reaches the one binding of a keyed sweep that body is.</summary>
    public const int EachBody = -1;
    /// <summary>The <see cref="Body"/> of a dependency on a whole source, whatever scope of it moves: a reader of it is
    /// reached by every move the host reports for the source, and a move reported with it reaches every reader of the
    /// source.</summary>
    public const int Whole = -2;
}
