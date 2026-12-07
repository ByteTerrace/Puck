namespace Puck.Abstractions.Gpu;

/// <summary>Live floating-point rows and their change journal, read together under one scope.</summary>
public interface IGpuFloatRows {
    /// <summary>Enters the scope that keeps values and their journal endpoint stable while a reader copies them.</summary>
    /// <returns>The scope to dispose after reading.</returns>
    Lock.Scope EnterRead();

    /// <summary>Gets one float per row under the read scope.</summary>
    ReadOnlySpan<float> Values { get; }
    /// <summary>Gets the latest revision under the read scope.</summary>
    long Revision { get; }
    /// <summary>Gets the journal through <see cref="Revision"/> under the read scope.</summary>
    GpuRowChanges Changes { get; }
}
