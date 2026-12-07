using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Lowering;

/// <summary>One template or module expansion, as the scope its statements lower under carries it. The expansion holds
/// one of <see cref="DocumentEvaluationBudget.DepthLimit"/>'s levels while it runs; a caller that collects the
/// statements and lowers them afterwards re-enters the level through <see cref="DocumentScope.EnterOrigin"/>, so the
/// lowering nests beneath the expansion that produced it.</summary>
/// <param name="label">How the expansion reads in a nesting backtrace.</param>
/// <param name="sourcePath">The source file owning <paramref name="span"/>, or <see langword="null"/> for the root.</param>
/// <param name="span">The calling statement.</param>
internal sealed class ExpansionLevel(string label, string? sourcePath, SourceSpan span) {
    /// <summary>Gets how the expansion reads in a nesting backtrace.</summary>
    public string Label { get; } = label;
    /// <summary>Gets the source file owning <see cref="Span"/>, or <see langword="null"/> for the root.</summary>
    public string? SourcePath { get; } = sourcePath;
    /// <summary>Gets the calling statement.</summary>
    public SourceSpan Span { get; } = span;

    /// <summary>Gets or sets whether the level is entered at this moment, so a re-entry beneath a holder does not count
    /// it twice.</summary>
    public bool Held { get; set; }
}
