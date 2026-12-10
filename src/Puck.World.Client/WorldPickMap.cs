using System.Globalization;
using Puck.SdfVm;

namespace Puck.World.Client;

/// <summary>The placement or body a rendered instance stands for. Presentation-only; a pick never grants authority
/// to edit or move this identity.</summary>
/// <param name="Placement">The placement id, or null for a body-rooted stamp. A card back a recipient's view deals
/// for a withheld cell is a look and no target, so it is held as its deal template's id
/// (<see cref="WorldPlacementDeal.PickedId"/>).</param>
/// <param name="BodyIndex">The stamped body index, or null for a placement.</param>
public sealed record WorldPickTarget(string? Placement, int? BodyIndex) {
    private readonly string? m_placement = WorldPlacementDeal.PickedId(id: Placement);

    /// <summary>Gets the picked placement id: a card back's template, or the row itself.</summary>
    public string? Placement { get => m_placement; init => m_placement = WorldPlacementDeal.PickedId(id: value); }
    /// <summary>Gets the prototype id captured by this emission, or null when the host has no prototype.</summary>
    public string? Prototype { get; init; }
    /// <summary>Gets a static placement's deterministic lattice occurrence ordinal, or null when the identity names
    /// the row or body as a whole.</summary>
    public int? Occurrence { get; init; }
    /// <summary>Gets a streamed scatter instance's id (<see cref="WorldScatterInstance.Id"/>), the key its placement's
    /// <see cref="WorldPlacementScatter.StateTable"/> reads it under in invariant decimal, or null for anything else.</summary>
    public ulong? Scatter { get; init; }
    /// <summary>Gets the transform slots reserved by this live stamp registration, or zero for a static placement.</summary>
    public int CreationSlots { get; init; }

    /// <summary>Gets the target's name as a report prints it, in space-separated <c>key=value</c> pairs: the placement
    /// (with its lattice occurrence after <c>#</c>) or the body, a streamed scatter instance's id, and the creation its
    /// emission captured; empty for a target that names none of them.</summary>
    public string Name => string.Join(separator: ' ', values: new[] {
        ((Placement is { } placement) ? string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"placement={placement}{((Occurrence is { } occurrence) ? $"#{occurrence.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}" : string.Empty)}") : null),
        ((BodyIndex is { } body) ? string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"body={body}") : null),
        ((Scatter is { } scatter) ? string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"scatter={scatter}") : null),
        ((Prototype is { } prototype) ? $"creation={prototype}" : null),
    }.Where(predicate: static part => (part is not null)));
}
/// <summary>Keeps the owner list beside a bounded-volume list (<see cref="Puck.SdfVm.SdfFrame.VolumeOwners"/>), index
/// for index.</summary>
internal static class WorldVolumeOwners {
    /// <summary>Names every volume appended since the owner list was last filled.</summary>
    /// <param name="owners">The owner list, never longer than the volume list.</param>
    /// <param name="count">The volume list's count after the append.</param>
    /// <param name="owner">The identity the appended volumes stand for.</param>
    public static void Fill(List<object?> owners, int count, object? owner) {
        while (owners.Count < count) { owners.Add(item: owner); }
    }
}
/// <summary>Builds the host lookup alongside program emission and publishes immutable snapshots for delayed GPU
/// picks. Several SDF ordinals can name one placement, and meshes use their own draw ordinal table.</summary>
public sealed class WorldPickMapBuilder {
    private readonly Dictionary<int, WorldPickTarget> m_instances = [];
    private readonly List<WorldPickTarget?> m_meshes = [];
    private readonly Dictionary<(string Prototype, int Material), int> m_materials = [];

    private WorldPickMap? m_snapshot;
    private IReadOnlyList<WorldPickTarget?>? m_pool;

    /// <summary>Starts a program rebuild; previously published snapshots remain valid.</summary>
    public void Clear() {
        m_instances.Clear();
        m_meshes.Clear();
        m_materials.Clear();
        m_snapshot = null;
    }
    /// <summary>Forgets the static mesh draws, which the emission that owns them names again from zero. The instances
    /// and materials stand: their ordinals and ids are seats (<see cref="Puck.SignedDistance.SdfProgramSegments"/>), so an emission names
    /// its own over whatever held them, and one no emission names again belongs to nothing drawn.</summary>
    public void ClearMeshes() {
        m_meshes.Clear();
        m_snapshot = null;
    }
    /// <summary>Names the half-open SDF instance range emitted for one placement or stamped body.</summary>
    /// <param name="first">The first ordinal.</param>
    /// <param name="end">The exclusive end ordinal.</param>
    /// <param name="target">The host identity.</param>
    public void Instances(int first, int end, WorldPickTarget target) {
        for (var index = first; (index < end); index++) {
            m_instances[index] = target;
        }
        m_snapshot = null;
    }
    /// <summary>Names the half-open static mesh draw range emitted for one placement.</summary>
    /// <param name="first">The first draw ordinal.</param>
    /// <param name="end">The exclusive end ordinal.</param>
    /// <param name="target">The placement identity.</param>
    public void Meshes(int first, int end, WorldPickTarget target) {
        while (m_meshes.Count < end) {
            m_meshes.Add(item: null);
        }
        for (var index = first; (index < end); index++) {
            m_meshes[index] = target;
        }
        m_snapshot = null;
    }
    /// <summary>Names each registered material by its prototype's palette address. Palette entries have no authored
    /// name, so this existing row address identifies the material without introducing another authoring field.</summary>
    /// <param name="prototype">The prototype id.</param>
    /// <param name="ids">The program material ids in palette-slot order.</param>
    public void Materials(string prototype, ReadOnlySpan<int> ids) {
        for (var slot = 0; (slot < ids.Length); slot++) {
            var key = (prototype, ids[slot]);

            if (!m_materials.ContainsKey(key: key)) {
                m_materials[key] = slot;
                m_snapshot = null;
            }
        }
    }
    /// <summary>Returns the immutable table of this program's SDF instances and its static then pooled mesh draws.
    /// A pool retains the list reference while only poses change, so those frames allocate nothing here.</summary>
    /// <param name="pool">The immutable pool mesh identities in draw order.</param>
    /// <returns>The captured lookup.</returns>
    public ISdfPickMap Snapshot(IReadOnlyList<WorldPickTarget?> pool) {
        if ((m_snapshot is null) || !ReferenceEquals(objA: m_pool, objB: pool)) {
            m_pool = pool;
            m_snapshot = new WorldPickMap(instances: new Dictionary<int, WorldPickTarget>(dictionary: m_instances),
                meshes: [.. m_meshes, .. pool], materials: new Dictionary<(string Prototype, int Material), int>(dictionary: m_materials));
        }
        return m_snapshot;
    }

    private sealed class WorldPickMap(Dictionary<int, WorldPickTarget> instances, WorldPickTarget?[] meshes, Dictionary<(string Prototype, int Material), int> materials) : ISdfPickMap {
        // The label is written when a pick asks for it; a rebuilt emission stores only the palette slot.
        public bool TryWriteMaterialName(uint identity, int material, Span<char> destination, out int written) {
            written = 0;

            return (Resolve(identity: identity) is WorldPickTarget { Prototype: { } prototype }) &&
                materials.TryGetValue(key: (prototype, material), value: out var slot) &&
                destination.TryWrite(provider: CultureInfo.InvariantCulture, charsWritten: out written, handler: $"{prototype}.palette[{slot}]");
        }
        public string? Name(uint identity) => ((Resolve(identity: identity) is { } target) ? NameOf(target: target) : null);
        public string? NameOf(object target) => ((target is WorldPickTarget { Name: { Length: > 0 } name }) ? name : null);
        public object? Resolve(uint identity) {
            var source = SdfVisibility.SourceOf(identity: identity);

            return SdfVisibility.KindOf(identity: identity) switch {
                SdfVisibilityKind.Sdf => instances.GetValueOrDefault(key: (((int)source) - 1)),
                SdfVisibilityKind.Mesh when (source < meshes.Length) => meshes[source],
                _ => null,
            };
        }
    }
}
