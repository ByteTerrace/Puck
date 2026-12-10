using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>
/// One holder's reads of a <see cref="WorldStateMirror"/>: the slots a body, a stamp registration or a seat reads
/// through, released together. A body's holder acquires the templates the presentation manifest records for what the
/// body wears when it arrives (<see cref="Arrive"/>), so its first frame reads slots the mirror already holds and
/// read at the tick boundary; any other read acquires its slot on first read. A reference's <c>$body</c> key names the
/// body the lease is bound to (<see cref="StateBinding.BodyKey"/>), so two bodies reading one authored reference read
/// two slots, and a lease bound to no body reads nothing through such a reference.
/// <para>
/// A slot is found by the authored object that names it — a reference or family string, compared by its text, or a
/// lane instruction's state payload, compared by reference — so a steady-state read costs one table probe and no
/// parse, and a recomposed document spelling the same reference reads the same slot. <see cref="Bind"/> to another
/// mirror or body, <see cref="Release"/>, and the first read after the mirror installs a document hand every slot back,
/// so the mirror retires the ones no other holder reads, and an installed document's own objects acquire afresh. A
/// lease is used on the thread that presents frames, like the mirror it reads.
/// </para>
/// </summary>
public sealed class WorldStateLease {
    private readonly Dictionary<(object Source, bool Target), int> m_slots = new(comparer: SourceComparer.Instance);
    private readonly List<int> m_templates = [];

    private bool m_arrived;
    private object? m_arrivedFirst;
    private object? m_arrivedSecond;

    private int m_bodyIndex = -1;

    private int m_installs;
    private WorldStateMirror? m_mirror;

    // What Changed last answered, and what it answered for: the mirror, its revision, and the version of the set of held
    // slots. Every read that adds, drops or replaces a held slot moves m_heldVersion, and a held slot's change stamp moves
    // only with the mirror's revision, so a repeat at the same revision and version has the same answer.
    private WorldStateMirror? m_changedMirror;
    private int m_changedRevision = -1;
    private int m_changedVersion = -1;
    private int m_changedValue;
    private int m_heldVersion;

    private sealed class SourceComparer : IEqualityComparer<(object Source, bool Target)> {
        public static readonly SourceComparer Instance = new();

        public bool Equals((object Source, bool Target) x, (object Source, bool Target) y) => (
            (x.Target == y.Target) &&
            (((x.Source is string left) && (y.Source is string right))
                ? string.Equals(
                    a: left,
                    b: right,
                    comparisonType: StringComparison.Ordinal
                )
                : ReferenceEquals(
                    objA: x.Source,
                    objB: y.Source
                ))
        );
        public int GetHashCode((object Source, bool Target) obj) => HashCode.Combine(
            value1: ((obj.Source is string text)
                ? string.GetHashCode(value: text.AsSpan())
                : RuntimeHelpers.GetHashCode(o: obj.Source)),
            value2: obj.Target
        );
    }

    /// <summary>Gets the latest <see cref="WorldStateMirror.Revision"/> at which a slot the lease holds changed its
    /// sample, so a holder that derived something from its reads derives it again only when one of its own rows
    /// moved; zero when it holds none.</summary>
    public int Changed {
        get {
            if (Current() is not { } mirror) {
                return 0;
            }

            if (
                ReferenceEquals(objA: mirror, objB: m_changedMirror) &&
                (mirror.Revision == m_changedRevision) &&
                (m_heldVersion == m_changedVersion)
            ) {
                return m_changedValue;
            }

            var changed = 0;

            foreach (var slot in m_slots.Values) {
                if (slot >= 0) {
                    changed = Math.Max(
                        val1: changed,
                        val2: mirror.Changed(slot: slot)
                    );
                }
            }

            foreach (var slot in m_templates) {
                changed = Math.Max(val1: changed, val2: mirror.Changed(slot: slot));
            }

            m_changedMirror = mirror;
            m_changedRevision = mirror.Revision;
            m_changedVersion = m_heldVersion;
            m_changedValue = changed;

            return changed;
        }
    }
    /// <summary>Gets the body a <c>$body</c> key names, or -1 when the lease reads for no body.</summary>
    public int BodyIndex => m_bodyIndex;
    /// <summary>Gets the number of references the lease has resolved, whether or not each resolved to a slot.</summary>
    public int Count => m_slots.Count;
    /// <summary>Gets the number of manifest templates the lease holds since its body last arrived.</summary>
    public int TemplateCount => m_templates.Count;
    /// <summary>Gets the mirror the lease reads, or <see langword="null"/> before the first <see cref="Bind"/>.</summary>
    public WorldStateMirror? Mirror => m_mirror;
    /// <summary>Gets a counter that moves whenever the set of slots the lease holds changes (a first read, an arrival,
    /// a release), so a consumer that indexed the lease's slots (<see cref="CopyHeld"/>) knows to index them again.</summary>
    public int HeldVersion => m_heldVersion;

    /// <summary>Appends every mirror slot the lease holds: each resolved reference's and each arrived template's. A
    /// slot held twice is appended twice.</summary>
    /// <param name="slots">The list the slots are appended to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="slots"/> is <see langword="null"/>.</exception>
    public void CopyHeld(List<int> slots) {
        ArgumentNullException.ThrowIfNull(argument: slots);

        foreach (var slot in m_slots.Values) {
            if (slot >= 0) {
                slots.Add(item: slot);
            }
        }

        slots.AddRange(collection: m_templates);
    }

    /// <summary>Points the lease at a mirror and a body. Binding to the mirror and body it already reads changes
    /// nothing; any other binding first releases every slot held.</summary>
    /// <param name="mirror">The mirror to read.</param>
    /// <param name="bodyIndex">The 0-based body a <c>$body</c> key names, or -1 for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mirror"/> is <see langword="null"/>.</exception>
    public void Bind(WorldStateMirror mirror, int bodyIndex) {
        ArgumentNullException.ThrowIfNull(argument: mirror);

        if (
            ReferenceEquals(
            objA: mirror,
            objB: m_mirror
        ) &&
            (bodyIndex == m_bodyIndex)
        ) {
            return;
        }

        Release();
        m_mirror = mirror;
        m_bodyIndex = bodyIndex;
        m_installs = mirror.Installs;
    }
    /// <summary>Acquires, for the lease's body, every template the mirror's manifest records under the document
    /// objects the body presents (<see cref="WorldPresentationManifest.TemplatesOf"/>), so the body's first frame reads
    /// slots the mirror already holds. Arriving again with the same objects, body and installed document changes
    /// nothing and allocates nothing; any other arrival first releases the templates held. A lease bound to no mirror
    /// acquires nothing, and a template whose <c>$body</c> key names a body the lease has none of is skipped.</summary>
    /// <param name="first">The first document object the body presents, such as its creation's
    /// <see cref="WorldPrototype"/> or the document, whose templates every body reads, or <see langword="null"/>. A
    /// composed creation (<see cref="WorldPrototype.ComposedFrom"/>) presents the templates of every row it was composed
    /// from.</param>
    /// <param name="second">The second document object, such as the body's <see cref="WorldLook"/>, or
    /// <see langword="null"/>.</param>
    public void Arrive(object? first, object? second) {
        if (
            (Current() is not { } mirror) ||
            (
                m_arrived &&
                ReferenceEquals(
                    objA: first,
                    objB: m_arrivedFirst
                ) &&
                ReferenceEquals(
                    objA: second,
                    objB: m_arrivedSecond
                )
            )
        ) {
            return;
        }

        ReleaseTemplates(mirror: mirror);
        m_arrived = true;
        m_arrivedFirst = first;
        m_arrivedSecond = second;

        var manifest = mirror.Manifest;

        // A composed creation is no row of the document: it carries the templates of the rows it was composed from.
        if (first is WorldPrototype { ComposedFrom: { } inputs }) {
            foreach (var input in inputs) {
                AcquireTemplates(templates: manifest.TemplatesOf(owner: input));
            }
        } else if (first is not null) {
            AcquireTemplates(templates: manifest.TemplatesOf(owner: first));
        }
        if (second is not null) {
            AcquireTemplates(templates: manifest.TemplatesOf(owner: second));
        }
    }
    /// <summary>Releases every slot the lease holds, its arrived templates among them, keeping its binding; the next
    /// read acquires afresh.</summary>
    public void Release() {
        if (m_mirror is { } mirror) {
            foreach (var slot in m_slots.Values) {
                if (slot >= 0) {
                    mirror.Release(slot: slot);
                }
            }

            ReleaseTemplates(mirror: mirror);
        }

        m_slots.Clear();
        m_heldVersion++;
    }
    /// <summary>Finds the slot the lease already resolved for an authored object, without acquiring one.</summary>
    /// <param name="source">The authored object naming the read: a string compared by its text, any other object by
    /// reference.</param>
    /// <param name="target">Whether the read is of the stored truth rather than the eased follower.</param>
    /// <param name="slot">The resolved slot, which is -1 when the object resolved to no slot; -1 when not found.</param>
    /// <returns><see langword="true"/> when the lease has resolved the object since the mirror's last install.</returns>
    public bool TryFind(object source, bool target, out int slot) {
        ArgumentNullException.ThrowIfNull(argument: source);

        _ = Current();

        if (m_slots.TryGetValue(
            key: (source, target),
            value: out slot
        )) {
            return true;
        }

        slot = -1;

        return false;
    }
    /// <summary>Returns the slot an already parsed row and key read through, acquiring it on first sight.</summary>
    /// <param name="source">The authored object naming the read: a string compared by its text, any other object by
    /// reference.</param>
    /// <param name="row">The row's name.</param>
    /// <param name="key">The cell key, which may be <see cref="StateBinding.BodyKey"/>, or
    /// <see langword="null"/> for the slot cell.</param>
    /// <param name="target">Whether the read is of the stored truth rather than the eased follower.</param>
    /// <returns>The slot, or -1 when the lease is unbound or the key names a body the lease has none of.</returns>
    public int Slot(object source, string row, string? key, bool target) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: row);

        _ = Current();

        if (m_slots.TryGetValue(
            key: (source, target),
            value: out var slot
        )) {
            return slot;
        }

        slot = Acquire(
            key: key,
            row: row,
            target: target
        );
        m_slots[(source, target)] = slot;
        m_heldVersion++;

        return slot;
    }
    /// <summary>Returns the slot an authored <c>state.&lt;row&gt;[.&lt;key&gt;][.$target]</c> reference reads
    /// through, parsing it once and acquiring it on first sight. A reference spelling <c>.$target</c> reads the truth
    /// whatever <paramref name="truth"/> says.</summary>
    /// <param name="reference">The authored reference.</param>
    /// <param name="truth">Whether the read is of the stored truth rather than the eased follower.</param>
    /// <returns>The slot, or -1 when the lease is unbound, the reference is no state binding, or its key names a body
    /// the lease has none of.</returns>
    public int Slot(string reference, bool truth) {
        ArgumentNullException.ThrowIfNull(argument: reference);

        _ = Current();

        if (m_slots.TryGetValue(
            key: (reference, truth),
            value: out var slot
        )) {
            return slot;
        }

        slot = (StateBinding.TryParse(
            binding: out var binding,
            token: reference
        )
            ? Acquire(
                key: binding.Key,
                row: binding.Row,
                target: (truth || binding.Target)
            )
            : -1
        );
        m_slots[(reference, truth)] = slot;
        m_heldVersion++;

        return slot;
    }
    /// <summary>Reads an authored reference's presented number.</summary>
    /// <param name="reference">The authored reference.</param>
    /// <param name="truth">Whether to read the stored truth rather than the eased follower.</param>
    /// <param name="value">The presented number; zero when the cell is absent or holds no number.</param>
    /// <returns><see langword="true"/> when the cell holds a number.</returns>
    public bool TryNumber(string reference, bool truth, out float value) => TryNumber(
        slot: Slot(
            reference: reference,
            truth: truth
        ),
        value: out value
    );
    /// <summary>Reads a slot of this lease's mirror as a presented number.</summary>
    /// <param name="slot">The slot, from <see cref="Slot(object, string, string?, bool)"/> or
    /// <see cref="Slot(string, bool)"/>; -1 reads nothing.</param>
    /// <param name="value">The presented number; zero when the slot is -1 or its cell holds no number.</param>
    /// <returns><see langword="true"/> when the cell holds a number.</returns>
    public bool TryNumber(int slot, out float value) => TrySlotNumber(
        delivered: false,
        slot: slot,
        value: out value
    );
    /// <summary>Reads a slot of this lease's mirror at its latest delivered tick without presentation interpolation.</summary>
    /// <param name="slot">The slot, from one of the <c>Slot</c> overloads; -1 reads nothing.</param>
    /// <param name="value">The delivered number; zero when the slot is -1 or its cell holds no number.</param>
    /// <returns><see langword="true"/> when the cell holds a number.</returns>
    public bool TryDeliveredNumber(int slot, out float value) => TrySlotNumber(
        delivered: true,
        slot: slot,
        value: out value
    );
    private bool TrySlotNumber(int slot, bool delivered, out float value) {
        if (
            (slot < 0) ||
            (m_mirror is not { } mirror)
        ) {
            value = 0f;

            return false;
        }

        return (delivered
            ? mirror.TryDeliveredNumber(
                slot: slot,
                value: out value
            )
            : mirror.TryNumber(
                slot: slot,
                value: out value
            ));
    }
    /// <summary>Resolves a bindable scalar for this lease's holder: a state binding reads through a slot the lease holds,
    /// so a watch indexing the lease (<see cref="CopyHeld"/>) learns when its cell moves, a <c>$body</c> key
    /// (<see cref="StateBinding.BodyKey"/>) naming the body the lease is bound to; a literal or keys on a clock read as
    /// the mirror resolves them (<see cref="WorldStateMirror.Scalar"/>).</summary>
    /// <param name="scalar">The authored scalar.</param>
    /// <param name="fallback">The value when the lease is unbound, it is bound to no body a <c>$body</c> key could
    /// name, or the scalar's form reads no number.</param>
    /// <param name="delivered">Whether to read at the delivered tick rather than the presented fraction.</param>
    /// <returns>The resolved scalar.</returns>
    public float Scalar(in BindableScalar scalar, float fallback, bool delivered = false) {
        if (Current() is not { } mirror) {
            return fallback;
        }

        if (scalar.State is not { } binding) {
            return mirror.Scalar(delivered: delivered, fallback: fallback, scalar: in scalar);
        }

        return (TrySlotNumber(
            delivered: delivered,
            slot: Slot(reference: scalar.Binding!, truth: binding.Target),
            value: out var value
        )
            ? value
            : fallback);
    }
    /// <summary>Returns a slot's current sample through this lease's mirror.</summary>
    /// <param name="slot">The slot, from one of the <c>Slot</c> overloads; -1 reads nothing.</param>
    /// <returns>The sample; its value holds no case when the slot is -1 or the cell does not resolve.</returns>
    public WorldStateSample Sample(int slot) => (((slot >= 0) && (m_mirror is { } mirror))
        ? mirror.Sample(slot: slot)
        : default
    );
    /// <summary>Reads an authored reference's current text.</summary>
    /// <param name="reference">The authored reference.</param>
    /// <param name="value">The text, or <see langword="null"/> when the cell holds none.</param>
    /// <returns><see langword="true"/> when the cell holds text.</returns>
    public bool TryText(string reference, [NotNullWhen(returnValue: true)] out string? value) {
        var slot = Slot(
            reference: reference,
            truth: false
        );

        if (
            (slot < 0) ||
            (m_mirror is not { } mirror)
        ) {
            value = null;

            return false;
        }

        return mirror.TryText(
            slot: slot,
            value: out value
        );
    }

    // The bound mirror, first releasing every slot when it has installed a document since the lease last looked.
    private WorldStateMirror? Current() {
        if (
            (m_mirror is { } mirror) &&
            (mirror.Installs != m_installs)
        ) {
            Release();
            m_installs = mirror.Installs;
        }

        return m_mirror;
    }
    private void AcquireTemplates(ReadOnlySpan<WorldPresentationBinding> templates) {
        foreach (ref readonly var template in templates) {
            var slot = Acquire(
                key: template.Binding.Key,
                row: template.Binding.Row,
                target: template.Binding.Target
            );

            if (slot >= 0) {
                m_templates.Add(item: slot);
                m_heldVersion++;
            }
        }
    }
    private void ReleaseTemplates(WorldStateMirror mirror) {
        foreach (var slot in m_templates) {
            mirror.Release(slot: slot);
        }

        m_templates.Clear();
        m_heldVersion++;
        m_arrived = false;
        m_arrivedFirst = null;
        m_arrivedSecond = null;
    }
    private int Acquire(string row, string? key, bool target) {
        if (
            (m_mirror is not { } mirror) ||
            !StateBinding.TryResolveBodyKey(
            bodyIndex: m_bodyIndex,
            key: key,
            resolved: out var resolved
        )
        ) {
            return -1;
        }

        return mirror.Acquire(
            binding: new StateBinding(
                Key: resolved,
                Row: row,
                Target: target
            ),
            conversion: WorldStateConversion.Number
        );
    }
}
