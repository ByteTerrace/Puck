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
    private readonly ConcurrentDictionary<int[], WeakReference<WorldPrototype>> m_composed = new(comparer: Puck.Maths.SequenceEqualityComparer<int>.Instance);
    private int m_pruneAt = FirstPrune;

    internal WorldLookAttachmentPlan(WorldPrototype basis, IReadOnlyList<WorldLookAttachment> choices, int[] registerSlots, WorldPrototype?[][] rows) {
        Basis = basis;
        Choices = choices;
        RegisterSlots = registerSlots;
        m_rows = rows;
    }

    /// <summary>Gets the creation every case attaches to: the look's own.</summary>
    public WorldPrototype Basis { get; }
    /// <summary>Gets the look's choices, in the order they compose.</summary>
    public IReadOnlyList<WorldLookAttachment> Choices { get; }
    /// <summary>Gets each choice's register as its slot in the document's register file
    /// (<see cref="WorldBodyStateReads.TryResolveSlot"/>), one a choice, or -1 for a name that is not a declared counter,
    /// so the authority reads a body's registers by slot.</summary>
    public IReadOnlyList<int> RegisterSlots { get; }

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

    /// <summary>Fills each choice's case from the cases an authority delivered for a body
    /// (<c>EntitySnapshot.Wears</c>), as <see cref="Choose"/> fills them from registers: a delivered case past its
    /// choice's cases, or a choice the delivery is too short to name, picks none. Allocates nothing.</summary>
    /// <param name="wears">The delivered cases, one a choice.</param>
    /// <param name="cases">Receives each choice's case index, or -1; at least <see cref="Choices"/>' count long.</param>
    /// <returns>Whether any choice picks an attachment.</returns>
    public bool Read(ReadOnlySpan<short> wears, Span<int> cases) {
        var any = false;

        for (var choice = 0; (choice < Choices.Count); choice++) {
            var picked = ((choice < wears.Length) ? wears[choice] : -1);

            cases[choice] = ((((uint)picked) < ((uint)m_rows[choice].Length)) ? picked : -1);
            any |= (Row(caseIndex: cases[choice], choice: choice) is not null);
        }

        return any;
    }
    /// <summary>Writes the cases a body's registers pick (<see cref="Choose"/>) in the form a snapshot delivers them:
    /// one per choice, -1 for none.</summary>
    /// <typeparam name="TRegisters">The register reader's type.</typeparam>
    /// <param name="registers">The reader of each choice's register.</param>
    /// <param name="wears">Receives one case a choice; at least <see cref="Choices"/>' count long.</param>
    public void Wear<TRegisters>(in TRegisters registers, Span<short> wears) where TRegisters : struct, IRegisters {
        for (var choice = 0; (choice < Choices.Count); choice++) {
            wears[choice] = (short)(registers.TryRead(choice: choice, raw: out var raw) ? WorldRegisterCases.Find(cases: Choices[choice].Cases, raw: raw) : -1);
        }
    }

    /// <summary>Reads a choice's register from a body's presented register file (raw Q48.16 bits per slot, in
    /// register-file order, as a snapshot entry's state carries it), at the slot <see cref="RegisterSlots"/> names.</summary>
    /// <param name="Plan">The plan whose choices are read.</param>
    /// <param name="File">The array holding the register file.</param>
    /// <param name="Start">Where the body's register file starts in <paramref name="File"/>.</param>
    public readonly record struct PresentedRegisters(WorldLookAttachmentPlan Plan, long[] File, int Start) : IRegisters {
        /// <inheritdoc/>
        public bool TryRead(int choice, out long raw) {
            var slot = Plan.RegisterSlots[choice];
            var at = (Start + slot);

            raw = (((slot >= 0) && (((uint)at) < ((uint)File.Length))) ? File[at] : 0L);

            return ((slot >= 0) && (((uint)at) < ((uint)File.Length)));
        }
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
    /// <summary>The most attachment choices one look carries: the most cases a body's snapshot entry delivers
    /// (<c>EntitySnapshot.Wears</c>).</summary>
    public const int MaxChoices = 64;
    /// <summary>The most cases one attachment choice names, so a delivered case index fits its 16 bits.</summary>
    public const int MaxCases = short.MaxValue;

    private static readonly WorldDocumentDerivedTable<Table> Tables = new();

    // A document's plans, by look row and by its index in the look table.
    private sealed class Table(Dictionary<WorldLook, WorldLookAttachmentPlan> byLook, WorldLookAttachmentPlan?[] byIndex) {
        public Dictionary<WorldLook, WorldLookAttachmentPlan> ByLook { get; } = byLook;
        public WorldLookAttachmentPlan?[] ByIndex { get; } = byIndex;
    }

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

        return (TableFor(definition: definition).ByLook.TryGetValue(key: look, value: out var plan) ? plan : null);
    }
    /// <summary>Returns the attachment plan of the look at an index of a document's look table, the index a snapshot
    /// entry names.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="lookIndex">The look's index in <see cref="WorldDefinition.Looks"/>.</param>
    /// <returns>The plan, or <see langword="null"/> for an index past the table or a look <see cref="PlanFor"/> answers
    /// none for.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldLookAttachmentPlan? PlanAt(WorldDefinition definition, int lookIndex) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var plans = TableFor(definition: definition).ByIndex;

        return ((((uint)lookIndex) < ((uint)plans.Length)) ? plans[lookIndex] : null);
    }
    private static Table TableFor(WorldDefinition definition) => Tables.GetValue(definition: definition, derive: static document => {
        var byLook = new Dictionary<WorldLook, WorldLookAttachmentPlan>(comparer: ReferenceEqualityComparer.Instance);
        var byIndex = new WorldLookAttachmentPlan?[document.Looks.Count];

        for (var lookIndex = 0; (lookIndex < byIndex.Length); lookIndex++) {
            var row = document.Looks[lookIndex];

            if ((row?.Attachments is not { Count: > 0 } choices) || (row.Source is not WorldLookSource.Creation source) ||
                (WorldDefinitionRows.FindCreation(creations: document.Creations, id: source.PrototypeId.Value) is not { } basis)) {
                continue;
            }

            var rows = new WorldPrototype?[choices.Count][];
            var registerSlots = new int[choices.Count];

            for (var choice = 0; (choice < choices.Count); choice++) {
                var cases = (choices[choice]?.Cases ?? []);

                rows[choice] = new WorldPrototype?[cases.Count];
                for (var index = 0; (index < cases.Count); index++) {
                    rows[choice][index] = ((cases[index] is { } attachment) ? WorldDefinitionRows.FindCreation(creations: document.Creations, id: attachment.PrototypeId) : null);
                }
                registerSlots[choice] = ((choices[choice]?.BodyState is { } name) && WorldBodyStateReads.TryResolveSlot(definition: document, kind: out var kind, name: name, slot: out var slot) &&
                    (kind == Puck.Physics.Motion.ActionStateKind.Counter)) ? slot : -1;
            }

            var plan = (byLook.TryGetValue(key: row, value: out var shared) ? shared : new WorldLookAttachmentPlan(basis: basis, choices: choices, registerSlots: registerSlots, rows: rows));

            byLook[row] = plan;
            byIndex[lookIndex] = plan;
        }

        return new Table(byIndex: byIndex, byLook: byLook);
    });
}
