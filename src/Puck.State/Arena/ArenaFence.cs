using Puck.Maths;

namespace Puck.State;

/// <summary>Why a row is, or is not, served to the readers a fence plays for (<see cref="ArenaFence.Judge"/>).</summary>
public enum FenceVerdict : byte {
    /// <summary>Every declaration judged shows the readers may read the row.</summary>
    Admitted,
    /// <summary>No declaration names readers for the row: it is no document row.</summary>
    Undeclared,
    /// <summary>The judged row's cells may carry visibility of their own, which no declaration shows the readers may
    /// read.</summary>
    CellPolicies,
    /// <summary>The judged row's declared policy withholds from some of the readers.</summary>
    Withheld,
}
/// <summary>How the row whose declaration decided a judgement stands to the row asked for.</summary>
public enum FenceRelation : byte {
    /// <summary>The row asked for, or the paced row a generated walk row serves.</summary>
    Itself,
    /// <summary>An ordered zone containing the row's tokens.</summary>
    Zone,
    /// <summary>The token domain the row is keyed over.</summary>
    Domain,
    /// <summary>A row the row's clock is nested on, whose line its live value follows.</summary>
    Clock,
}
/// <summary>One row's judgement against a fence: the verdict, and the row whose declaration decided it.</summary>
/// <param name="Verdict">What was decided.</param>
/// <param name="Row">The row asked for.</param>
/// <param name="Judged">The row whose declaration decided.</param>
/// <param name="Relation">How <paramref name="Judged"/> stands to <paramref name="Row"/>.</param>
/// <param name="Audience">The audience the judged declaration does not enclose, or <see langword="null"/>.</param>
public readonly record struct FenceJudgement(FenceVerdict Verdict, int Row, int Judged, FenceRelation Relation, StateVisibility? Audience);
/// <summary>The declaration a fence judges a row by: its shape and whether its cells may carry policies of their own
/// (<see cref="ArenaLayout.DeclaresCellVisibility(StateRow)"/>).</summary>
/// <param name="Shape">The row's declaration.</param>
/// <param name="CellPolicies">Whether a cell of the row may carry its own visibility.</param>
public readonly record struct FenceRow(StateRowShape Shape, bool CellPolicies);
/// <summary>Thrown by a fenced arena asked for a row its fence withholds, before it reads or writes anything. It is
/// no <see cref="InvalidOperationException"/> or arithmetic fault, so no handler that turns one of those into an
/// ordinary refusal can take it for one; the arena also latches the refusal (<see cref="StateArena.FenceFaulted"/>),
/// so a caller that must not complete can tell even when a handler swallowed the exception.</summary>
public sealed class StateFenceException : Exception {
    internal StateFenceException(string message) : base(message: message) { }
}
/// <summary>The readers an evaluation plays for, as the arena judges them: while a fence is installed
/// (<see cref="StateArena.ExchangeFence"/>) the arena serves a row, for reading or for writing, only when every
/// audience of the fence may read it by declaration.</summary>
/// <remarks>
/// <para>A row is admitted by declarations alone, never by anything a row holds, so whether the arena refuses is a
/// fact of the document and of which row was asked for, and which row is asked for rests only on rows already
/// served. The row's own declared policy must enclose every audience (<see cref="StateVisibility.Encloses"/>), and so
/// must every ordered zone containing the row's tokens, which decides who may see where a token lies, the token
/// domain the row is keyed over, which a mint into the row consults, and every row its clock is nested on
/// (<see cref="StateCatalog.AdvanceChain"/>), whose line its live value follows. A row or zone whose cells may carry
/// visibility of their own is withheld: a cell policy is a value a command changes, so no declaration shows the readers may read it.
/// A paced row's generated walk row is judged as the paced row it serves.</para>
/// <para>A fence is immutable and shared by every arena its compiled rule runs over; each arena resolves it to a bit
/// per row once per set of declarations it holds.</para>
/// </remarks>
public sealed class ArenaFence {
    private readonly StateVisibility[] m_audiences;
    // The newest arena's resolution, published whole: the arena's declaration epoch and the mask over it.
    private Resolution? m_resolved;

    /// <summary>Initializes a fence for readers.</summary>
    /// <param name="name">What the fence plays for, as a refusal spells it: the audience row or family, or the group
    /// whose members' audiences it joins.</param>
    /// <param name="audiences">The audiences, every one of which must be able to read a row for it to be served.</param>
    /// <exception cref="ArgumentException"><paramref name="audiences"/> is empty.</exception>
    public ArenaFence(string name, IEnumerable<StateVisibility> audiences) {
        ArgumentNullException.ThrowIfNull(argument: name);
        ArgumentNullException.ThrowIfNull(argument: audiences);

        Name = name;
        m_audiences = [.. audiences.Distinct()];
        if (m_audiences.Length == 0) {
            throw new ArgumentException(message: "A fence plays for at least one audience.", paramName: nameof(audiences));
        }
    }

    /// <summary>Gets what the fence plays for, as a refusal spells it.</summary>
    public string Name { get; }
    /// <summary>Gets the audiences, every one of which must be able to read a row for it to be served.</summary>
    public ReadOnlySpan<StateVisibility> Audiences => m_audiences;

    /// <summary>Returns the fence that serves a row only when every one of several fences does: the fence of work
    /// whose outcome every one of their readers rests on.</summary>
    /// <param name="name">What the joined fence plays for.</param>
    /// <param name="fences">The fences joined.</param>
    /// <returns>The one fence when <paramref name="fences"/> holds one, else a fence for every audience of each.</returns>
    public static ArenaFence Join(string name, IReadOnlyList<ArenaFence> fences) {
        ArgumentNullException.ThrowIfNull(argument: fences);

        return ((fences.Count == 1) ? fences[0] : new ArenaFence(audiences: fences.SelectMany(selector: static fence => fence.m_audiences), name: name));
    }
    /// <summary>Judges one row against the fence from declarations alone: the one judgement the compiler's early
    /// refusal and every arena's fence share.</summary>
    /// <param name="catalog">The catalog the ordinal addresses.</param>
    /// <param name="declared">The declaration of a document row by catalog ordinal, or <see langword="null"/> for a
    /// row no declaration names readers for.</param>
    /// <param name="rowOrdinal">The row asked for.</param>
    /// <returns>The judgement.</returns>
    public FenceJudgement Judge(StateCatalog catalog, Func<int, FenceRow?> declared, int rowOrdinal) {
        ArgumentNullException.ThrowIfNull(argument: catalog);
        ArgumentNullException.ThrowIfNull(argument: declared);

        var own = JudgeDeclaration(catalog: catalog, declared: declared, judged: rowOrdinal, relation: FenceRelation.Itself, row: rowOrdinal);

        if (own.Verdict != FenceVerdict.Admitted) {
            return own;
        }
        foreach (var zone in catalog.ContainingZones(rowOrdinal: rowOrdinal)) {
            if ((zone != rowOrdinal) && (JudgeDeclaration(catalog: catalog, declared: declared, judged: zone, relation: FenceRelation.Zone, row: rowOrdinal) is { Verdict: not FenceVerdict.Admitted } contained)) {
                return contained;
            }
        }
        if ((declared(arg: rowOrdinal) is { Shape.EffectiveDomain: StateDomain.KeysOf keys }) &&
            catalog.TryResolve(handle: out var domain, lane: StateLane.Document, name: keys.Row.Value) &&
            (JudgeDeclaration(catalog: catalog, declared: declared, judged: domain.Ordinal, relation: FenceRelation.Domain, row: rowOrdinal) is { Verdict: not FenceVerdict.Admitted } keyed)) {
            return keyed;
        }
        foreach (var parent in catalog.AdvanceChain(rowOrdinal: rowOrdinal)) {
            if (JudgeDeclaration(catalog: catalog, declared: declared, judged: parent, relation: FenceRelation.Clock, row: rowOrdinal) is { Verdict: not FenceVerdict.Admitted } nested) {
                return nested;
            }
        }

        return own;
    }

    // One declaration against every audience. A paced row's generated walk row holds no value of its own a reader could
    // not derive from the paced row's inputs, and is authority-only only so no stream carries it, so the paced row's
    // declaration answers for it.
    private FenceJudgement JudgeDeclaration(StateCatalog catalog, Func<int, FenceRow?> declared, int row, int judged, FenceRelation relation) {
        var found = declared(arg: judged);

        if ((found is { Shape: { Generated: true } walk }) && StatePace.TryPacedRow(paced: out var paced, row: walk.Name) &&
            catalog.TryResolve(handle: out var served, lane: StateLane.Document, name: paced.Value)) {
            judged = served.Ordinal;
            found = declared(arg: judged);
        }
        if (found is not { } declaration) {
            return new FenceJudgement(Audience: null, Judged: judged, Relation: relation, Row: row, Verdict: FenceVerdict.Undeclared);
        }
        if (declaration.CellPolicies) {
            return new FenceJudgement(Audience: null, Judged: judged, Relation: relation, Row: row, Verdict: FenceVerdict.CellPolicies);
        }
        foreach (var audience in m_audiences) {
            if (!StateVisibility.Encloses(audience: audience, policy: declaration.Shape.Visibility)) {
                return new FenceJudgement(Audience: audience, Judged: judged, Relation: relation, Row: row, Verdict: FenceVerdict.Withheld);
            }
        }

        return new FenceJudgement(Audience: null, Judged: judged, Relation: relation, Row: row, Verdict: FenceVerdict.Admitted);
    }
    // The rows this fence admits over one arena's declarations, a bit a catalog ordinal: the arena's own table answers
    // for an arena this fence last resolved against another.
    internal ulong[] Resolve(object epoch, StateCatalog catalog, Func<int, FenceRow?> declared, Dictionary<ArenaFence, ulong[]> held) {
        if ((m_resolved is { } resolved) && ReferenceEquals(objA: resolved.Epoch, objB: epoch)) {
            return resolved.Admitted;
        }
        if (!held.TryGetValue(key: this, value: out var admitted)) {
            admitted = new ulong[BitWords.WordsFor(members: catalog.Count)];
            for (var ordinal = 0; (ordinal < catalog.Count); ordinal++) {
                if (Judge(catalog: catalog, declared: declared, rowOrdinal: ordinal).Verdict == FenceVerdict.Admitted) {
                    BitWords.Add(index: ordinal, words: admitted);
                }
            }
            held.Add(key: this, value: admitted);
        }
        m_resolved = new Resolution(Admitted: admitted, Epoch: epoch);

        return admitted;
    }

    private sealed record Resolution(object Epoch, ulong[] Admitted);
}
