using Puck.Transpiler.Ast;

namespace Puck.Transpiler.Lowering;

/// <summary>Where a compilation's evaluation work went, by the function or template it was spent expanding: each
/// declaration's calls, the work charged while it was expanding (inclusive, what its callees spent included) and the
/// work charged in its own body (self). One compilation's budget fills it (<see cref="DocumentEvaluationBudget.Profile"/>);
/// an instance is not safe for concurrent use.</summary>
public sealed class DocumentEvaluationProfile {
    private readonly Dictionary<SyntaxNode, Totals> m_totals = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly Stack<(Totals Entry, int StartWork, long Callees)> m_open = new();

    /// <summary>Gets or sets the profile every compilation in the process charges, or <see langword="null"/> for none:
    /// a verb sets it around the compiles it reports on.</summary>
    public static DocumentEvaluationProfile? Active { get; set; }

    /// <summary>Gets each declaration's totals, costliest first by inclusive work.</summary>
    public IReadOnlyList<DocumentEvaluationProfileEntry> Entries => [.. m_totals.Values
        .Select(selector: static totals => new DocumentEvaluationProfileEntry(Name: totals.Name, Line: totals.Line, Calls: totals.Calls, Inclusive: totals.Inclusive, Self: totals.Self))
        .OrderByDescending(keySelector: static entry => entry.Inclusive)];

    // Opens one expansion of `declaration` at the budget's work so far.
    internal void Enter(SyntaxNode declaration, string name, int work) {
        if (!m_totals.TryGetValue(key: declaration, value: out var totals)) {
            totals = new Totals(Name: name, Line: declaration.Line);
            m_totals[declaration] = totals;
        }
        totals.Calls++;
        m_open.Push(item: (totals, work, 0L));
    }
    // Closes the innermost open expansion at the budget's work so far. A declaration open twice at once (a template
    // expanding a function it also calls through another) counts its inner span in its inclusive total once more.
    internal void Exit(int work) {
        var (entry, startWork, callees) = m_open.Pop();
        var inclusive = ((long)work - startWork);

        entry.Inclusive += inclusive;
        entry.Self += (inclusive - callees);
        if (m_open.TryPop(result: out var parent)) {
            m_open.Push(item: parent with { Callees = (parent.Callees + inclusive) });
        }
    }

    private sealed class Totals(string Name, int Line) {
        public string Name { get; } = Name;
        public int Line { get; } = Line;
        public long Calls { get; set; }
        public long Inclusive { get; set; }
        public long Self { get; set; }
    }
}

/// <summary>One declaration's share of a compilation's evaluation work (<see cref="DocumentEvaluationProfile"/>).</summary>
/// <param name="Name">The name the first call of it wrote.</param>
/// <param name="Line">The line its declaration starts on, in the source that declares it.</param>
/// <param name="Calls">How many times it was expanded.</param>
/// <param name="Inclusive">The work units charged while it was expanding, its callees' included.</param>
/// <param name="Self">The work units charged in its own body, its callees' excluded.</param>
public sealed record DocumentEvaluationProfileEntry(string Name, int Line, long Calls, long Inclusive, long Self);
