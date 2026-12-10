using System.Collections.Concurrent;

namespace Puck.World;

/// <summary>
/// One look's attachment choices resolved against its document once: the base creation every case attaches to and each
/// case's attachment row, so a per-body choice (<see cref="Choose"/>) reads registers and indexes rows without looking
/// anything up by name.
/// </summary>
public sealed class WorldLookAttachmentPlan {
    // The table checks for collected compositions once it has grown past this, then past twice what survived.
    private const int FirstPrune = 64;

    private readonly WorldPrototype?[][] m_rows;
    // The compositions this plan answered, by case indices, held weakly: a body's form holds the one it wears, and one no
    // form holds goes, so the table never grows with the combinations once seen.
    private readonly ConcurrentDictionary<int[], WeakReference<WorldPrototype>> m_composed = new(comparer: CaseComparer.Instance);
    private int m_pruneAt = FirstPrune;

    internal WorldLookAttachmentPlan(WorldPrototype basis, IReadOnlyList<WorldLookAttachment> choices, WorldPrototype?[][] rows) {
        Basis = basis;
        Choices = choices;
        m_rows = rows;
        RegisterRows = [.. choices.Select(selector: static choice => WorldBodyStateReads.BindingRow(slot: (choice?.BodyState ?? string.Empty)))];
    }

    /// <summary>Gets the creation every case attaches to: the look's own.</summary>
    public WorldPrototype Basis { get; }
    /// <summary>Gets the look's choices, in the order they compose.</summary>
    public IReadOnlyList<WorldLookAttachment> Choices { get; }
    /// <summary>Gets the presentation row each choice's register is read through
    /// (<see cref="WorldBodyStateReads.BindingRow"/>), one a choice, so a reader builds no name per read.</summary>
    public IReadOnlyList<string> RegisterRows { get; }

    /// <summary>Returns the composition a set of cases picks when this plan already holds it. Allocates nothing.</summary>
    /// <param name="cases">Each choice's case index, or -1, as <see cref="Choose"/> fills them.</param>
    /// <param name="composed">The composed row (<see cref="WorldPrototype.Compose"/>), or <see langword="null"/>.</param>
    /// <returns>Whether the plan holds it.</returns>
    public bool TryComposed(ReadOnlySpan<int> cases, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldPrototype? composed) {
        composed = null;

        return (m_composed.GetAlternateLookup<ReadOnlySpan<int>>().TryGetValue(key: cases, value: out var held) && held.TryGetTarget(target: out composed));
    }
    /// <summary>Composes the base with the attachments a set of cases picks (<see cref="WorldPrototype.Compose"/>) and
    /// holds the result for <see cref="TryComposed"/>. Composes, and compiles nothing yet, on the calling thread; safe
    /// for concurrent use.</summary>
    /// <param name="cases">Each choice's case index, or -1.</param>
    /// <returns>The composed row, or <see cref="Basis"/> when no case picks an attachment.</returns>
    /// <exception cref="Puck.Assets.Documents.DocumentValidationException">An input's document fails the canonicalizer's
    /// validation.</exception>
    public WorldPrototype Compose(ReadOnlySpan<int> cases) {
        var attachments = new WorldPrototype?[Choices.Count];

        for (var choice = 0; (choice < attachments.Length); choice++) {
            attachments[choice] = Row(caseIndex: ((choice < cases.Length) ? cases[choice] : -1), choice: choice);
        }

        var composed = WorldPrototype.Compose(attachments: attachments, basis: Basis);

        m_composed[cases.ToArray()] = new WeakReference<WorldPrototype>(target: composed);
        if (m_composed.Count >= Volatile.Read(location: ref m_pruneAt)) {
            foreach (var (key, held) in m_composed) {
                if (!held.TryGetTarget(target: out _)) { _ = m_composed.TryRemove(key: key, value: out _); }
            }
            Volatile.Write(location: ref m_pruneAt, value: Math.Max(val1: FirstPrune, val2: (2 * m_composed.Count)));
        }

        return composed;
    }

    // Case indices compared by value, and looked up by a span without allocating.
    private sealed class CaseComparer : IEqualityComparer<int[]>, IAlternateEqualityComparer<ReadOnlySpan<int>, int[]> {
        public static CaseComparer Instance { get; } = new();

        public bool Equals(int[]? x, int[]? y) => ((x is null) ? (y is null) : ((y is not null) && x.AsSpan().SequenceEqual(other: y)));
        public int GetHashCode(int[] obj) => GetHashCode(alternate: obj);
        public bool Equals(ReadOnlySpan<int> alternate, int[] other) => alternate.SequenceEqual(other: other);
        public int GetHashCode(ReadOnlySpan<int> alternate) {
            var hash = new HashCode();

            hash.AddBytes(value: System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: alternate));

            return hash.ToHashCode();
        }
        public int[] Create(ReadOnlySpan<int> alternate) => alternate.ToArray();
    }

    /// <summary>Returns the attachment row one case names.</summary>
    /// <param name="choice">The choice's place among <see cref="Choices"/>.</param>
    /// <param name="caseIndex">The case's place among the choice's cases, or -1 for none.</param>
    /// <returns>The row, or <see langword="null"/> for -1 or a case naming no row.</returns>
    public WorldPrototype? Row(int choice, int caseIndex) => ((caseIndex >= 0) ? m_rows[choice][caseIndex] : null);

    /// <summary>Fills each choice's attachment from a body's registers: the row of the case its register's value picks
    /// (<see cref="WorldRegisterCases.Find"/>), or <see langword="null"/> when the register is unread or picks none.
    /// Allocates nothing.</summary>
    /// <typeparam name="TRegisters">The register reader's type, a struct so a per-body read allocates nothing.</typeparam>
    /// <param name="registers">The reader of each choice's register.</param>
    /// <param name="cases">Receives each choice's case index, or -1; at least <see cref="Choices"/>' count long.</param>
    /// <returns>Whether any choice picks an attachment.</returns>
    public bool Choose<TRegisters>(in TRegisters registers, Span<int> cases) where TRegisters : struct, IRegisters {
        var any = false;

        for (var choice = 0; (choice < Choices.Count); choice++) {
            cases[choice] = (registers.TryRead(choice: choice, raw: out var raw) ? WorldRegisterCases.Find(cases: Choices[choice].Cases, raw: raw) : -1);
            any |= (Row(caseIndex: cases[choice], choice: choice) is not null);
        }

        return any;
    }

    /// <summary>Reads the registers a look's attachment choices name, for <see cref="Choose"/>.</summary>
    public interface IRegisters {
        /// <summary>Reads one choice's register.</summary>
        /// <param name="choice">The choice's place among the look's choices.</param>
        /// <param name="raw">The register's value as raw Q48.16 bits.</param>
        /// <returns><see langword="false"/> when the register cannot be read, which picks no case.</returns>
        bool TryRead(int choice, out long raw);
    }
}

/// <summary>Resolves a document's looks' attachment choices (<see cref="WorldLook.Attachments"/>), once per
/// document.</summary>
public static class WorldLookAttachments {
    private static readonly WorldDocumentDerivedTable<Dictionary<WorldLook, WorldLookAttachmentPlan>> Plans = new();

    /// <summary>Returns a look's attachment plan in a document.</summary>
    /// <param name="definition">The document the look belongs to.</param>
    /// <param name="look">The look, one of <paramref name="definition"/>'s rows.</param>
    /// <returns>The plan, or <see langword="null"/> for a look carrying no attachment choices, one that is not the
    /// document's own row, or one whose creation the document does not declare.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="look"/> is
    /// <see langword="null"/>.</exception>
    public static WorldLookAttachmentPlan? PlanFor(WorldDefinition definition, WorldLook look) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: look);

        if (look.Attachments is not { Count: > 0 }) { return null; }

        return (Plans.GetValue(definition: definition, derive: static document => {
            var plans = new Dictionary<WorldLook, WorldLookAttachmentPlan>(comparer: ReferenceEqualityComparer.Instance);

            foreach (var row in document.Looks) {
                if ((row?.Attachments is not { Count: > 0 } choices) || (row.Source is not WorldLookSource.Creation source) ||
                    (WorldDefinitionRows.FindCreation(creations: document.Creations, id: source.PrototypeId.Value) is not { } basis)) {
                    continue;
                }

                var rows = new WorldPrototype?[choices.Count][];

                for (var choice = 0; (choice < choices.Count); choice++) {
                    var cases = (choices[choice]?.Cases ?? []);

                    rows[choice] = new WorldPrototype?[cases.Count];
                    for (var index = 0; (index < cases.Count); index++) {
                        rows[choice][index] = ((cases[index] is { } attachment) ? WorldDefinitionRows.FindCreation(creations: document.Creations, id: attachment.PrototypeId) : null);
                    }
                }
                plans[row] = new WorldLookAttachmentPlan(basis: basis, choices: choices, rows: rows);
            }

            return plans;
        }).TryGetValue(key: look, value: out var plan) ? plan : null);
    }
}
