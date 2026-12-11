using System.Security.Cryptography;
using Puck.Abstractions.Memory;
using Puck.Assets;
using Puck.World.Authoring;
using Puck.World.Protocol;

namespace Puck.World;

public sealed partial class WorldDisclosureImages {
    // One audience's scene identity (SceneIdentity) and the parts it digests, filed under the audience key, which a
    // policy edit drops. While the same source document, arena and move sequence stand it is answered without reading
    // a row; while the frame identity also stands, only the scene rows the moves since Moves name (each row and the rows
    // whose policies read it) are read again, against the version and dependency versions each part was taken at, and
    // the pin is spelled again only when a part differs, so a tick that moved no scene input spells none.
    private sealed class SceneEntry {
        public WorldDefinition? Source;
        public StateArena? Arena;
        public long Moves = -1L;
        public ContentPin Frame;
        public ContentPin Identity;
        public byte[] Parts = [];
        public int PartsLength = -1;
        public int[] Rows = [];
        public ulong[] Versions = [];
        public ulong[] Dependencies = [];
        public object? RowsOf;
    }
    // Brings an entry whose source, store, definition and frame stand current to the store, from the rows that moved
    // since its place: a scene row answers differently only after its own version or one of its dependencies' moved,
    // so only the moved rows and the rows whose policies read them are read again, and the pin is spelled again only
    // when a part differs. False when the store cannot name the rows that moved (every version restarted), for a
    // whole reading.
    private bool AdvanceScene(SceneEntry entry, AudienceKey audience, StateArena arena, bool replica, ref WorldStateDisclosure.Observer observer) {
        var rows = entry.Rows;
        var moved = m_sceneMoved;
        var place = entry.Moves;

        moved.Clear();
        if ((entry.Versions.Length != rows.Length) || (entry.PartsLength != (SHA256.HashSizeInBytes + (rows.Length * ScenePartBytes))) ||
            !arena.TryReadMoves(ref place, moved)) { return false; }
        var affected = m_sceneAffected;

        affected.Clear();
        AddAffected(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(moved), int.MaxValue, affected);
        m_work.Add(RowVisits, affected.Count);
        Span<byte> part = stackalloc byte[ScenePartBytes];
        var changed = false;

        foreach (var row in affected.Members) {
            var index = Array.BinarySearch(rows, row);

            if (index < 0) { continue; }
            var version = arena.RowVersion(row);
            var dependencies = DependencyVersions(arena, row);

            if ((version == entry.Versions[index]) && (dependencies == entry.Dependencies[index])) { continue; }
            entry.Versions[index] = version; entry.Dependencies[index] = dependencies;
            WriteScenePart(part, audience, row, replica, ref observer);
            var held = entry.Parts.AsSpan(SHA256.HashSizeInBytes + (index * ScenePartBytes), ScenePartBytes);

            if (part.SequenceEqual(held)) { continue; }
            part.CopyTo(held);
            changed = true;
        }
        if (changed) { entry.Identity = ContentPin.Compute(entry.Parts.AsSpan(0, entry.PartsLength)); }
        entry.Moves = place;
        return true;
    }
    // One scene row's part of the identity: a marker byte and a digest slot, the slot left zero for a row the view reads
    // whole and the row's image digest otherwise. At a replica a row is included whenever the view observes, so
    // ReadsWhole is the observer's answer.
    private void WriteScenePart(Span<byte> part, AudienceKey audience, int row, bool replica, ref WorldStateDisclosure.Observer observer) {
        part.Clear();
        if (replica ? observer.ReadsWhole(row) : audience.View.ReadsWhole(row)) { part[0] = WholeMarker; return; }
        RowDigest(audience, row).CopyTo(part[1..]);
    }
    private const int ScenePartBytes = (1 + SHA256.HashSizeInBytes);
    private readonly List<int> m_sceneMoved = [];
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_sceneAffected = new();
    private readonly Dictionary<string, SceneEntry> m_scenes = new(comparer: StringComparer.Ordinal);
    // The rows a source document's scene reads by name (SceneInputRows), resolved once per source.
    private WorldDefinition? m_sceneRowsSource;
    private StateArena? m_sceneRowsArena;
    private int[] m_sceneRows = [];
    private const byte WholeMarker = 1;

    // The content identity of everything a scene drawn from this view's stream reads: the disclosed document less its
    // state rows (FrameIdentity: placements as this audience is dealt them, every other section, the field lattices),
    // and for each row the scene reads (SceneInputRows, and the rows the placements read) whether the view reads it
    // whole and, when it does not, the image it is delivered. Two views with equal identities at one delivery are
    // handed the same scene inputs at that delivery: a row both read whole carries the same cells, a row either does
    // not is compared by its image, and every filter a replica snapshot applies to the scene's channels (the field
    // cells by whole-row reading, the solid sizes by cell disclosure) answers alike for equal answers. Computed once
    // per audience while nothing it reads has moved, so the sessions of one audience share it.
    internal ContentPin SceneIdentity(WorldRecipientView view) {
        var audience = Audience(view);
        var arena = view.Arena;
        var source = view.Source;
        // Inside an open scope the identity is read from the store as it stands and no entry is read or kept.
        var settled = Settled(arena);
        var held = (settled ? m_scenes.GetValueOrDefault(audience.Text) : null);

        // Every structure or audience write moves a row's version with it, so the move sequence standing proves the
        // disclosure revision stands too; a policy edit drops every entry (Prepare).
        if ((held is not null) && (held.RowsOf is not null) && ReferenceEquals(held.Source, source) && ReferenceEquals(held.Arena, arena) &&
            (held.Moves == arena.MoveSequence)) {
            return held.Identity;
        }
        m_work.Count(SceneReadings);
        var definition = Framed(audience);
        var frame = definition.Frame;
        var replica = (view.Observes && (view.Ceiling == WorldDisclosureTier.Replica));
        var observer = view.Observer;

        // A row elsewhere in the arena moves the sequence on most ticks, so an entry whose frame stands is brought
        // current from the rows that moved since it was taken.
        if ((held is not null) && ReferenceEquals(held.Source, source) && ReferenceEquals(held.Arena, arena) && (held.Frame == frame) &&
            ReferenceEquals(held.RowsOf, definition) && AdvanceScene(held, audience, arena, replica, ref observer)) {
            return held.Identity;
        }
        var entry = (held ?? new SceneEntry());

        if (settled) { m_scenes[audience.Text] = entry; }
        // The rows follow the source and the placements' reads, which only a recomposed definition changes.
        if (!ReferenceEquals(entry.RowsOf, definition) || !ReferenceEquals(entry.Source, source)) { entry.Rows = SceneRows(view, definition); entry.RowsOf = definition; }
        // Each row takes a marker byte and a digest slot, left zero for a row read whole.
        var length = (SHA256.HashSizeInBytes * (1 + entry.Rows.Length)) + entry.Rows.Length;
        ArrayCapacity.EnsureScratch(ref m_sceneParts, length);
        var parts = m_sceneParts.AsSpan(0, length);
        parts.Clear();
        var at = 0;
        definition.FrameDigest.CopyTo(parts[at..]); at += SHA256.HashSizeInBytes;
        // The view's admissions are read once for the whole walk, at this one instant, never once a row.
        if (entry.Versions.Length != entry.Rows.Length) { entry.Versions = new ulong[entry.Rows.Length]; entry.Dependencies = new ulong[entry.Rows.Length]; }
        // Read before any row: a row that moves after this place is one the next pass visits.
        var moves = arena.MoveSequence;
        m_work.Add(RowVisits, entry.Rows.Length);
        for (var index = 0; index < entry.Rows.Length; index++) {
            var row = entry.Rows[index];
            entry.Versions[index] = arena.RowVersion(row);
            entry.Dependencies[index] = DependencyVersions(arena, row);
            WriteScenePart(parts.Slice(at, ScenePartBytes), audience, row, replica, ref observer);
            at += ScenePartBytes;
        }
        entry.Source = source; entry.Arena = arena; entry.Moves = moves;
        entry.Frame = frame;
        if ((entry.PartsLength != length) || !parts.SequenceEqual(entry.Parts.AsSpan(0, length))) {
            ArrayCapacity.EnsureLength(ref entry.Parts, length);
            parts.CopyTo(entry.Parts);
            entry.PartsLength = length;
            entry.Identity = ContentPin.Compute(parts);
        }
        return entry.Identity;
    }
    // SceneIdentity's scratch, reused across audiences and ticks.
    private byte[] m_sceneParts = [];
    // The first row the scene reads that this view does not read whole, by name, or null when it reads every one whole;
    // for an operator's read-back of why a view's scene differs from a whole reader's.
    internal string? FirstSceneRowWithheld(WorldRecipientView view) {
        foreach (var row in SceneRows(view, Framed(Audience(view)))) {
            if (!view.ReadsWhole(row)) { return view.Arena.Rows[row].Name.Value; }
        }
        return null;
    }
    // Whether the view reads whole every row the source's scene reads by name, the rows its placements alone read aside.
    internal bool ReadsSceneInputsWhole(WorldRecipientView view) {
        var observer = view.Observer;

        foreach (var row in SceneInputRows(view)) {
            if (!observer.ReadsWhole(row)) { return false; }
        }
        return true;
    }
    // The authored rows a scene reads, in row order: the source's scene input rows and the rows its placements read as
    // this audience is dealt them.
    private int[] SceneRows(WorldRecipientView view, AudienceDefinition definition) {
        var named = SceneInputRows(view);
        if (definition.FrameRowOrdinals.Length == 0) { return named; }
        var rows = new SortedSet<int>(named);
        rows.UnionWith(definition.FrameRowOrdinals);
        return [.. rows];
    }
    private int[] SceneInputRows(WorldRecipientView view) {
        var source = view.Source;
        var arena = view.Arena;
        if (ReferenceEquals(m_sceneRowsSource, source) && ReferenceEquals(m_sceneRowsArena, arena)) { return m_sceneRows; }
        var authored = source.AuthoredState.Count;
        var rows = new SortedSet<int>();
        foreach (var name in WorldSceneInputs.Rows(source)) {
            if (arena.Catalog.TryResolve(StateLane.Document, name, out var handle) && (handle.Ordinal < authored)) { rows.Add(handle.Ordinal); }
        }
        m_sceneRowsSource = source; m_sceneRowsArena = arena;
        return m_sceneRows = [.. rows];
    }
}

/// <summary>The state rows a scene drawn from a world's delivered document reads by name, beside the rows its placements
/// read (which the disclosure records as it deals them): every bindable and text-screen placeholder the document binds to
/// a cell (<see cref="WorldKeyedValues.BoundOf"/>), every field region's field rows and travel-resistance row, every
/// state cell a creation reads (<see cref="CreationRows"/>: its pose's drivers' signals and gates, its effectors' gates,
/// targets and the cells that select a target body, its size source, and every cell its palette binds, at each instance
/// a placement shows it at), and every state clock's row. Body poses, registers and facts cross in the
/// snapshot's body table, which a stream redacts by its world's observer disclosure, not by a row. A seat's input
/// publications are no scene input: only a seat's own client reads them (<c>WorldClient</c>, <c>WorldSeatBindings</c>),
/// never a scene emitter.</summary>
/// <remarks>This list is held by review: a new way for a scene to read a state row owes a term here,
/// since a scene shared between two streams is shared on the identity these rows feed
/// (<see cref="WorldRecipientView.SceneIdentity"/>).</remarks>
public static class WorldSceneInputs {
    /// <summary>Returns the names of the state rows a scene of the document reads by name.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The row names, each once.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlySet<string> Rows(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var rows = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var bound in WorldKeyedValues.BoundOf(definition: definition)) { _ = rows.Add(item: bound.Binding.Row); }
        foreach (var region in definition.FieldRegions) {
            foreach (var field in region.Fields) { _ = rows.Add(item: field.Name); }
            if (region.TravelResistance?.Row is { } resistance) { _ = rows.Add(item: resistance); }
        }
        rows.UnionWith(other: CreationRows(definition: definition));
        foreach (var clock in (definition.Timeline.Clocks ?? [])) {
            if (clock?.State is { } state) { _ = rows.Add(item: state); }
        }

        return rows;
    }
    /// <summary>Returns the names of the state rows the document's creations read: every state read of each
    /// creation's compiled rig (<see cref="CreationRig.Reads"/>), the one list the pose pass reads through, and every
    /// cell its palette binds (<see cref="WorldPaletteReads"/>), a paint reading a placement's instance at each instance
    /// a placement shows the creation at (<see cref="WorldPlacementInstances.InstancesShowing"/>), as the presentation
    /// manifest registers them for delivery.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The row names, each once.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlySet<string> CreationRows(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return CreationRowsHeld.GetValue(definition: definition, derive: static definition => {
            var rows = new HashSet<string>(comparer: StringComparer.Ordinal);
            var instances = (IReadOnlyDictionary<string, int[]>?)null;

            foreach (var creation in definition.Creations) {
                // A rig's lowered document compiles no rig; what it still reads is its size source.
                if (creation.Document.Lowered) {
                    if (StateBinding.Parse(token: creation.Document.SizeBy) is { } size) { _ = rows.Add(item: size.Row); }
                } else {
                    foreach (var read in CreationRig.Of(document: creation.Document).Reads) {
                        if ((read.Kind == CreationRigReadKind.State) && (StateBinding.Parse(token: read.Reference) is { } binding)) { _ = rows.Add(item: binding.Row); }
                    }
                }

                var palette = PaletteOf(document: creation.Document);

                rows.UnionWith(other: palette.Rows);
                if (palette.Instanced.Length == 0) { continue; }
                instances ??= WorldPlacementInstances.InstancesShowing(placements: definition.Placements);
                if (!instances.TryGetValue(key: creation.Id.Value, value: out var showing)) { continue; }

                var reader = new PaletteReader(rows: rows);

                foreach (var instance in showing) {
                    foreach (var paint in palette.Instanced) { WorldPaletteReads.ReadPaint(instance: instance, paint: paint, reader: reader); }
                }
            }

            return rows;
        });
    }

    private static readonly WorldDocumentDerivedTable<HashSet<string>> CreationRowsHeld = new();
    private static readonly WorldDocumentWalker PaletteWalker = new(surfaces: WorldPaletteReads.Surfaces);
    private static readonly Puck.Abstractions.CodeDerivedTable<Puck.World.Authoring.CreationDocument, CreationPalette> Palettes = new();

    // A creation document's palette reads: the rows it binds as authored, and the paints that read a placement's
    // instance, which bind only at the instances showing the creation. Derived once per document.
    private sealed record CreationPalette(HashSet<string> Rows, Puck.World.Authoring.PalettePaintDocument[] Instanced);

    private static CreationPalette PaletteOf(Puck.World.Authoring.CreationDocument document) => Palettes.GetValue(key: document, derive: static document => {
        var reader = new PaletteReader(rows: new HashSet<string>(comparer: StringComparer.Ordinal));

        PaletteWalker.Walk(root: document, visitor: reader);

        return new CreationPalette(Instanced: [.. reader.Instanced], Rows: reader.Rows);
    });

    // Gathers the rows a palette binds, deferring each paint that reads a placement's instance.
    private sealed class PaletteReader(HashSet<string> rows) : IWorldDocumentVisitor, IWorldPaletteReader {
        public HashSet<string> Rows { get; } = rows;
        public List<Puck.World.Authoring.PalettePaintDocument> Instanced { get; } = [];

        public bool Enter(object value, WorldDocumentSite site) => WorldPaletteReads.Collect(palette: out _, reader: this, value: value);
        public void Read(StateBinding binding, bool number) => _ = Rows.Add(item: binding.Row);
        public void Paint(Puck.World.Authoring.PalettePaintDocument paint) {
            if (WorldPlacementInstances.ReadsInstance(paint: paint)) {
                Instanced.Add(item: paint);

                return;
            }
            WorldPaletteReads.ReadPaint(instance: -1, paint: paint, reader: this);
        }
    }
}
