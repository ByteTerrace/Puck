using System.Collections.Concurrent;
using System.Numerics;
using Puck.Abstractions.Counting;
using Puck.Hosting;
using Puck.World.Protocol;
using Puck.Maths;

namespace Puck.World.Client;

/// <summary>
/// The presentation's state mirror: one flat table of slots, each a bound row ordinal, a cell key, a target flag and
/// a conversion, holding every state read a HUD gauge, camera operand, marker, render color, theme token, binding bar,
/// binding context, radial wheel, look lane, gait driver, pose, effector or body scale makes. It is the one path
/// presentation reads state through.
/// <para>
/// A slot is registered, by the installed document's presentation manifest or by an owner's registered set of reads
/// (<see cref="Register"/>: a seat's binding contexts, radial wheel and binding bar cells), or acquired, by a holder
/// whose reads end — a body that leaves, a seat whose route moves. Registrations and holders are counted, and a slot
/// is retired once it has neither: <see cref="Install"/> retires the slots only the previous document's manifest
/// registered, <see cref="Unregister"/> the slots only its owner's set did, and <see cref="Release"/> the slots only
/// its holder held. A retired slot's index is reused. A consumer finds a registered slot through
/// <see cref="SlotOf(in StateBinding, WorldStateConversion)"/>, a lookup that registers and reads nothing, so every
/// slot a frame reads was registered and read at a tick boundary; a consumer that keeps a slot's index finds it again
/// when <see cref="Generation"/> moves. <see cref="Install"/> resolves every slot to its row ordinal when a document is
/// installed. <see cref="Refresh"/> runs at the tick boundary and reads only the slots whose rows the delivery's stamp names as
/// moved, plus the slots whose cell carries a value-over-time trait that has not come to rest, so a tick that moves
/// nothing reads nothing. <see cref="Apply"/> runs once per frame: a slot whose trait-bearing value moved between the
/// previous tick and this one presents the value interpolated at the frame's fraction between them, and every other
/// slot presents its current sample. A binding reads the eased follower by default and the stored truth with
/// <c>.$target</c>.
/// </para>
/// <para>
/// Install, refresh and apply run on the thread that presents frames, never while a frame fork it starts is running,
/// so they take no lock. Inside a frame fork (the pose pack's) many threads read slots at once, and a lease's first
/// read of a binding acquires its slot there: the slot table's writers (<see cref="Acquire"/>, <see cref="Release"/>,
/// registration) serialize on one gate, its binding lookups are concurrent maps that readers use without it, and a
/// slot a reader already holds never moves or changes under it. Reads are counted as
/// <c>presentation.mirror.reads</c>, and keyed values resolved as <c>presentation.mirror.keyed</c>, each count
/// interlocked.
/// </para>
/// </summary>
public sealed partial class WorldStateMirror : IWorkCounterSource, IWorldClockSource, IWorldScatterState, IWorldCellReader {
    /// <summary>The stable counter-source name.</summary>
    public const string SourceName = "presentation.mirror";

    /// <summary>Counts every cell read the mirror made through its state view.</summary>
    public static readonly WorkKind Reads = new(
        name: "presentation.mirror.reads",
        unit: "reads",
        workClass: WorkClass.Deterministic
    );
    /// <summary>Counts every keyed value the mirror resolved: one per read of a value keyed on a clock. A consumer
    /// that caches what it resolved (the environment, the theme) reads its keys again only when a clock they read moves,
    /// so the count rises with the presentation's frames only while a keyed value moves.</summary>
    public static readonly WorkKind KeyedResolutions = new(
        name: "presentation.mirror.keyed",
        unit: "resolutions",
        workClass: WorkClass.Pacing
    );

    private static readonly WorkKind[] Kinds = [Reads, KeyedResolutions];
    // Read without a lock beside a frame fork's acquisitions (see the class's thread contract), so both lookups are
    // concurrent maps; every write to m_slotByBinding runs under m_slotGate.
    private readonly ConcurrentDictionary<string, (bool Parsed, StateBinding Binding)> m_bindingByToken = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<object, WorldPresentationBinding[]> m_registrations = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<(StateBinding Binding, WorldStateConversion Conversion), int> m_slotByBinding = new();
    // Serializes the slot table's writers: an acquisition, a release, a registration and an unregistration.
    private readonly Lock m_slotGate = new();

    private readonly IWorldStateView m_view;

    private int[] m_firstSlotByOrdinal = [];
    private int[] m_free = [];

    private int m_freeCount;
    private int m_generation;
    private int m_lifetime;
    private int m_installs;
    private WorldPresentationManifest? m_manifest;

    private int[] m_moving = [];

    private int m_movingCount;

    private int[] m_nextSlotOfOrdinal = [];

    private WorkCount m_keyed;
    private WorkCount m_reads;
    private int m_refreshSerial;

    private int[] m_restless = [];

    private int m_restlessCount;

    private int[] m_restlessNext = [];

    private int m_revision;
    private int m_colorRevision;

    private readonly SlotPages m_slots = new();

    private int m_slotCount;
    private ulong m_engineTick;
    private ulong m_previousEngineTick;

    private float m_appliedFraction = 1f;

    private ulong m_tick;
    private bool m_ticked;
    // Set only while a refresh at the tick already held reads its slots (RefreshAt): a slot read then keeps its previous
    // endpoint, so the interval under way goes on toward the fresh value.
    private bool m_holdingInterval;

    /// <summary>Initializes a new instance of the <see cref="WorldStateMirror"/> class.</summary>
    /// <param name="view">The state view every slot reads through.</param>
    /// <exception cref="ArgumentNullException"><paramref name="view"/> is <see langword="null"/>.</exception>
    public WorldStateMirror(IWorldStateView view) {
        ArgumentNullException.ThrowIfNull(argument: view);

        m_view = view;
        m_deliveredClock = new DeliveredClock(mirror: this);
    }

    /// <inheritdoc/>
    public string Name => SourceName;
    /// <summary>Gets a counter that moves whenever a refresh or install changes any slot's current sample, so a
    /// consumer caching a value it derived from slots knows to derive it again. <see cref="Changed"/> answers the same
    /// question for one slot.</summary>
    public int Revision => m_revision;
    /// <summary>Gets a counter that moves whenever a refresh or install changes any color slot's color, so a consumer
    /// caching colors it resolved knows to resolve them again without following every moving number.</summary>
    public int ColorRevision => m_colorRevision;
    /// <summary>Gets a counter that moves at every <see cref="Install"/>: a holder that finds its slots by the authored
    /// objects naming them lets them go when it moves, because an installed document carries objects of its own.</summary>
    public int Installs => m_installs;
    /// <summary>Gets a counter that moves whenever the set of registered bindings changes — a binding gains its first
    /// registration or loses its last, at an <see cref="Install"/>, a <see cref="Register"/> or an
    /// <see cref="Unregister"/>: a consumer that keeps what a lookup answered, a slot's index or -1, looks it up again
    /// when this moves, since the index may since have been retired and reused, or the binding registered.</summary>
    public int Generation => m_generation;
    /// <summary>Gets a counter that moves when the world this mirror reads is replaced by another
    /// (<see cref="BeginLifetime"/>): a holder that keeps something it learned about the previous world's values drops it
    /// when this moves, where an <see cref="Install"/> of the same world's next document keeps it.</summary>
    public int Lifetime => m_lifetime;
    /// <summary>Gets the number of live slots: registered, or acquired and not yet retired.</summary>
    public int SlotCount => (m_slotCount - m_freeCount);
    /// <summary>Gets whether any live slot interpolates between the previous and current ticks on <see cref="Apply"/>.</summary>
    public bool HasMovingSlots => (m_movingCount > 0);
    /// <summary>Gets the tick the slots were last read as of.</summary>
    public ulong Tick => m_tick;
    /// <summary>Gets the engine tick the slots were last read as of: the delivered engine tick a frame presents.</summary>
    public ulong EngineTick => m_engineTick;
    /// <summary>Gets the engine tick the slots were read as of at the refresh before the latest one, which a moving
    /// slot's previous sample holds; it equals <see cref="EngineTick"/> after an install and before any refresh.</summary>
    public ulong PreviousEngineTick => m_previousEngineTick;
    /// <summary>Gets the clamped fraction used by the latest presentation, or one before the first presentation.</summary>
    public float PresentationFraction => m_appliedFraction;
    /// <summary>Gets the engine tick the slots present at: <see cref="PreviousEngineTick"/> and <see cref="EngineTick"/>
    /// at the fraction the latest <see cref="Apply"/> presented them at (one before any), so the sky, the bounded
    /// media and every other time-driven look of a frame animate on the one presentation clock its bound state
    /// presents at.</summary>
    public PresentedTick Presented => PresentedTick.Between(
        current: m_engineTick,
        fraction: m_appliedFraction,
        previous: m_previousEngineTick
    );
    /// <inheritdoc/>
    public ReadOnlySpan<WorkKind> WorkKinds => Kinds;
    /// <summary>Gets the presentation manifest of the document the mirror reads, whose bindings it registers at every
    /// <see cref="Install"/> and whose templates a body's lease acquires when the body arrives.</summary>
    public WorldPresentationManifest Manifest => m_view.Manifest;

    /// <summary>Finds the live lattice row in the delivered view.</summary>
    /// <param name="region">The lattice's region.</param>
    /// <param name="row">The field row's name.</param>
    /// <returns>The delivered cells, or null when the view carries no such field.</returns>
    public WorldFieldCells? FieldCells(string region, string row) => m_view.FieldCells(region: region, row: row);
    /// <summary>Gets a count that moves whenever <see cref="FieldCells"/> may answer another row object for a name.</summary>
    public ulong FieldRowsGeneration => m_view.FieldRowsGeneration;
    /// <summary>Marks that the world this mirror reads has been replaced by another, so nothing a holder learned about the
    /// previous world's values carries over: its next <see cref="Install"/> installs a different world's document, not the
    /// next document of the same one.</summary>
    public void BeginLifetime() {
        m_lifetime++;
        m_clockPreviews.Clear();
    }
    /// <summary>Finds the registered slot a binding reads through with a conversion: one the installed document's
    /// presentation manifest or an owner's registered set records. It registers nothing, reads nothing and allocates
    /// nothing, so a binding nothing registered reads no cell.</summary>
    /// <param name="binding">The parsed binding.</param>
    /// <param name="conversion">How the consumer converts the cell.</param>
    /// <returns>The slot's index, valid until <see cref="Generation"/> moves; -1 when no registration records the
    /// binding.</returns>
    public int SlotOf(in StateBinding binding, WorldStateConversion conversion) => ((m_slotByBinding.TryGetValue(
        key: (binding, conversion),
        value: out var slot
    ) && (m_slots[slot].Registrations > 0))
        ? slot
        : -1
    );
    /// <summary>Finds the registered slot an authored binding token reads through, parsing the token once per mirror:
    /// later calls with the same token answer the parse from a table and look the slot up afresh, so a token never
    /// answers with a slot that has since been retired.</summary>
    /// <param name="token">The authored token, which may be a literal or malformed.</param>
    /// <param name="conversion">How the consumer converts the cell.</param>
    /// <returns>The slot's index, or -1 when the token is absent, is no state binding, or no registration records
    /// it.</returns>
    public int SlotOf(string? token, WorldStateConversion conversion) {
        if (token is null) {
            return -1;
        }

        if (!m_bindingByToken.TryGetValue(
            key: token,
            value: out var parse
        )) {
            parse.Parsed = StateBinding.TryParse(
                binding: out parse.Binding,
                token: token
            );
            m_bindingByToken[token] = parse;
        }

        return (parse.Parsed
            ? SlotOf(
                binding: in parse.Binding,
                conversion: conversion
            )
            : -1
        );
    }
    /// <summary>Registers an owner's set of reads beside the installed document's manifest, replacing the set the
    /// owner registered before: a new binding's slot is allocated and read at the mirror's current tick, and a binding
    /// only the replaced set registered stops being registered, retiring its slot when no holder reads it. Registering
    /// the set the owner already holds changes nothing and allocates nothing.</summary>
    /// <param name="owner">The object the set is registered under, compared by reference.</param>
    /// <param name="bindings">The set, which the mirror keeps and the caller must not change.</param>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> or <paramref name="bindings"/> is
    /// <see langword="null"/>.</exception>
    public void Register(object owner, WorldPresentationBinding[] bindings) {
        ArgumentNullException.ThrowIfNull(argument: owner);
        ArgumentNullException.ThrowIfNull(argument: bindings);

        _ = m_registrations.TryGetValue(
            key: owner,
            value: out var previous
        );

        if (ReferenceEquals(
            objA: previous,
            objB: bindings
        )) {
            return;
        }

        Mark(
            bindings: bindings,
            read: true
        );
        m_registrations[owner] = bindings;

        if (previous is not null) {
            Unmark(bindings: previous);
        }
    }
    /// <summary>Withdraws an owner's registered set of reads, retiring each slot no other registration records and no
    /// holder reads.</summary>
    /// <param name="owner">The object the set was registered under.</param>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    public void Unregister(object owner) {
        ArgumentNullException.ThrowIfNull(argument: owner);

        if (m_registrations.Remove(
            key: owner,
            value: out var previous
        )) {
            Unmark(bindings: previous);
        }
    }
    /// <summary>Returns the slot a binding reads through with a conversion on behalf of one holder, reading it at the
    /// mirror's current tick on first sight. Every acquire is matched by one <see cref="Release"/>; the slot is retired
    /// once its last holder releases it, unless a registration records it.</summary>
    /// <param name="binding">The parsed binding, its key already resolved for the holder.</param>
    /// <param name="conversion">How the consumer converts the cell.</param>
    /// <returns>The slot's index, valid until the holder releases it.</returns>
    /// <remarks>Callable from the partitions of a frame fork at once (a pose pack's leases acquiring on first sight);
    /// acquisitions serialize on the slot table's gate.</remarks>
    public int Acquire(in StateBinding binding, WorldStateConversion conversion) {
        lock (m_slotGate) {
            if (!m_slotByBinding.TryGetValue(
                key: (binding, conversion),
                value: out var slot
            )) {
                slot = Allocate(
                    binding: in binding,
                    conversion: conversion
                );
            }

            m_slots[slot].Holders++;

            return slot;
        }
    }
    /// <summary>Releases one holder's acquisition of a slot, retiring the slot when no holder remains and no
    /// registration reads it: it stops being read, and its index is free for a later binding.</summary>
    /// <param name="slot">The slot's index, from <see cref="Acquire"/>.</param>
    /// <exception cref="InvalidOperationException">The slot has no holder to release.</exception>
    public void Release(int slot) {
        lock (m_slotGate) {
            ref var entry = ref m_slots[slot];

            if (entry.Holders <= 0) {
                throw new InvalidOperationException(message: $"State mirror slot {slot} has no holder to release.");
            }

            entry.Holders--;

            if (
                (entry.Holders == 0) &&
                (entry.Registrations == 0)
            ) {
                Retire(slot: slot);
            }
        }
    }
    /// <summary>Resolves every slot to its row ordinal in the newly installed document, registers every binding the
    /// document's presentation manifest (<see cref="IWorldStateView.Manifest"/>) records, retires every slot only the
    /// previous document's manifest registered and no holder reads, and reads every slot. Installing a document whose
    /// manifest the mirror already holds registers nothing new and allocates nothing, and a binding both manifests
    /// record keeps its slot's index.</summary>
    /// <param name="tick">The tick the installed document's values hold as of.</param>
    /// <param name="engineTick">The engine tick the installed document's values hold as of.</param>
    /// <param name="completingDelivery">Whether this repeats an installation to include the same tick's completed
    /// snapshot fields, preserving a consumer's identity across the completed delivery.</param>
    public void Install(ulong tick, ulong engineTick, bool completingDelivery = false) {
        LastInstallCompletedDelivery = completingDelivery;
        m_installs++;
        m_tick = tick;
        m_engineTick = engineTick;
        m_previousEngineTick = engineTick;
        m_ticked = true;
        Array.Fill(
            array: m_firstSlotByOrdinal,
            value: -1
        );

        for (var slot = 0; (slot < m_slotCount); slot++) {
            if (m_slots[slot].Free) {
                continue;
            }

            m_slots[slot].Ordinal = -1;
            Link(slot: slot);
        }

        var manifest = m_view.Manifest;

        if (!ReferenceEquals(
            objA: manifest,
            objB: m_manifest
        )) {
            // A manifest slot is linked here and read once by the refresh below, like every slot already held.
            Mark(
                bindings: manifest.Bindings,
                read: false
            );

            if (m_manifest is { } previous) {
                Unmark(bindings: previous.Bindings);
            }

            m_manifest = manifest;
        }

        RefreshSlots(everything: true, moved: default, startsInterval: true);
        Delivered?.Invoke();
    }
    /// <summary>Refreshes the slots a state delivery moved, at the tick boundary: the slots bound to a row the stamp
    /// names, and every slot whose trait-bearing cell has not come to rest.</summary>
    /// <param name="stamp">The delivery's stamp.</param>
    /// <param name="notifyDelivery">Whether this refresh completes the delivery; a client receiving field cells in the following snapshot defers it.</param>
    /// <remarks>A delivery at the tick already held (a paused world's edit) starts no interval
    /// (<see cref="WorldSessionMirror.StartsInterval"/>, the rule every per-image endpoint reads): the engine ticks a
    /// frame presents between stay where they were, and every slot moving or read keeps its previous endpoint and takes
    /// the fresh value as its current one, so neither the presented values nor <see cref="Presented"/> snap.</remarks>
    public void Refresh(in WorldStateStamp stamp, bool notifyDelivery = true) {
        RefreshAt(
            engineTick: stamp.EngineTick,
            everything: (stamp.Everything && !stamp.ArenaValues),
            moved: (stamp.ArenaValues ? default : stamp.MovedRows.Span),
            tick: stamp.Tick
        );
        if (notifyDelivery) { Delivered?.Invoke(); }
    }
    /// <summary>Refreshes the slots a snapshot image moved: the slots bound to rows whose values arrive beside the
    /// document rather than in it (a field row or a document row, whose cells the snapshot carries
    /// (<see cref="WorldDocumentStateView.ApplyCells"/>), or an action-state row), and every slot whose
    /// trait-bearing cell has not come to rest, so an eased cell follows its clock until it rests.</summary>
    /// <param name="tick">The image's completed tick.</param>
    /// <param name="engineTick">The image's completed engine tick.</param>
    /// <param name="moved">The catalog ordinals of the rows whose values the image moved; a row no slot reads reads
    /// nothing, and an ordinal named twice is read once.</param>
    /// <remarks>This is the image's one refresh, so every slot it moves shares one interval decision
    /// (<see cref="WorldSessionMirror.StartsInterval"/>): an image at a later tick starts an interval and reads its rows at
    /// that tick, and an image at the tick already held (a paused world's edit, or the snapshot following a state
    /// delivery at its tick) re-reads its rows and every moving slot in place, keeping their previous endpoints. An image
    /// behind the tick held reads at the tick held. An image at the tick held that moved no row reads nothing.</remarks>
    public void Advance(ulong tick, ulong engineTick, ReadOnlySpan<int> moved = default) {
        var held = (m_ticked && (tick <= m_tick));

        if (!held || !moved.IsEmpty) {
            RefreshAt(
                engineTick: engineTick,
                everything: false,
                moved: moved,
                tick: (held ? m_tick : tick)
            );
        }

        Delivered?.Invoke();
    }
    /// <summary>Presents every moving slot at the frame's position between the previous tick and the current one: a
    /// slot whose sample names its exact rate (<see cref="WorldStateSample.PerSecond"/>) run back from its current value
    /// at that rate, any other blended from its previous value to its current one.</summary>
    /// <param name="fraction">The frame's interpolation fraction in <c>[0, 1]</c>; an offscreen capture passes 1.</param>
    public void Apply(float fraction) {
        var clamped = Math.Clamp(
            max: 1f,
            min: 0f,
            value: fraction
        );
        // The seconds from the frame's moment to the current tick's.
        var remaining = (((m_engineTick - m_previousEngineTick) * (1d - clamped)) / FixedTickConversion.TicksPerSecond);

        m_appliedFraction = clamped;

        for (var index = 0; (index < m_movingCount); index++) {
            ref var slot = ref m_slots[m_moving[index]];

            slot.Presented = ((slot.Sample.PerSecond != 0d)
                ? (slot.Current - (slot.Sample.PerSecond * remaining))
                : (slot.Previous + ((slot.Current - slot.Previous) * clamped))
            );
        }
    }
    /// <summary>Returns the engine tick a frame presents at a fraction between the previous refresh and the latest one,
    /// the moment <see cref="Apply"/> presents every moving slot at: <see cref="PreviousEngineTick"/> at zero and
    /// <see cref="EngineTick"/> at one. It is the one presentation clock a frame's time is read from, a function of
    /// the delivered ticks and the frame's fraction alone, so an offscreen capture, which pins the fraction to one,
    /// presents exactly the delivered engine tick.</summary>
    /// <param name="fraction">The frame's interpolation fraction in <c>[0, 1]</c>; a value outside it is
    /// clamped.</param>
    /// <returns>The presented engine tick, fractional between refreshes.</returns>
    public double PresentedEngineTick(float fraction) {
        var clamped = Math.Clamp(
            max: 1f,
            min: 0f,
            value: fraction
        );

        return (m_previousEngineTick + ((m_engineTick - m_previousEngineTick) * ((double)clamped)));
    }
    /// <summary>Returns the value <see cref="Revision"/> held when a slot's current sample last changed, so a consumer
    /// that derived something from a known set of slots re-derives it only when one of them moved since the revision it
    /// derived at.</summary>
    /// <param name="slot">The slot's index, or -1, which never changed.</param>
    /// <returns>The revision of the slot's last change; zero when its sample never changed from absent.</returns>
    public int Changed(int slot) => ((slot >= 0)
        ? m_slots[slot].Changed
        : 0
    );

    /// <summary>The number of latest slot changes <see cref="TryChangedSince"/> can name.</summary>
    public const int ChangeLogLength = 1024;

    // The slot each of the latest ChangeLogLength changes moved, addressed by the revision the change moved to.
    private readonly int[] m_changeLog = new int[ChangeLogLength];

    /// <summary>Lists the slots whose sample changed after a revision, one entry a change (a slot that changed twice is
    /// listed twice), so a consumer that indexes its holders by slot wakes only the holders of what moved rather than
    /// asking every holder for <see cref="Changed"/>.</summary>
    /// <param name="revision">The <see cref="Revision"/> the consumer last read through.</param>
    /// <param name="changed">The changed slots, appended in change order.</param>
    /// <returns><see langword="false"/> when more changes happened since <paramref name="revision"/> than the log
    /// holds (<see cref="ChangeLogLength"/>) or the revision is ahead of this mirror's; nothing is appended and the
    /// consumer treats every slot as changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="changed"/> is <see langword="null"/>.</exception>
    public bool TryChangedSince(int revision, List<int> changed) {
        ArgumentNullException.ThrowIfNull(argument: changed);

        var count = (m_revision - revision);

        if ((revision < 0) || (count < 0) || (count > ChangeLogLength)) {
            return false;
        }

        for (var at = (revision + 1); (at <= m_revision); at++) {
            changed.Add(item: m_changeLog[at & (ChangeLogLength - 1)]);
        }

        return true;
    }
    /// <summary>Reads a slot's presented number.</summary>
    /// <param name="slot">The slot's index, or -1, which reads nothing.</param>
    /// <param name="value">The presented number, or zero when the cell reads none.</param>
    /// <returns><see langword="true"/> when the cell reads a number.</returns>
    public bool TryNumber(int slot, out float value) {
        var resolved = TryValue(
            slot: slot,
            value: out var presented
        );

        value = ((float)presented);

        return resolved;
    }
    /// <summary>Reads a slot's presented number at full precision.</summary>
    /// <param name="slot">The slot's index, or -1, which reads nothing.</param>
    /// <param name="value">The presented number, or zero when the cell reads none.</param>
    /// <returns><see langword="true"/> when the cell reads a number.</returns>
    public bool TryValue(int slot, out double value) {
        if (slot < 0) {
            value = 0d;

            return false;
        }

        ref readonly var entry = ref m_slots[slot];

        value = (entry.HasNumber
            ? entry.Presented
            : 0d
        );

        return entry.HasNumber;
    }
    /// <summary>Reads a row slot's elements (<see cref="WorldStateConversion.Row"/>) as its last refresh read them.</summary>
    /// <param name="slot">The slot's index, or -1, which reads nothing.</param>
    /// <returns>The elements, cell <c>i</c> at element <c>i</c>; empty for -1, a slot of another conversion, or a row
    /// the installed document does not declare.</returns>
    public ReadOnlySpan<double> RowValues(int slot) => (((slot >= 0) && m_slots[slot].HasNumber)
        ? m_slots[slot].Elements
        : default);
    /// <summary>Reads a slot's current text.</summary>
    /// <param name="slot">The slot's index, or -1, which reads nothing.</param>
    /// <param name="value">The cell's text, or <see langword="null"/> when the cell holds no text.</param>
    /// <returns><see langword="true"/> when the cell holds text.</returns>
    public bool TryText(int slot, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out string? value) {
        var sample = Sample(slot: slot).Value;

        value = ((sample.HasValue && (sample.Kind == CellKind.Text))
            ? sample.AsText
            : null
        );

        return (value is not null);
    }
    /// <inheritdoc/>
    /// <remarks>Reads the cell's stored truth from the underlying state view as of the latest delivered tick, with no
    /// slot: a reader that wants the eased value of a cell it reads every frame registers a slot instead.</remarks>
    public bool TryRead(string row, string? key, out CellValue value) {
        value = default;

        if (string.IsNullOrEmpty(value: row) || !m_view.TryResolveRow(ordinal: out var ordinal, rowName: row) ||
            !m_view.TryRead(engineTick: Volatile.Read(location: ref m_engineTick), key: key.AsSpan(), ordinal: ordinal, sample: out var sample, target: true, tick: Volatile.Read(location: ref m_tick))) {
            return false;
        }

        value = sample.Value;
        return true;
    }
    /// <summary>Returns a state row's version (<see cref="IWorldStateView.RowVersion"/>), by name.</summary>
    /// <param name="rowName">The declared state row's name.</param>
    /// <returns>The version; zero when the installed layout declares no such row.</returns>
    public ulong RowVersion(string rowName) =>
        ((!string.IsNullOrEmpty(value: rowName) && m_view.TryResolveRow(ordinal: out var ordinal, rowName: rowName)) ? m_view.RowVersion(ordinal: ordinal) : 0UL);
    /// <inheritdoc/>
    bool IWorldScatterState.TryRead(string row, ulong id, out long value) => TryReadInt(index: id, rowName: row, value: out value);
    /// <summary>Reads an integer cell value by state row name and index key directly from the underlying state view
    /// (<see cref="IWorldStateView.TryReadIndex"/>).</summary>
    /// <param name="rowName">Declared keyed state row name.</param>
    /// <param name="index">The cell key's integer.</param>
    /// <param name="value">Read integer value when present.</param>
    /// <returns><see langword="true"/> when the row and key exist and hold an integer cell.</returns>
    public bool TryReadInt(string rowName, ulong index, out long value) {
        var tick = Volatile.Read(location: ref m_tick);
        var engineTick = Volatile.Read(location: ref m_engineTick);

        if (
            string.IsNullOrEmpty(value: rowName) ||
            !m_view.TryResolveRow(ordinal: out var ordinal, rowName: rowName) ||
            !m_view.TryReadIndex(engineTick: engineTick, index: index, ordinal: ordinal, sample: out var sample, target: false, tick: tick) ||
            !sample.Value.HasValue ||
            (sample.Value.Kind != CellKind.Int)
        ) {
            value = 0L;
            return false;
        }

        value = sample.Value.AsInt;
        return true;
    }
    /// <summary>Reads a slot's current color.</summary>
    /// <param name="slot">The slot's index, or -1, which reads nothing.</param>
    /// <param name="value">The color, or <see cref="Vector4.Zero"/> when the cell holds none.</param>
    /// <returns><see langword="true"/> when the cell holds a color.</returns>
    public bool TryColor(int slot, out Vector4 value) {
        if (slot < 0) {
            value = Vector4.Zero;

            return false;
        }

        ref readonly var entry = ref m_slots[slot];

        value = entry.Color;

        return entry.HasColor;
    }
    /// <summary>Returns a slot's current sample: the cell value read at the current tick, the row's envelope, and its
    /// motion.</summary>
    /// <param name="slot">The slot's index, or -1, which reads nothing.</param>
    /// <returns>The sample; its value holds no case when the slot is -1 or the row or cell does not resolve.</returns>
    public WorldStateSample Sample(int slot) => ((slot >= 0)
        ? m_slots[slot].Sample
        : default
    );
    /// <inheritdoc/>
    public bool TryClockPhase(WorldClock clock, out double phase) => TryClockPhase(clock: clock, delivered: false, phase: out phase);

    /// <summary>Gets or sets where the viewer this mirror presents for stands, in the world's coordinates: what a view
    /// clock measures (<see cref="WorldClockView"/>). The presentation that resolves the world's environment writes it
    /// from the frame's first view before it resolves; <see langword="null"/>, a mirror nothing has drawn from, reads
    /// no view clock.</summary>
    public System.Numerics.Vector3? ViewPoint { get; set; }

    private bool TryClockPhase(WorldClock clock, out double phase, bool delivered) {
        if (clock.View is { } view) {
            phase = ((ViewPoint is { } point) ? WorldClocks.Phase(point: point, view: view) : 0d);

            return ViewPoint.HasValue;
        }

        var slot = SlotOf(
            binding: WorldPresentationManifest.ClockBinding(clock: clock),
            conversion: WorldStateConversion.Number
        );

        phase = 0d;

        if ((slot < 0) || !m_slots[slot].HasNumber) {
            return false;
        }

        ref readonly var entry = ref m_slots[slot];
        var current = entry.Sample.Value;

        phase = WorldClockAnchor.ToTurn(phase: WorldClockAnchor.PhaseOf(kind: current.Kind, raw: current.Raw));

        if (delivered || !entry.Interpolates || (m_appliedFraction >= 1f)) {
            return true;
        }

        var previous = entry.PreviousValue;
        var start = WorldClockAnchor.ToTurn(phase: WorldClockAnchor.PhaseOf(kind: previous.Kind, raw: previous.Raw));
        // Subtract in raw precision before converting: a large whole part must never erase fractional clock bits.
        var distance = (((double)(((Int128)current.Raw) - previous.Raw)) / ((current.Kind == CellKind.Fixed) ? 65536d : 1d));

        phase = WorldClocks.Phase(value: (start + (distance * m_appliedFraction)));

        return true;
    }

    /// <summary>Returns the clock a keyed value reads and its phase as the mirror presents it: a tick clock's at the
    /// presented tick, a state clock's from its row's presented value (<see cref="WorldKeyResolver.TryPhase"/>).</summary>
    /// <param name="name">The clock's name.</param>
    /// <param name="clock">The clock, or <see langword="null"/> when the installed document names none.</param>
    /// <param name="phase">The phase, in <c>[0, 1)</c>, or zero when it reads none.</param>
    /// <param name="delivered">Read the delivered tick and current samples.</param>
    /// <returns><see langword="true"/> when the clock is named and its phase reads.</returns>
    public bool TryPhase(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldClock? clock, out double phase, bool delivered = false) {
        phase = 0d;
        m_keyed.IncrementShared();

        if (!delivered) { return TryReadPhase(clock: out clock, name: name, phase: out phase); }

        return (
            m_view.Manifest.TryClock(
            clock: out clock,
            name: name
        ) &&
            WorldKeyResolver.TryPhase(
            clock: clock,
            phase: out phase,
            source: (delivered ? m_deliveredClock : this)
        )
        );
    }
    /// <summary>Resolves a bindable scalar: its literal, its registered binding's presented number, or its keys at
    /// their clock's presented phase.</summary>
    /// <param name="scalar">The authored scalar.</param>
    /// <param name="fallback">The value when the literal is not finite, no registration records the binding, it reads
    /// no number, or the keys' clock reads no phase.</param>
    /// <param name="delivered">Read keys and bindings at the delivered tick.</param>
    /// <returns>The resolved scalar.</returns>
    public float Scalar(in BindableScalar scalar, float fallback, bool delivered = false) {
        if (scalar.Keys is { } keys) {
            return Keyed(
                angle: false,
                delivered: delivered,
                fallback: fallback,
                keys: keys
            );
        }

        if (scalar.State is { } binding) {
            return (TryScalarNumber(
                slot: SlotOf(
                    binding: in binding,
                    conversion: WorldStateConversion.Number
                ),
                value: out var bound,
                delivered: delivered
            )
                ? bound
                : fallback
            );
        }

        return (((scalar.Literal is { } literal) && float.IsFinite(f: literal))
            ? literal
            : fallback
        );
    }
    /// <summary>Resolves a bindable angle, in radians, as <see cref="Scalar"/> resolves its scalar form, its keys
    /// along the shorter arc.</summary>
    /// <param name="angle">The authored angle.</param>
    /// <param name="fallback">The angle, in radians, when its form reads none.</param>
    /// <returns>The angle's presented value, in radians.</returns>
    public float Angle(in BindableAngle angle, float fallback) {
        var value = angle.Value;

        if (value.Keys is { } keys) {
            return Keyed(
                angle: true,
                delivered: false,
                fallback: fallback,
                keys: keys
            );
        }

        return Scalar(
            fallback: fallback,
            scalar: in value
        );
    }

    // A keyed scalar or angle at its clock's phase: the two keys about the phase, each resolved (a key holding keys of
    // its own reads them at their own clock's phase), blended at the eased fraction. A track whose clock reads no phase
    // is the fallback.
    private float Keyed(WorldKeyTrack<BindableScalar> keys, float fallback, bool delivered, bool angle) {
        if (!TryPhase(
            clock: out var clock,
            name: keys.Clock,
            phase: out var phase,
            delivered: delivered
        )) {
            return fallback;
        }

        var (from, to, t) = WorldKeyResolver.Locate(
            phase: phase,
            span: clock.Span,
            track: keys
        );

        return WorldKeyResolver.Blend(
            angle: angle,
            from: KeyValue(angle: angle, delivered: delivered, fallback: fallback, value: keys.Keys[from].Value),
            t: t,
            to: KeyValue(angle: angle, delivered: delivered, fallback: fallback, value: keys.Keys[to].Value)
        );
    }
    private float KeyValue(in BindableScalar value, float fallback, bool delivered, bool angle) => ((value.Keys is { } nested)
        ? Keyed(angle: angle, delivered: delivered, fallback: fallback, keys: nested)
        : (value.Literal ?? fallback)
    );

    /// <summary>Resolves a bindable color: its literal, its registered binding's current color, or its keys at their
    /// clock's presented phase, blended in linear light.</summary>
    /// <param name="color">The authored color.</param>
    /// <param name="fallback">The color when the token is malformed, no registration records the binding, it holds
    /// no color, or the keys' clock reads no phase.</param>
    /// <param name="delivered">Read keys at the delivered tick; bound colors already hold delivered samples.</param>
    /// <returns>The color.</returns>
    public Vector4 Color(in BindableColor color, Vector4 fallback, bool delivered = false) {
        if (color.Keys is { } keys) {
            return (TryPhase(
                clock: out var clock,
                name: keys.Clock,
                phase: out var phase,
                delivered: delivered
            )
                ? WorldKeyResolver.Color(
                    fallback: fallback,
                    phase: phase,
                    span: clock.Span,
                    track: keys
                )
                : fallback
            );
        }

        if (color.State is { } binding) {
            return (TryColor(
                slot: SlotOf(
                    binding: in binding,
                    conversion: WorldStateConversion.Color
                ),
                value: out var bound
            )
                ? bound
                : fallback
            );
        }

        return (color.Literal ?? fallback);
    }
    /// <summary>Resolves a bindable direction: its literal, or its keys at their clock's presented phase, along the
    /// great circle.</summary>
    /// <param name="direction">The authored direction.</param>
    /// <param name="fallback">The direction when the keys' clock reads no phase.</param>
    /// <returns>The direction; a literal at its authored length, a keyed one of unit length.</returns>
    public Vector3 Direction(in BindableDirection direction, Vector3 fallback) {
        if (direction.Keys is { } keys) {
            return (TryPhase(
                clock: out var clock,
                name: keys.Clock,
                phase: out var phase
            )
                ? WorldKeyResolver.Direction(
                    phase: phase,
                    span: clock.Span,
                    track: keys
                )
                : fallback
            );
        }

        return (direction.Literal ?? fallback);
    }
    /// <summary>Resolves a bindable two-component vector: its literal, or its keys at their clock's presented
    /// phase.</summary>
    /// <param name="vector">The authored vector.</param>
    /// <param name="fallback">The vector when the keys' clock reads no phase.</param>
    /// <returns>The vector.</returns>
    public Vector2 Vector(in BindableVector2 vector, Vector2 fallback) {
        if (vector.Keys is { } keys) {
            return (TryPhase(
                clock: out var clock,
                name: keys.Clock,
                phase: out var phase
            )
                ? WorldKeyResolver.Vector(
                    phase: phase,
                    span: clock.Span,
                    track: keys
                )
                : fallback
            );
        }

        return (vector.Literal ?? fallback);
    }
    /// <summary>Resolves a bindable three-component vector: its literal, or its keys at their clock's presented phase,
    /// blended linearly.</summary>
    /// <param name="vector">The authored vector.</param>
    /// <param name="fallback">The vector when the keys' clock reads no phase.</param>
    /// <returns>The vector.</returns>
    public Vector3 Vector(in BindableVector3 vector, Vector3 fallback) {
        if (vector.Keys is { } keys) {
            return (TryPhase(
                clock: out var clock,
                name: keys.Clock,
                phase: out var phase
            )
                ? WorldKeyResolver.Vector(
                    phase: phase,
                    span: clock.Span,
                    track: keys
                )
                : fallback
            );
        }

        return (vector.Literal ?? fallback);
    }
    /// <summary>Returns a rate integrated from engine tick zero to the presented tick, reduced by a modulus: a literal
    /// rate as <see cref="PresentedTick.Integrate"/> integrates it, a rate keyed on a tick clock through each key
    /// segment's closed form (<see cref="WorldKeyResolver.Integrate"/>), so a drifting layer never jumps where a key
    /// changes its rate.</summary>
    /// <param name="rate">The rate, in units per second; a rate binds no state row and keys only on a tick clock,
    /// which the validator holds, and a form that breaks either integrates to zero.</param>
    /// <param name="modulus">The period the result is reduced by, in the rate's units; positive.</param>
    /// <returns>The reduced integral.</returns>
    public double Integrate(in BindableScalar rate, double modulus) {
        if (rate.Keys is { } keys) {
            m_keyed.IncrementShared();

            return ((m_view.Manifest.TryClock(
                clock: out var clock,
                name: keys.Clock
            ) && clock.IsTickClock)
                ? WorldKeyResolver.Integrate(
                    clock: clock,
                    modulus: modulus,
                    tick: ClockTick(name: keys.Clock),
                    track: keys
                )
                : 0d
            );
        }

        return (((rate.Literal is { } literal) && float.IsFinite(f: literal))
            ? Presented.Integrate(
                modulus: modulus,
                ratePerSecond: literal
            )
            : 0d
        );
    }
    /// <summary>Returns a two-component rate integrated from engine tick zero to the presented tick, each component
    /// reduced by a modulus, as <see cref="Integrate(in BindableScalar, double)"/> integrates a scalar rate.</summary>
    /// <param name="rate">The rate, in units per second.</param>
    /// <param name="modulus">The period each component is reduced by, in the rate's units; positive.</param>
    /// <returns>The reduced integral.</returns>
    public Vector2 Integrate(in BindableVector2 rate, double modulus) {
        if (rate.Keys is { } keys) {
            m_keyed.IncrementShared();

            if (!m_view.Manifest.TryClock(
                clock: out var clock,
                name: keys.Clock
            ) || !clock.IsTickClock) {
                return Vector2.Zero;
            }

            var tick = ClockTick(name: keys.Clock);

            return new Vector2(
                x: ((float)WorldKeyResolver.Integrate(
                    clock: clock,
                    modulus: modulus,
                    tick: tick,
                    track: keys,
                    value: static value => value.X
                )),
                y: ((float)WorldKeyResolver.Integrate(
                    clock: clock,
                    modulus: modulus,
                    tick: tick,
                    track: keys,
                    value: static value => value.Y
                ))
            );
        }

        if (rate.Literal is not { } literal) {
            return Vector2.Zero;
        }

        var presented = Presented;

        return new Vector2(
            x: ((float)presented.Integrate(
                modulus: modulus,
                ratePerSecond: literal.X
            )),
            y: ((float)presented.Integrate(
                modulus: modulus,
                ratePerSecond: literal.Y
            ))
        );
    }

    /// <summary>Gets how many keyed values the mirror has resolved (<see cref="KeyedResolutions"/>).</summary>
    public long KeyedResolutionCount => m_keyed.Value;

    /// <inheritdoc/>
    public bool TryRead(WorkKind kind, out long value) => (WorkCounterSources.TryReadSingle(
        count: in m_reads,
        declared: Reads,
        kind: kind,
        value: out value
    ) || WorkCounterSources.TryReadSingle(
        count: in m_keyed,
        declared: KeyedResolutions,
        kind: kind,
        value: out value
    ));

    // Moves the delivered engine tick forward, keeping the one it replaces as the tick a moving slot's previous sample
    // holds. An engine tick behind the latest one (a restored checkpoint) starts again from itself.
    private void MoveEngineTick(ulong engineTick) {
        m_previousEngineTick = ((m_ticked && (engineTick >= m_engineTick))
            ? m_engineTick
            : engineTick
        );
        m_engineTick = engineTick;
        m_ticked = true;
    }
    private static void Remove(int[] list, ref int count, int slot) {
        for (var index = 0; (index < count); index++) {
            if (list[index] == slot) {
                list[index] = list[--count];

                return;
            }
        }
    }
    // Counts one more registration of each binding, allocating a slot for a binding no slot reads yet; a binding's first
    // registration moves the generation. read says whether a new slot is read now or by the install's refresh that
    // follows.
    private void Mark(ReadOnlySpan<WorldPresentationBinding> bindings, bool read) {
        using var gate = m_slotGate.EnterScope();

        // A manifest has one entry per distinct binding and conversion. Its first
        // install is a lower bound on the final slot count, even with live holders.
        if (!read && (m_slotCount == 0) && (bindings.Length > m_slots.Length)) { ReserveSlots(capacity: Math.Max(8, bindings.Length)); }
        foreach (ref readonly var entry in bindings) {
            if (!m_slotByBinding.TryGetValue(
                key: (entry.Binding, entry.Conversion),
                value: out var slot
            )) {
                slot = Allocate(
                    binding: entry.Binding,
                    conversion: entry.Conversion,
                    read: read
                );
            }

            if (m_slots[slot].Registrations++ == 0) {
                m_generation++;
            }
        }
    }
    // Counts one registration fewer of each binding: a slot left with none moves the generation, and retires unless a
    // holder reads it.
    private void Unmark(ReadOnlySpan<WorldPresentationBinding> bindings) {
        using var gate = m_slotGate.EnterScope();

        foreach (ref readonly var entry in bindings) {
            if (!m_slotByBinding.TryGetValue(
                key: (entry.Binding, entry.Conversion),
                value: out var slot
            )) {
                continue;
            }

            ref var registered = ref m_slots[slot];

            if (--registered.Registrations > 0) {
                continue;
            }

            m_generation++;

            if (registered.Holders == 0) {
                Retire(slot: slot);
            }
        }
    }
    // A seat can register extra bindings after Install. Grow the directory without
    // copying the manifest's records. Small camera-only mirrors start with a short page.
    private sealed class SlotPages {
        private const int Shift = 7;
        private const int Size = (1 << Shift);
        private Slot[][] m_pages = [];

        public int Length { get; private set; }
        public ref Slot this[int slot] => ref m_pages[slot >> Shift][slot & (Size - 1)];

        public void Reserve(int capacity) {
            Array.Resize(array: ref m_pages, newSize: (((capacity - 1) >> Shift) + 1));
            if ((Length > 0) && (Length < Size)) {
                Array.Resize(array: ref m_pages[0], newSize: Math.Min(capacity, Size));
            }
            Length = capacity;
        }

        public void EnsurePage(int slot) {
            if ((slot & (Size - 1)) == 0) { m_pages[slot >> Shift] ??= new Slot[Math.Min(Size, Length)]; }
        }
    }

    private void ReserveSlots(int capacity) {
        // Keep the numeric columns and page directory geometric. Only slots actually
        // claimed by a manifest, a registration or a holder need a record.
        capacity = Math.Max(8, checked((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)capacity)));
        m_slots.Reserve(capacity: capacity);
        Array.Resize(array: ref m_nextSlotOfOrdinal, newSize: capacity);
        Array.Resize(array: ref m_moving, newSize: capacity);
        Array.Resize(array: ref m_restless, newSize: capacity);
        Array.Resize(array: ref m_restlessNext, newSize: capacity);
        Array.Resize(array: ref m_free, newSize: capacity);
    }

    private int Allocate(in StateBinding binding, WorldStateConversion conversion, bool read = true) {
        int slot;

        if (m_freeCount > 0) {
            slot = m_free[--m_freeCount];
        } else {
            if (m_slotCount == m_slots.Length) {
                ReserveSlots(capacity: Math.Max(val1: 8, val2: (m_slots.Length * 2)));
            }

            m_slots.EnsurePage(slot: m_slotCount);
            slot = m_slotCount++;
        }

        m_slots[slot] = new Slot {
            Binding = binding,
            Conversion = conversion,
            Ordinal = -1,
        };
        m_slotByBinding[(binding, conversion)] = slot;
        Link(slot: slot);

        if (!read) {
            return slot;
        }

        Read(slot: slot);

        if (m_slots[slot].Sample.Motion != WorldStateMotion.Still) {
            m_restless[m_restlessCount++] = slot;
        }

        return slot;
    }
    private void Link(int slot) {
        ref var entry = ref m_slots[slot];

        m_nextSlotOfOrdinal[slot] = -1;

        if (!m_view.TryResolveRow(
            ordinal: out var ordinal,
            rowName: entry.Binding.Row
        )) {
            return;
        }

        if (ordinal >= m_firstSlotByOrdinal.Length) {
            var previous = m_firstSlotByOrdinal.Length;

            Array.Resize(
                array: ref m_firstSlotByOrdinal,
                newSize: Math.Max(
                val1: (ordinal + 1),
                val2: (previous * 2)
            )
            );
            m_firstSlotByOrdinal.AsSpan(start: previous).Fill(value: -1);
        }

        entry.Ordinal = ordinal;
        m_nextSlotOfOrdinal[slot] = m_firstSlotByOrdinal[ordinal];
        m_firstSlotByOrdinal[ordinal] = slot;

        // A row slot's elements are sized once, when the slot is linked to an installed row, so a refresh allocates
        // nothing.
        if (entry.Conversion == WorldStateConversion.Row) {
            var length = m_view.RowLength(ordinal: ordinal);

            if (entry.Elements?.Length != length) {
                entry.Elements = new double[length];
            }
        }
    }
    private void Retire(int slot) {
        ref var entry = ref m_slots[slot];
        var ordinal = entry.Ordinal;

        if (ordinal >= 0) {
            if (m_firstSlotByOrdinal[ordinal] == slot) {
                m_firstSlotByOrdinal[ordinal] = m_nextSlotOfOrdinal[slot];
            } else {
                for (var previous = m_firstSlotByOrdinal[ordinal]; (previous >= 0); previous = m_nextSlotOfOrdinal[previous]) {
                    if (m_nextSlotOfOrdinal[previous] == slot) {
                        m_nextSlotOfOrdinal[previous] = m_nextSlotOfOrdinal[slot];

                        break;
                    }
                }
            }
        }

        _ = m_slotByBinding.TryRemove(key: (entry.Binding, entry.Conversion), value: out _);
        Remove(
            count: ref m_movingCount,
            list: m_moving,
            slot: slot
        );
        Remove(
            count: ref m_restlessCount,
            list: m_restless,
            slot: slot
        );
        m_nextSlotOfOrdinal[slot] = -1;
        entry = new Slot {
            Free = true,
            Ordinal = -1,
        };
        m_free[m_freeCount++] = slot;
    }
    // The one door a delivery's refresh passes (Refresh, Advance): it decides once whether the delivery starts an
    // interval, so no slot of one tick is shifted twice and no slot read at the tick held loses its previous endpoint.
    // An install starts one too, so a refresh at the installed tick holds the interval the install began.
    private void RefreshAt(ulong tick, ulong engineTick, bool everything, ReadOnlySpan<int> moved) {
        var startsInterval = WorldSessionMirror.StartsInterval(heldTick: m_tick, started: m_ticked, tick: tick);

        m_tick = tick;
        if (startsInterval) { MoveEngineTick(engineTick: engineTick); }
        RefreshSlots(everything: everything, moved: moved, startsInterval: startsInterval);
    }
    private void RefreshSlots(bool everything, ReadOnlySpan<int> moved, bool startsInterval) {
        m_refreshSerial++;

        if (startsInterval) {
            // A slot that moved last tick and is not read again this one has come to rest on its current sample.
            for (var index = 0; (index < m_movingCount); index++) {
                ref var slot = ref m_slots[m_moving[index]];

                slot.Previous = slot.Current;
                slot.PreviousValue = slot.Sample.Value;
                slot.Presented = slot.Current;
            }

            m_movingCount = 0;
        } else {
            // At the tick already held the interval under way goes on: every slot moving through it stays in the list,
            // read again in place (once this refresh, as Touch reads), keeping its previous endpoint.
            m_holdingInterval = true;
            for (var index = 0; (index < m_movingCount); index++) {
                var slot = m_moving[index];

                m_slots[slot].ReadSerial = m_refreshSerial;
                Read(slot: slot);
            }
        }

        if (everything) {
            for (var slot = 0; (slot < m_slotCount); slot++) {
                if (!m_slots[slot].Free) {
                    Touch(slot: slot);
                }
            }
        } else {
            foreach (var ordinal in moved) {
                if (((uint)ordinal) >= ((uint)m_firstSlotByOrdinal.Length)) {
                    continue;
                }

                for (var slot = m_firstSlotByOrdinal[ordinal]; (slot >= 0); slot = m_nextSlotOfOrdinal[slot]) {
                    Touch(slot: slot);
                }
            }

            for (var index = 0; (index < m_restlessCount); index++) {
                Touch(slot: m_restless[index]);
            }
        }

        var restless = 0;

        for (var index = 0; (index < m_movingCount); index++) {
            var slot = m_moving[index];

            if (m_slots[slot].Sample.Motion != WorldStateMotion.Still) {
                m_restlessNext[restless++] = slot;
            }
        }

        // Every read slot entered the moving list; keep only those whose presented value moves between ticks.
        var moving = 0;

        for (var index = 0; (index < m_movingCount); index++) {
            var slot = m_moving[index];
            ref var entry = ref m_slots[slot];

            if (
                entry.Interpolates &&
                ((entry.Previous != entry.Current) || !entry.PreviousValue.Equals(other: entry.Sample.Value))
            ) {
                m_moving[moving++] = slot;
            } else {
                entry.Previous = entry.Current;
                entry.PreviousValue = entry.Sample.Value;
                entry.Presented = entry.Current;
            }
        }

        m_movingCount = moving;
        (m_restless, m_restlessNext) = (m_restlessNext, m_restless);
        m_restlessCount = restless;
        m_holdingInterval = false;
    }
    // Reads a slot once per refresh, and queues it for the restless and moving passes that follow.
    private void Touch(int slot) {
        ref var entry = ref m_slots[slot];

        if (entry.ReadSerial == m_refreshSerial) {
            return;
        }

        entry.ReadSerial = m_refreshSerial;
        Read(slot: slot);
        m_moving[m_movingCount++] = slot;
    }
    private void Read(int slot) {
        var revision = m_revision;

        ReadSlot(slot: slot);
        // Each change moves the revision by exactly one, so the revision itself addresses the log.
        if (m_revision != revision) {
            m_changeLog[m_revision & (ChangeLogLength - 1)] = slot;
        }
    }
    private void ReadSlot(int slot) {
        ref var entry = ref m_slots[slot];

        if (entry.Conversion == WorldStateConversion.Row) {
            ReadRow(entry: ref entry);

            return;
        }

        var hadNumber = entry.HasNumber;
        var previousMotion = entry.Sample.Motion;
        var previousValue = entry.Sample.Value;
        // At the tick already held, the previous endpoint and value stay those of the interval under way.
        var holding = (m_holdingInterval && hadNumber);
        var interpolated = entry.Interpolates;

        if (!holding) { entry.Previous = entry.Current; }

        if (
            (entry.Ordinal < 0) ||
            !m_view.TryRead(
            engineTick: m_engineTick,
            key: entry.Binding.Key,
            ordinal: entry.Ordinal,
            sample: out var sample,
            target: entry.Binding.Target,
            tick: m_tick
        )
        ) {
            sample = default;
        }

        m_reads.IncrementShared();
        entry.Sample = sample;
        if (!holding) { entry.PreviousValue = (hadNumber ? previousValue : sample.Value); }
        entry.HasNumber = WorldStateReader.TryNumber(
            number: out var number,
            value: sample.Value
        );
        entry.Current = number;

        // A slot never read, or whose last read held no number, has nothing to interpolate from: it presents its
        // first number whole rather than easing in from zero.
        if (!hadNumber) {
            entry.Previous = entry.Current;
        }

        entry.Interpolates = (
            (holding && interpolated) ||
            (sample.Motion is WorldStateMotion.Easing or WorldStateMotion.Advancing) ||
            (previousMotion is WorldStateMotion.Easing or WorldStateMotion.Advancing)
        );
        var color = default(DisplayColor);

        entry.HasColor = (
            (entry.Conversion == WorldStateConversion.Color) &&
            sample.Value.HasValue &&
            (sample.Value.Kind == CellKind.Text) &&
            HexColor.TryParseRgba(
            color: out color,
            value: sample.Value.AsText
        )
        );
        entry.Color = color.Rgba;
        entry.Presented = entry.Current;

        if (
            (entry.Previous != entry.Current) ||
            !previousValue.Equals(other: sample.Value)
        ) {
            m_revision++;
            entry.Changed = m_revision;

            if (entry.Conversion == WorldStateConversion.Color) {
                m_colorRevision++;
            }
        }
    }
    // Reads every element of a row slot through the view's whole-row read, as one read. The slot presents its current
    // elements whole, never interpolated, and stays restless while any cell is still moving.
    private void ReadRow(ref Slot entry) {
        var elements = (entry.Elements ?? []);
        var motion = WorldStateMotion.Still;
        var changed = false;

        if (entry.Ordinal >= 0) {
            changed = m_view.ReadRow(
                elements: elements,
                engineTick: m_engineTick,
                motion: out motion,
                ordinal: entry.Ordinal,
                target: entry.Binding.Target,
                tick: m_tick
            );
        } else if (elements.AsSpan().ContainsAnyExcept(value: 0d)) {
            Array.Clear(array: elements);
            changed = true;
        }

        m_reads.IncrementShared();
        entry.HasNumber = (entry.Ordinal >= 0);
        entry.Interpolates = false;
        entry.Sample = new WorldStateSample(
            Max: null,
            Min: null,
            Motion: motion,
            Value: default
        );
        if (
            changed ||
            (entry.Changed == 0)
        ) {
            m_revision++;
            entry.Changed = m_revision;
        }
    }

    private struct Slot {
        public StateBinding Binding;
        public int Changed;
        public Vector4 Color;
        public WorldStateConversion Conversion;
        public double Current;
        public double[]? Elements;
        public bool Free;
        public bool HasColor;
        public bool HasNumber;
        public int Holders;
        public bool Interpolates;
        public int Ordinal;
        public double Presented;
        public double Previous;
        public CellValue PreviousValue;
        public int ReadSerial;
        public int Registrations;
        public WorldStateSample Sample;
    }
}
