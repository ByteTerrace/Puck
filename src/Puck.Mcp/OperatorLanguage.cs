namespace Puck.Mcp;

/// <summary>The checkout's language services the local Operator offers (<c>puck_compile</c>, <c>puck_library</c>,
/// <c>puck_test</c>), run by the checkout's own compiler and World. The CLI that hosts the adapter supplies them, as it
/// supplies <see cref="OperatorWorldLaunch"/>: Puck.Mcp references no compiler, and the compile session and test
/// workers they reach live as long as the adapter's worker, so a source checked or tested again reuses every parse,
/// composition and evaluation that still stands.</summary>
/// <param name="Check">Checks the world source the first argument names (relative to the adapter's checkout, or a full
/// path), validating every root it emits when the second is <see langword="true"/>. Calls arrive one at a time.</param>
/// <param name="Search">Finds the standard library's declarations every term of the first argument names, at most the
/// second argument's count of them, best first.</param>
/// <param name="Test">Runs <c>puck test</c> over the request's test worlds, each batch in a fresh worker as the CLI
/// runs it. Calls arrive one at a time.</param>
public sealed record OperatorLanguage(Func<string, bool, OperatorCompileAnswer> Check, Func<string, int, OperatorLibraryAnswer> Search, Func<OperatorTestRequest, OperatorTestAnswer> Test);

/// <summary>One <c>puck_test</c> request.</summary>
/// <param name="Source">The test world, or the directory holding test worlds, relative to the adapter's checkout or a
/// full path inside it.</param>
/// <param name="Filters">The <c>--filter</c> globs over world names; empty for every world.</param>
/// <param name="Reproduce">Whether recorded input must reproduce every authority (<c>--reproduce</c>).</param>
/// <param name="Jobs">The most workers run at once.</param>
public sealed record OperatorTestRequest(string Source, IReadOnlyList<string> Filters, bool Reproduce, int Jobs);

/// <summary>One <c>puck_test</c> answer.</summary>
/// <param name="ExitCode">The verb's exit code: 0 pass, 1 fail, 2 refused.</param>
/// <param name="Transcript">What the verb printed, its verdict lines and refusals included.</param>
/// <param name="Refusal">Why the request was not run at all, or <see langword="null"/> when it was.</param>
public sealed record OperatorTestAnswer(int ExitCode, string Transcript, string? Refusal);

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
/// <param name="Unparsed">The sources that did not parse, whose declarations went unsearched; a non-empty list makes the
/// answer an error, since no answer that missed them is whole.</param>
public sealed record OperatorLibraryAnswer(IReadOnlyList<OperatorLibraryMatch> Matches, int Searched, IReadOnlyList<string> Unparsed);

/// <summary>One declaration <c>puck_library</c> found.</summary>
/// <param name="Kind">The declaration's kind: <c>template</c>, <c>function</c> or <c>let</c>.</param>
/// <param name="Signature">Its call spelling with each parameter's default.</param>
/// <param name="Summary">The comment above it.</param>
/// <param name="Path">The source it stands in, forward-slashed.</param>
/// <param name="Line">Its one-based line.</param>
public sealed record OperatorLibraryMatch(string Kind, string Signature, string Summary, string Path, int Line);
