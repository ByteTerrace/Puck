namespace Puck.State.Rules;

/// <summary>The readers a rule decides for (<see cref="Rule.Audience"/>), resolved once against the catalog into the
/// fences its evaluations run under (<see cref="ArenaFence"/>), and the compiler's early refusal of a rule whose compiled
/// form already shows it reaching past them.</summary>
/// <remarks>
/// <para>A row audience is one Text row; each binding decides for the readers it lists, as a row declaring
/// <c>readersFrom</c> that row admits them. A family audience pairs with a sweep over a row family: the binding of family
/// index <c>m</c> decides for member <c>m</c>'s readers, so the audience covers every index the sweep binds.</para>
/// <para>The guarantee is the arena's: the evaluator installs the binding's fence before anything is evaluated for it
/// (<see cref="RuleEvaluator"/>), and the arena then serves no row the fence withholds, whichever fact asks. What is
/// judged here is the same judgement (<see cref="ArenaFence.Judge"/>) over the rows the compiled rule names
/// (<see cref="RuleDataflow.CollectDecisions"/>), so an author is told at compile time of every reach the compiled form
/// shows; a reach it does not show stops the binding when it is made.</para>
/// </remarks>
public sealed class RuleAudience {
    private readonly Binding[] m_bindings;

    private RuleAudience(string name, Binding[] bindings) {
        Name = name;
        m_bindings = bindings;
        Every = ArenaFence.Join(fences: [.. bindings.Select(selector: static binding => binding.Fence)], name: name);
    }

    /// <summary>Gets the authored audience: the row or family name the rule declares.</summary>
    public string Name { get; }
    /// <summary>Gets the fence of work every binding rests on: a row is served under it only when every binding's
    /// readers may read it. It is the one fence of a row audience.</summary>
    public ArenaFence Every { get; }

    /// <summary>Returns the fence one binding is evaluated under.</summary>
    /// <param name="member">The family index the binding's own key selects, or a negative number for a binding no
    /// family index names.</param>
    /// <returns>The fence of the readers of that index's member; <see cref="Every"/> for a row audience, and for an
    /// index the audience pairs no member with.</returns>
    public ArenaFence FenceFor(long member) {
        foreach (var binding in m_bindings) {
            if ((binding.Member >= 0) && (binding.Member == member)) {
                return binding.Fence;
            }
        }

        return Every;
    }
    /// <summary>Resolves a rule's audience against the catalog.</summary>
    /// <param name="rule">The authored rule.</param>
    /// <param name="sweep">The row family the rule sweeps, or <see langword="null"/> for any other rule.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The audience, or <see langword="null"/> when the rule declares none.</returns>
    /// <exception cref="RuleException">The audience names no declared Text row, no family, or a family that does not
    /// cover every index the rule's sweep binds (<see cref="RuleRefusal.AudienceUnknown"/>).</exception>
    public static RuleAudience? Resolve(Rule rule, RowFamily? sweep, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: rule);
        ArgumentNullException.ThrowIfNull(argument: context);

        if (rule.Audience is not { } name) {
            return null;
        }

        RuleException Unknown(string why) => new(detail: $"its audience '{name}' {why}", refusal: RuleRefusal.AudienceUnknown, ruleName: rule.Name);
        Binding Readers(int member, int ordinal) {
            var row = (context.FindRowAt(rowOrdinal: ordinal) ?? throw Unknown(why: "names no declared row"));

            if (row.Kind != CellKind.Text) {
                throw Unknown(why: $"names '{row.Name}', a {row.Kind} row; an audience is a Text row listing its readers");
            }

            return new Binding(
                Fence: new ArenaFence(audiences: [new StateVisibility(Readers: [], ReadersFrom: row.Name.Value)], name: row.Name.Value),
                Member: member,
                Row: row
            );
        }

        if ((context.FindRow(name: name) is not null) && context.Catalog.TryResolve(handle: out var handle, lane: StateLane.Document, name: name)) {
            return new RuleAudience(bindings: [Readers(member: -1, ordinal: handle.Ordinal)], name: name);
        }
        if (!CellName.TryParse(candidate: name, name: out var familyName, reason: out _) || !context.Catalog.TryGetFamily(family: out var family, name: familyName)) {
            throw Unknown(why: "names no declared row or family");
        }
        if (sweep is not { } swept) {
            throw Unknown(why: "is a family, which pairs only with a rule sweeping a family (`forEach:` over a family)");
        }

        // One binding class a family index the sweep binds: no other index has a binding to decide for.
        var bindings = new List<Binding>();

        for (var index = 0; (index <= RuleCompiler.FamilySpan(family: swept)); index++) {
            if (!swept.TryGetOrdinal(index: index, ordinal: out _)) {
                continue;
            }
            if (!family.TryGetOrdinal(index: index, ordinal: out var member)) {
                throw Unknown(why: $"has no member at index {index}, which the sweep over '{swept.Name}' binds");
            }
            bindings.Add(item: Readers(member: index, ordinal: member));
        }

        return new RuleAudience(bindings: [.. bindings], name: name);
    }
    /// <summary>Refuses a compiled rule whose compiled form (<see cref="RuleDataflow.CollectDecisions"/>: the rows it
    /// reads and the rows its effects write) names a row its audience's fence withholds. A rule whose bindings share a
    /// firing ceiling (<see cref="CompiledRule.MaxFirings"/>) couples them: whether a later binding fires rests on how
    /// many earlier ones did, so every access is judged against every binding's readers, as every binding then runs
    /// under <see cref="Every"/>.</summary>
    /// <param name="rule">The compiled rule, every branch included.</param>
    /// <param name="context">The compile context.</param>
    /// <exception cref="RuleException">An access reaches past the audience (<see cref="RuleRefusal.ReadsPastAudience"/>).</exception>
    public void Require(CompiledRule rule, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: rule);
        ArgumentNullException.ThrowIfNull(argument: context);

        var reads = new List<CellAccess>();

        RuleDataflow.CollectDecisions(into: reads, rule: rule);
        Require(
            context: context,
            coupled: (rule.MaxFirings > 0),
            reads: reads,
            ruleName: rule.Name,
            through: ((rule.MaxFirings > 0) ? "; its bindings share a firing ceiling (maxFirings), so each binding's firing rests on every binding's reads" : string.Empty)
        );
    }
    /// <summary>Refuses a set of accesses, any one of which can shape a decision the rule makes, that names a row the
    /// audience's fence withholds.</summary>
    /// <param name="reads">The accesses, each carrying the binding scope it is made in (<see cref="CellAccess.Member"/>).</param>
    /// <param name="coupled">Whether every binding rests on every access whatever its scope, as the bindings of one group's
    /// pass, one cursor's steps, or one firing ceiling do.</param>
    /// <param name="ruleName">The rule deciding for the audience.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="through">What carries the accesses to the rule's decisions, appended to a refusal, or empty for the
    /// rule's own.</param>
    /// <exception cref="RuleException">An access reaches past the audience (<see cref="RuleRefusal.ReadsPastAudience"/>).</exception>
    public void Require(IEnumerable<CellAccess> reads, bool coupled, string ruleName, RuleCompileContext context, string through = "") {
        ArgumentNullException.ThrowIfNull(argument: reads);
        ArgumentNullException.ThrowIfNull(argument: context);

        var judged = new HashSet<(int Row, int Member)>();
        Func<int, FenceRow?> declared = ordinal => ((context.FindRowAt(rowOrdinal: ordinal) is { } row)
            ? new FenceRow(CellPolicies: row.DeclaresCellVisibility, Shape: row)
            : null);

        foreach (var read in reads) {
            if (read.RowOrdinal < 0) {
                continue;
            }

            var scope = (coupled ? -1 : read.Member);

            if (!judged.Add(item: (read.RowOrdinal, scope))) {
                continue;
            }
            foreach (var binding in m_bindings) {
                // A row audience's one binding class meets every access; a family index's meets the accesses its
                // bindings make, and an access only an index no binding has makes is never made.
                if (!read.ReachedBy(member: (coupled ? -1 : binding.Member))) {
                    continue;
                }
                if (binding.Fence.Judge(catalog: context.Catalog, declared: declared, rowOrdinal: read.RowOrdinal) is { Verdict: not FenceVerdict.Admitted } refusal) {
                    throw Past(binding: binding, context: context, refusal: in refusal, ruleName: ruleName, through: through);
                }
            }
        }
    }

    // Spells one refused access: the row asked for, the declaration that withheld it and why.
    private static RuleException Past(Binding binding, in FenceJudgement refusal, string ruleName, string through, RuleCompileContext context) {
        string Spell(int ordinal) => (context.FindRowAt(rowOrdinal: ordinal)?.Name.Value ?? $"#{ordinal}");

        var decided = context.FindRowAt(rowOrdinal: refusal.Judged);
        var spelling = (refusal.Relation switch {
            FenceRelation.Zone => $"'{Spell(ordinal: refusal.Row)}', whose tokens lie in '{Spell(ordinal: refusal.Judged)}',",
            FenceRelation.Domain => $"'{Spell(ordinal: refusal.Row)}', which is keyed over '{Spell(ordinal: refusal.Judged)}',",
            FenceRelation.Clock => $"'{Spell(ordinal: refusal.Row)}', whose clock is nested on '{Spell(ordinal: refusal.Judged)}',",
            _ => $"'{Spell(ordinal: refusal.Row)}'",
        });
        var detail = (refusal.Verdict switch {
            FenceVerdict.Undeclared => $"reaches {spelling} a row no declaration names readers for",
            FenceVerdict.CellPolicies => $"reaches {spelling} whose cells may carry visibility of their own, which no declaration shows those readers may read",
            _ => $"reaches {spelling} ({RuleCompiler.DescribeAudience(visibility: decided?.Visibility)}), which withholds from some of them; read and write only rows those readers may read, or name an audience '{Spell(ordinal: refusal.Judged)}' encloses",
        });

        return new RuleException(
            detail: $"it decides for the readers '{binding.Row.Name}' lists and {detail}{through}",
            refusal: RuleRefusal.ReadsPastAudience,
            ruleName: ruleName
        );
    }

    // One class of bindings: the family index they share (-1 for a row audience's every binding), the row listing the
    // readers they decide for, and the fence those readers are served under.
    private readonly record struct Binding(int Member, StateRowDeclaration Row, ArenaFence Fence);
}
