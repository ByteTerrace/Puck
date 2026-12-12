using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// The images of other instances a view's passes sample (a screen's source, a sky layer's infinity view), as cadence
// inputs. Such an image is another instance's output, updated in place behind the same image handle, so no packed span
// the tables hash sees it change; the publication the render graph acquired it under (RenderGraphExternalInput.Publication)
// is its identity.
//
// Invariant: a pass that samples another instance's image stands only while every image it samples carries the
// publication and taint it carried when the pass last rendered. ReadSignatureOf is the one place that enforces it, inside
// SignatureOf, the door every SdfVm pass's signature passes through. Each frame the first signature an instance asks for
// observes every read of the instance; a read's revision takes a fresh value of the passes' one counter whenever its
// image's publication or taint differs from the last observation, so a revision never names two images. An image that
// carries no publication (a handle-only lease) leaves every pass that samples it without a signature.
//
// Which passes sample which images follows the kernels and their recorders: the views pass shades the screen surfaces its
// primary hits land on (sampleScreenSource, shade/sdf-environment.hlsli), so it folds each screen whose face its mesh
// scope's cull keeps (SdfWorldTables.ScreenFaceShows): a face that cull leaves out has no pixel the mesh pass drew, and a
// change of cull moves the scope's revision, which the pass signs with. The sky and composite sample a layer's screens and infinity images.
// The tile survey reads the fitted infinity rectangles (sdfSkyFittedViewMisses) from those same bindings. A pass named
// nowhere in ReadsOf folds every screen, so a pass that starts sampling one cannot stand on a stale image.
public sealed partial class SdfWorldPasses {
    private long m_readRevision;

    private enum ExternalReads : byte {
        None,
        Infinity,
        Sky,
        Screens,
    }

    // The same classification controls which world passes take leases and populate the screen array.
    internal static bool SamplesScreens(string part) => (ReadsOf(part: part) is ExternalReads.Screens or ExternalReads.Sky);

    private static ExternalReads ReadsOf(string part) => part switch {
        SdfWorldPackage.Parts.Mesh or SdfWorldPackage.Parts.Pyramid or SdfWorldPackage.Parts.GlassClear or
            SdfWorldPackage.Parts.Glass or SdfWorldPackage.Parts.GlassTiles or SdfWorldPackage.Parts.GlassProbes or SdfWorldPackage.Parts.Surface or SdfWorldPackage.Parts.ViewsProbes or
            SdfWorldPackage.Parts.ViewsReflections or SdfWorldPackage.Parts.Field or
            SdfWorldPackage.Parts.ViewsFilter or SdfWorldPackage.Parts.ViewsBins or SdfWorldPackage.Parts.GlassShade or
            SdfWorldPackage.Resolve or SdfWorldPackage.Display => ExternalReads.None,
        SdfWorldPackage.Parts.CompositeSurvey => ExternalReads.Infinity,
        SdfWorldPackage.Parts.Sky or SdfWorldPackage.Parts.Composite => ExternalReads.Sky,
        _ when part.StartsWith(value: "bloom-", comparisonType: StringComparison.Ordinal) => ExternalReads.None,
        _ => ExternalReads.Screens,
    };

    // The same walk signs a recorded binding and tests it before scheduling. The signature owns the
    // ordered mapping by value. Only RenderGraphExternalReads' immutable producer index is reused.
    private static ulong? ReadSignatureOf(Entry entry, SdfWorldView view, SdfFrame frame, SdfWorldTables tables, RenderGraphReadStands? stands, string part) {
        var sampled = ReadsOf(part: part);

        if (sampled == ExternalReads.None) { return 0UL; }
        if (entry.Reads is not { } images) { return null; }
        var screens = (sampled == ExternalReads.Infinity) ? 0 : MarkSampled(entry: entry, frame: frame, sky: (sampled == ExternalReads.Sky), tables: tables, views: (part == SdfWorldPackage.Parts.Views));
        var hash = ProbeHash.Create();

        foreach (var slot in BitWords.Members(mask: screens)) {
            var screen = tables.ScreenOfSlot(slot: slot);
            hash.Add(value: (uint)slot);
            hash.Add(value: unchecked((uint)screen));
            if (!Fold(ref hash, images, view.Residency.ScreenProducerOf(screen: screen, view: view.View), stands)) { return null; }
        }
        if (sampled is ExternalReads.Sky or ExternalReads.Infinity) {
            var bindings = view.SnapshotIn(frame: frame).SkyViews;
            var count = (bindings?.Count ?? 0);
            hash.Add(value: (uint)count);
            for (var index = 0; (index < count); index++) {
                var binding = bindings![index];
                var parameters = binding.Parameters;
                hash.Add(value: binding.Layer);
                hash.Add(values: MemoryMarshal.AsBytes(span: MemoryMarshal.CreateReadOnlySpan(length: 1, reference: in parameters)));
                if (!Fold(ref hash, images, binding.Producer, stands)) { return null; }
            }
        }
        return hash.Value;

        static bool Fold(ref ProbeHash hash, ReadImages images, string? producer, RenderGraphReadStands? stands) {
            hash.Add(value: producer);
            if (producer is null) { return true; }
            var read = (images.List?.IndexOf(producer: producer) ?? -1);
            if ((read >= 0) && images.Unknown[read]) { return false; }
            if ((stands is { } proof) && ((read < 0) || !proof.TryStanding(producer: producer, publication: out var publication) ||
                (publication != images.Publications[read]))) { return false; }
            hash.Add(value: unchecked((ulong)read));
            hash.Add(value: ((read >= 0) ? images.Revisions[read] : 0L));
            return true;
        }
    }
    // Marks the screens a part samples: every declared screen (only a declared screen binds a source,
    // SdfWorldResidency.DeclareScreens), only those a sky layer names for the sky and the composite, and only those whose
    // face the mesh scope's cull keeps for the views pass, whose scope holds the cull its mesh pass draws this frame
    // (MotionOf, asked first).
    private static UInt128 MarkSampled(Entry entry, SdfFrame frame, SdfWorldTables tables, bool sky, bool views) {
        var screens = (sky ? tables.SlotsOfSky(sky: frame.Sky) : tables.ResidentScreens);

        if ((views ? entry.DrawnOf(scope: DrawScope.Mesh, tables: tables).Motion : null) is { } faces) {
            foreach (var screen in BitWords.Members(mask: screens)) {
                if (!tables.ScreenFaceShows(scope: faces, screen: screen)) { screens &= ~BitWords.Bit(index: screen); }
            }
        }
        return screens;
    }
    // Reads the image each read of the instance binds this frame, as its recorders bind it, without taking its lease: a
    // pass that stands samples nothing.
    private void Observe(ReadImages images, RenderGraphExternalReads? reads, in DeliveryLatch latch) {
        var count = (reads?.Count ?? 0);

        if (images.Revisions.Length < count) {
            Array.Resize(array: ref images.Publications, newSize: count);
            Array.Resize(array: ref images.Labels, newSize: count);
            Array.Resize(array: ref images.Unknown, newSize: count);
            Array.Resize(array: ref images.Revisions, newSize: count);
        }
        for (var read = 0; (read < count); read++) {
            var input = reads![read];
            var bound = (input.TryRead(latch: in latch, read: out var resolved) && (resolved.ImageViewHandle != 0));
            var publication = (bound ? resolved.Publication : default);
            var label = (bound ? input.Label : default);
            var unknown = (bound && !publication.IsPublished());

            if (unknown || (publication != images.Publications[read]) || (label != images.Labels[read])) {
                images.Revisions[read] = Interlocked.Increment(location: ref m_readRevision);
            }
            images.Publications[read] = publication;
            images.Labels[read] = label;
            images.Unknown[read] = unknown;
        }
    }

    // The image each read of an instance bound at its last observation (Observe), by its position in the instance's reads.
    private sealed class ReadImages {
        // The instance's reads the observation was taken over, whose positions index the arrays below.
        public RenderGraphExternalReads? List;
        public ReferenceRevision[] Publications = [];
        public DeliveryLabel[] Labels = [];
        public bool[] Unknown = [];
        public long[] Revisions = [];
        public long Frame = -1;
    }

    private sealed partial class Entry {
        public ReadImages? Reads { get; set; }
    }
}
