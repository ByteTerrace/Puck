using System.Numerics;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>A preview one seat's view shows: a creation drawn where the seat would place it, which no world holds.
/// Presentation only: nothing here reaches an authority.</summary>
/// <param name="Seat">The seat whose view shows the preview, zero-based.</param>
/// <param name="PrototypeId">The creation's id.</param>
/// <param name="Position">The root position, in the presented world's space.</param>
/// <param name="Orientation">The root orientation.</param>
/// <param name="Scale">The uniform scale.</param>
public readonly record struct WorldPreviewCopy(int Seat, string PrototypeId, Vector3 Position, Quaternion Orientation, float Scale);

// The previews: one rigid copy a seat, drawn from the same template a placed row of the creation draws, so a preview
// costs one draw and no bake of its own once the creation's template stands.
//
// The invariant: the copies list is the bodies, then the static copies, then the remnants, then the previews, then the
// streamed scatter copies; SeatTail is the one door that lays that tail. A creation a preview has asked for keeps its
// template for as long as the document holds it (m_previewCreations), so stepping through creations composes the program
// once a creation and never again.
public sealed partial class WorldRigidAssets {
    private sealed class PreviewCopy {
        public readonly SdfMeshInstance Copy = new(AssetSlot: 0, Identity: new object(), Transform: new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity), Scale: 1f, IsDynamic: true) { Preview = true };

        public WorldPreviewCopy Wanted;
        public StaticAsset? Asset;
        public WorldPickTarget? Target;
        // The copy's motion history: another one whenever the preview lands somewhere else, since it jumps there. Two
        // identities taken in turn do that without allocating a frame the preview moves.
        private readonly object m_motionA = new();
        private readonly object m_motionB = new();
        public object Motion;

        public PreviewCopy() => Motion = m_motionA;

        public void Jump() => Motion = (ReferenceEquals(objA: Motion, objB: m_motionA) ? m_motionB : m_motionA);
    }

    private readonly List<WorldPreviewCopy> m_previewsWanted = [];
    private readonly List<PreviewCopy> m_previews = [];
    private readonly HashSet<string> m_previewCreations = new(comparer: StringComparer.Ordinal);

    private long m_previewAssetsReconciled;

    /// <summary>Gets a counter that moves when a preview asks for a creation no preview asked for before: the static
    /// rows are reconciled again (<see cref="ReconcileStatic"/>) so the creation's template is admitted.</summary>
    public long PreviewAssetsVersion { get; private set; }

    /// <summary>Gets the seated previews: how many of <see cref="Copies"/> are previews.</summary>
    public int PreviewCount => m_previews.Count;
    /// <summary>Sets the previews the seats' views show from the next frame on, replacing the last set. A preview is
    /// drawn once its creation's template stands; a creation this catalog cannot copy rigidly (an animated or inhabited
    /// one, an authored mesh) shows none.</summary>
    /// <param name="previews">The previews, at most one a seat.</param>
    public void SetPreviews(ReadOnlySpan<WorldPreviewCopy> previews) {
        m_previewsWanted.Clear();
        foreach (var preview in previews) {
            m_previewsWanted.Add(item: preview);
            // A creation whose template already stands (a placement shows it) needs no reconcile to be previewed.
            if (m_previewCreations.Add(item: preview.PrototypeId) && !m_staticVariants.ContainsKey(key: preview.PrototypeId)) { PreviewAssetsVersion++; }
        }
    }
    /// <summary>Returns the root transform slot of the preview a seat's view shows, as the composition last seated it.</summary>
    /// <param name="seat">The seat, zero-based.</param>
    /// <returns>The slot, or -1 when the seat shows no preview yet.</returns>
    public int PreviewSlot(int seat) {
        foreach (var preview in m_previews) {
            if ((preview.Wanted.Seat == seat) && (preview.Copy.FrameSlot > 0)) { return preview.Copy.FrameSlot; }
        }
        return -1;
    }
    /// <summary>Seats the wanted previews whose template the latest emission wrote at the copies' tail. Call once a
    /// frame before the frame's slots are counted.</summary>
    public void PreparePreviews() {
        var count = 0;
        var changed = false;

        if (StaticTemplatesStand) {
            foreach (var wanted in m_previewsWanted) {
                if (!m_staticVariants.TryGetValue(key: wanted.PrototypeId, value: out var asset) || (asset.Range.InstanceCount == 0)) { continue; }
                if (count == m_previews.Count) { m_previews.Add(item: new PreviewCopy()); changed = true; }

                var preview = m_previews[count++];

                if (preview.Wanted != wanted) { preview.Jump(); }
                if (!ReferenceEquals(objA: preview.Asset, objB: asset)) { preview.Target = new WorldPickTarget(BodyIndex: null, Placement: null) { Prototype = asset.Creation.Id }; }
                preview.Wanted = wanted;
                preview.Asset = asset;
            }
        }
        if (m_previews.Count > count) { m_previews.RemoveRange(index: count, count: (m_previews.Count - count)); changed = true; }
        if (changed) { SeatTail(); }
    }

    // Admits the template of every creation a preview has asked for that the document still holds and this catalog can
    // copy; called by ReconcileStatic with the variants it is filling.
    private void AdmitPreviewAssets(WorldDefinition definition, Dictionary<string, StaticAsset> variants) {
        foreach (var id in m_previewCreations) {
            if ((WorldDefinitionRows.FindCreation(creations: definition.Creations, id: id) is { } creation) &&
                (Refusal(creation: creation, placement: new WorldPlacement(string.Empty, creation.Id, Vector3.Zero, 0f, 1f)) is null)) {
                _ = AdmitAsset(creation: creation, variants: variants);
            }
        }
        m_previewAssetsReconciled = PreviewAssetsVersion;
    }
    // Writes each seated preview's row at its wanted pose over its template, naming the rows that changed.
    private void PackPreviews() {
        var first = (((m_bodies.Count + m_staticCopies.Count) + m_seatedScatter) + m_remnants.Count);

        for (var index = 0; (index < m_previews.Count); index++) {
            var preview = m_previews[index];
            var wanted = preview.Wanted;
            var asset = preview.Asset!;

            if (preview.Copy.Update(-1, preview.Target!, preview.Motion, new DynamicTransform(Position: wanted.Position, Orientation: wanted.Orientation) { MaterialScale = wanted.Scale }, wanted.Scale, true, null, null, 0, [],
                usesRootMaterialFrame: asset.Creation.LocalMaterials, templateRange: asset.Range)) {
                m_changedCopies.Add(item: (first + index));
            }
        }
    }
}
