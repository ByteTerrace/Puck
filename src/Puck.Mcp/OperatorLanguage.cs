namespace Puck.Mcp;

/// <summary>The checkout's language services the local Operator offers (<c>puck_compile</c>, <c>puck_library</c>),
/// run by the checkout's own compiler. The CLI that hosts the adapter supplies them, as it supplies
/// <see cref="OperatorWorldLaunch"/>: Puck.Mcp references no compiler, and the compile session they reach lives as
/// long as the adapter's worker, so a source checked again reuses every parse, composition and evaluation that still
/// stands.</summary>
/// <param name="Check">Checks the world source the first argument names (relative to the adapter's checkout, or a full
/// path), validating every root it emits when the second is <see langword="true"/>. Calls arrive one at a time.</param>
/// <param name="Search">Finds the standard library's declarations every term of the first argument names, at most the
/// second argument's count of them, best first.</param>
public sealed record OperatorLanguage(Func<string, bool, OperatorCompileAnswer> Check, Func<string, int, OperatorLibraryAnswer> Search);

/// <summary>One <c>puck_compile</c> answer.</summary>
/// <param name="Success">Whether the source compiled and every root it emits validated with no error.</param>
/// <param name="Diagnostics">The findings, acknowledged warnings removed.</param>
/// <param name="Documents">The document names the source emits; none for a module library.</param>
/// <param name="EvaluationWork">The compile's evaluation work, in the budget's units.</param>
/// <param name="Refusal">Why the source was not checked at all, or <see langword="null"/> when it was.</param>
public sealed record OperatorCompileAnswer(bool Success, IReadOnlyList<OperatorDiagnostic> Diagnostics, IReadOnlyList<string> Documents, long EvaluationWork, string? Refusal);

/// <summary>One finding of a <c>puck_compile</c> check, located in its source.</summary>
/// <param name="Code">The diagnostic code, such as <c>PUCK030</c>.</param>
/// <param name="Severity">The severity, lower-case: <c>error</c>, <c>warning</c> or <c>info</c>.</param>
/// <param name="Message">What is wrong and what to write instead.</param>
/// <param name="Path">The source the finding is in, forward-slashed, or <see langword="null"/> for none.</param>
/// <param name="Line">The one-based line, or 0 for a finding about the whole document.</param>
/// <param name="Column">The one-based column, or 0 with a line of 0.</param>
public sealed record OperatorDiagnostic(string Code, string Severity, string Message, string? Path, int Line, int Column);

/// <summary>One <c>puck_library</c> answer.</summary>
/// <param name="Matches">The declarations found, best first.</param>
/// <param name="Searched">How many declarations the library holds.</param>
public sealed record OperatorLibraryAnswer(IReadOnlyList<OperatorLibraryMatch> Matches, int Searched);

/// <summary>One declaration <c>puck_library</c> found.</summary>
/// <param name="Kind">The declaration's kind: <c>template</c>, <c>function</c> or <c>let</c>.</param>
/// <param name="Signature">Its call spelling with each parameter's default.</param>
/// <param name="Summary">The comment above it.</param>
/// <param name="Path">The source it stands in, forward-slashed.</param>
/// <param name="Line">Its one-based line.</param>
public sealed record OperatorLibraryMatch(string Kind, string Signature, string Summary, string Path, int Line);
