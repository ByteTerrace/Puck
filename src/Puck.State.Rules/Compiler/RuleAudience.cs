namespace Puck.State.Rules;

/// <summary>The readers a rule decides for (<see cref="Rule.Audience"/>), resolved once against the catalog, and the one
/// judgement every read that can shape the rule's decisions meets: a binding reads nothing withheld from a reader of the
/// audience it decides for.</summary>
/// <remarks>
/// <para>A row audience is one Text row; each binding decides for the readers it lists, as a row declaring
/// <c>readersFrom</c> that row admits them. A family audience pairs with a sweep over a row family: the binding of family
/// index <c>m</c> decides for member <c>m</c>'s readers, so the audience covers every index the sweep binds.</para>
/// <para>The reads judged carry their own binding scope (<see cref="CellAccess.Member"/>): a read only the bindings of one
/// index make is judged against that index's readers, any other against every binding's. Each read row is judged by its
/// declared policy, and so is every ordered zone containing its tokens, which decides who may see where a token lies. A
/// paced row's generated walk row is judged as the paced row it serves: the walk is consulted only while its stamp names
/// the inputs the firing reads now, which are judged themselves. Cell policies are values a command changes without a
/// recompile, so a row or containing zone whose cells may carry one is refused: no declaration shows the audience may
/// read it, and a check at the firing would itself tell the audience that a withheld cell is there.</para>
/// </remarks>
public sealed class RuleAudience {
    private readonly Binding[] m_bindings;

    private RuleAudience(string name, Binding[] bindings) {
        Name = name;
        m_bindings = bindings;
    }

    /// <summary>Gets the authored audience: the row or family name the rule declares.</summary>
    public string Name { get; }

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

            return new Binding(Member: member, Policy: new StateVisibility(Readers: [], ReadersFrom: row.Name.Value), Row: row);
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
    /// <summary>Refuses a compiled rule whose decisions (<see cref="RuleDataflow.CollectDecisions"/>: its reads and the rows
    /// its effects' write doors consult) reach past its audience. A rule whose bindings share a firing ceiling
    /// (<see cref="CompiledRule.MaxFirings"/>) couples them: whether a later binding fires rests on how many earlier ones
    /// did, so every read is judged against every binding's readers.</summary>
    /// <param name="rule">The compiled rule, every branch included.</param>
    /// <param name="context">The compile context.</param>
    /// <exception cref="RuleException">A read reaches past the audience (<see cref="RuleRefusal.ReadsPastAudience"/>).</exception>
    public void Require(CompiledRule rule, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: rule);
        ArgumentNullException.ThrowIfNull(argument: context);

        var reads = new List<CellAccess>();

        RuleDataflow.CollectDecisions(catalog: context.Catalog, into: reads, rule: rule);
        Require(
            context: context,
            coupled: (rule.MaxFirings > 0),
            reads: reads,
            ruleName: rule.Name,
            through: ((rule.MaxFirings > 0) ? "; its bindings share a firing ceiling (maxFirings), so each binding's firing rests on every binding's reads" : string.Empty)
        );
    }
    /// <summary>Refuses a read set, any one of which can shape a decision the rule makes, that reaches past the
    /// audience.</summary>
    /// <param name="reads">The reads, each carrying the binding scope it is made in (<see cref="CellAccess.Member"/>).</param>
    /// <param name="coupled">Whether every binding rests on every read whatever its scope, as the bindings of one group's
    /// pass, one cursor's steps, or one firing ceiling do.</param>
    /// <param name="ruleName">The rule deciding for the audience.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="through">What carries the reads to the rule's decisions, appended to a refusal, or empty for the rule's
    /// own reads.</param>
    /// <exception cref="RuleException">A read reaches past the audience (<see cref="RuleRefusal.ReadsPastAudience"/>).</exception>
    public void Require(IEnumerable<CellAccess> reads, bool coupled, string ruleName, RuleCompileContext context, string through = "") {
        ArgumentNullException.ThrowIfNull(argument: reads);
        ArgumentNullException.ThrowIfNull(argument: context);

        var judged = new HashSet<(int Row, int Member)>();

        foreach (var read in reads) {
            if (read.RowOrdinal < 0) {
                continue;
            }

            var scope = (coupled ? -1 : read.Member);

            if (!judged.Add(item: (read.RowOrdinal, scope))) {
                continue;
            }
            foreach (var binding in m_bindings) {
                // A row audience's one binding class meets every read; a family index's meets the reads its bindings
                // make, and a read only an index no binding has makes is never made.
                if (!read.ReachedBy(member: (coupled ? -1 : binding.Member))) {
                    continue;
                }

                Judge(binding: binding, context: context, read: read.RowOrdinal, ruleName: ruleName, through: through, zone: -1);
                foreach (var zone in context.Catalog.ContainingZones(rowOrdinal: read.RowOrdinal)) {
                    if (zone != read.RowOrdinal) {
                        Judge(binding: binding, context: context, read: read.RowOrdinal, ruleName: ruleName, through: through, zone: zone);
                    }
                }
            }
        }
    }

    // Refuses one read row, or one ordered zone containing its tokens, whose declared policy does not show the binding's
    // readers may read it.
    private void Judge(Binding binding, int read, int zone, string ruleName, string through, RuleCompileContext context) {
        var row = Declared(context: context, ordinal: read);
        var judged = ((zone < 0) ? row : Declared(context: context, ordinal: zone));
        var spelling = ((zone < 0) ? $"'{Spell(row: row, ordinal: read)}'" : $"'{Spell(row: row, ordinal: read)}', whose tokens lie in '{Spell(row: judged, ordinal: zone)}',");

        if (judged is null) {
            throw Past(detail: $"reads {spelling} a row no declaration names readers for");
        }
        if (judged.DeclaresCellVisibility) {
            throw Past(detail: $"reads {spelling} whose cells may carry visibility of their own, which no declaration shows those readers may read");
        }
        if (!StateVisibility.Encloses(audience: binding.Policy, policy: judged.Visibility)) {
            throw Past(detail: $"reads {spelling} ({RuleCompiler.DescribeAudience(visibility: judged.Visibility)}), which withholds from some of them; read only rows those readers may read, or name an audience '{judged.Name}' encloses");
        }

        RuleException Past(string detail) => new(
            detail: $"it decides for the readers '{binding.Row.Name}' lists and {detail}{through}",
            refusal: RuleRefusal.ReadsPastAudience,
            ruleName: ruleName
        );
    }
    // The declaration a read row is judged by: its own, or for a paced row's generated walk row the paced row's.
    private static StateRowDeclaration? Declared(RuleCompileContext context, int ordinal) {
        var row = context.FindRowAt(rowOrdinal: ordinal);

        return (((row is { Generated: true }) && StatePace.TryPacedRow(paced: out var paced, row: row.Name))
            ? context.FindRow(name: paced.Value)
            : row);
    }
    private static string Spell(StateRowDeclaration? row, int ordinal) => (row?.Name.Value ?? $"#{ordinal}");

    // One class of bindings: the family index they share (-1 for a row audience's every binding) and the readers they
    // decide for.
    private readonly record struct Binding(int Member, StateRowDeclaration Row, StateVisibility Policy);
}
