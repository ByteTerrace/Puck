namespace Puck.State;

/// <summary>What one compiled rule needs from the host that runs it: the facets its facts' types name, whether it
/// reads the tick, the host-owned rows it reads, whether any of its effects is irreversible, and whether a row
/// version comparison alone can prove its verdict unchanged.</summary>
/// <remarks>Every field is read off the rule's own declarations by <see cref="RuleNeedsBuilder"/> — a facet from a
/// fact's type argument, the rest from the effect kinds — so no member a fact author fills in can widen or narrow
/// it. <see cref="Facets"/> keeps the order the walk added them, which is a function of the rule alone, so the
/// facet <see cref="Admit"/> names first is the same on every run.</remarks>
public sealed class RuleNeeds {
    private readonly FacetRef[] m_facets;
    private readonly ICompiledFact[] m_facetFacts;
    private readonly int[] m_hostOwnedRows;

    internal RuleNeeds(FacetRef[] facets, ICompiledFact[] facetFacts, int[] hostOwnedRows, bool irreversible, bool readsTick, bool readsSearchPly, bool isVolatile, int tickReads, bool effectReadsTick) {
        Irreversible = irreversible;
        ReadsTick = readsTick;
        ReadsSearchPly = readsSearchPly;
        Volatile = isVolatile;
        TickReads = tickReads;
        EffectReadsTick = effectReadsTick;
        m_facets = facets;
        m_facetFacts = facetFacts;
        m_hostOwnedRows = hostOwnedRows;
    }

    /// <summary>Gets the facets the rule's facts declare, in walk order, each once.</summary>
    public IReadOnlyList<FacetRef> Facets => m_facets;
    /// <summary>Gets every fact of the rule whose type names a facet, each instance once, in the order the builder
    /// met them. A builder a compiler feeds where it creates each fact holds every one the rule can read, wherever in
    /// the rule it sits, which is what lets a read schedule ask the host to version all of them.</summary>
    public IReadOnlyList<ICompiledFact> FacetFacts => m_facetFacts;
    /// <summary>Gets how many reads of the tick pair the compiler created for the rule, wherever in the rule they
    /// sit; zero when the needs were folded from a walk that does not count them.</summary>
    public int TickReads { get; }
    /// <summary>Gets a value indicating whether one of the rule's effect kinds reads the tick pair
    /// (<see cref="EffectNeeds.ReadsTick"/>).</summary>
    public bool EffectReadsTick { get; }
    /// <summary>Gets the catalog ordinals of the host-owned rows the rule reads, ascending, each once.</summary>
    public IReadOnlyList<int> HostOwnedRows => m_hostOwnedRows;
    /// <summary>Gets a value indicating whether any of the rule's effects cannot be rewound, so its arm is queued
    /// during a firing's scope and fired after the scope commits.</summary>
    public bool Irreversible { get; }
    /// <summary>Gets the needs of a rule that reads state and nothing else.</summary>
    public static RuleNeeds None { get; } = new(
        effectReadsTick: false,
        facetFacts: [],
        facets: [],
        hostOwnedRows: [],
        irreversible: false,
        isVolatile: false,
        readsSearchPly: false,
        readsTick: false,
        tickReads: 0
    );
    /// <summary>Gets a value indicating whether the rule reads the tick pair, which changes every tick with no
    /// state write.</summary>
    public bool ReadsTick { get; }
    /// <summary>Gets a value indicating whether the rule reads the search ply (<see cref="RuleFacts.SearchPly"/>),
    /// which a search host moves between the positions it judges with no state write.</summary>
    public bool ReadsSearchPly { get; }
    /// <summary>Gets a value indicating whether row versions alone cannot prove the rule's reads unchanged.</summary>
    public bool Volatile { get; }

    /// <summary>Returns whether a host serves everything a rule needs, refusing by facet name when it does not.</summary>
    /// <param name="needs">The rule's needs.</param>
    /// <param name="reader">The host's reader.</param>
    /// <param name="refusal">The refusal, naming the first facet the host does not advertise; empty on admission.</param>
    /// <returns><see langword="true"/> when the host advertises every facet the rule names.</returns>
    public static bool Admit(RuleNeeds needs, IStateReader reader, out string refusal) {
        ArgumentNullException.ThrowIfNull(argument: needs);
        ArgumentNullException.ThrowIfNull(argument: reader);

        foreach (var facet in needs.m_facets) {
            if (!facet.IsAdvertisedBy(reader: reader)) {
                refusal = $"the host does not serve the facet '{facet.Name}'";

                return false;
            }
        }

        refusal = string.Empty;

        return true;
    }
}
/// <summary>Folds one rule's declarations into its <see cref="RuleNeeds"/>: a facet per fact whose type names one,
/// the tick and irreversibility of each effect kind, and the host-owned rows the reads touch.</summary>
/// <remarks>A builder accumulates one rule and is reset by <see cref="Clear"/> between rules. It is compile-time
/// machinery: nothing on it runs on the tick path.</remarks>
public sealed class RuleNeedsBuilder {
    private readonly List<FacetRef> m_facets = [];
    private readonly List<ICompiledFact> m_facetFacts = [];
    private readonly List<int> m_hostOwnedRows = [];
    private readonly Dictionary<object, bool> m_entered = new(comparer: ReferenceEqualityComparer.Instance);

    /// <summary>Records that a walk is about to fold a shared program (a local's expression, which every read of the
    /// local reaches) into this builder, and returns whether it must. Everything a walk adds is a union, so a program
    /// folded once already left here all it adds; a chain of locals that each read the one before twice is then walked
    /// once a local, not once a path through the chain.</summary>
    /// <param name="program">The shared program, compared by reference.</param>
    /// <param name="keyDependencies">Whether the walk also follows key indirections, which adds to what a walk without
    /// them adds.</param>
    /// <returns><see langword="true"/> when the program has not been folded here with at least this scope.</returns>
    public bool TryEnter(object program, bool keyDependencies) {
        ArgumentNullException.ThrowIfNull(argument: program);

        if (m_entered.TryGetValue(key: program, value: out var walked) && (walked || !keyDependencies)) { return false; }
        m_entered[program] = keyDependencies;
        return true;
    }

    /// <summary>Gets every fact added so far whose type names a facet, each instance once, in walk order: what a read
    /// schedule asks its host to version (<see cref="IStateReader.TryScheduleFact"/>).</summary>
    public IReadOnlyList<ICompiledFact> FacetFacts => m_facetFacts;

    /// <summary>Gets the host-owned rows recorded so far.</summary>
    public IReadOnlyList<int> HostOwnedRows => m_hostOwnedRows;

    /// <summary>Gets whether any recorded observation reads the tick.</summary>
    public bool ReadsTick => m_readsTick;

    /// <summary>Gets whether any recorded observation reads the search ply.</summary>
    public bool ReadsSearchPly => m_readsSearchPly;

    private bool m_effectReadsTick;
    private bool m_irreversible;
    private bool m_readsSearchPly;
    private bool m_readsTick;
    private int m_tickReads;

    /// <summary>Records a facet the rule needs.</summary>
    /// <param name="facet">The facet.</param>
    public void Add(FacetRef facet) {
        ArgumentNullException.ThrowIfNull(argument: facet);

        if (!m_facets.Contains(item: facet)) {
            m_facets.Add(item: facet);
        }
    }
    /// <summary>Records what one effect kind declares about firing.</summary>
    /// <param name="needs">The effect's needs.</param>
    public void AddEffectNeeds(EffectNeeds needs) {
        m_irreversible |= needs.HasFlag(flag: EffectNeeds.Irreversible);
        m_readsTick |= needs.HasFlag(flag: EffectNeeds.ReadsTick);
        m_effectReadsTick |= needs.HasFlag(flag: EffectNeeds.ReadsTick);
    }
    /// <summary>Records a fact of the rule: its facet when its type names one, and nothing when it does not.</summary>
    /// <param name="fact">The compiled fact.</param>
    public void AddFact(ICompiledFact? fact) {
        if (fact is null) {
            return;
        }
        if (fact is ICompositeFact composite) {
            foreach (var part in composite.Parts) {
                AddFact(fact: part);
            }
        }
        if (fact.RequiredFacet is { } declared) {
            Add(facet: declared);
            if (!m_facetFacts.Contains(item: fact)) {
                m_facetFacts.Add(item: fact);
            }
        }
        if (fact is IEffectNeeds effect) {
            AddEffectNeeds(needs: effect.Needs);
        }
    }
    /// <summary>Records a host-owned row the rule reads.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    public void AddHostOwnedRow(int rowOrdinal) {
        if (!m_hostOwnedRows.Contains(item: rowOrdinal)) {
            m_hostOwnedRows.Add(item: rowOrdinal);
        }
    }
    /// <summary>Returns the accumulated needs.</summary>
    /// <returns>The needs.</returns>
    public RuleNeeds Build() {
        var hostOwnedRows = m_hostOwnedRows.ToArray();

        Array.Sort(array: hostOwnedRows);

        // A facet read and a host-owned row both answer from storage no row version covers, so either one makes the
        // rule's verdict unprovable from versions alone.
        return new RuleNeeds(
            effectReadsTick: m_effectReadsTick,
            facetFacts: [.. m_facetFacts],
            facets: [.. m_facets],
            hostOwnedRows: hostOwnedRows,
            irreversible: m_irreversible,
            isVolatile: (m_readsSearchPly || m_readsTick || (m_facets.Count > 0) || (hostOwnedRows.Length > 0)),
            readsSearchPly: m_readsSearchPly,
            readsTick: m_readsTick,
            tickReads: m_tickReads
        );
    }
    /// <summary>Resets the builder for the next rule.</summary>
    public void Clear() {
        m_facets.Clear();
        m_facetFacts.Clear();
        m_hostOwnedRows.Clear();
        m_entered.Clear();

        m_effectReadsTick = false;
        m_irreversible = false;
        m_readsSearchPly = false;
        m_readsTick = false;
        m_tickReads = 0;
    }
    /// <summary>Records that the rule reads the tick pair.</summary>
    public void MarkReadsTick() => m_readsTick = true;
    /// <summary>Records one read of the tick pair where the compiler creates it, so <see cref="RuleNeeds.TickReads"/>
    /// counts every one the rule holds.</summary>
    public void CountTickRead() {
        m_readsTick = true;
        m_tickReads++;
    }
    /// <summary>Records that the rule reads the search ply.</summary>
    public void MarkReadsSearchPly() => m_readsSearchPly = true;
}
