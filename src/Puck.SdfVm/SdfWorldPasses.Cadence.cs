using Puck.Hosting;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

public sealed partial class SdfWorldPasses {
    // Whether a pass that writes a shading pass's indirect arguments (the glass tiles pass, a binned view's bins pass) holds
    // a committed plan priced below the tier the residency records with now (SdfShadeDispatch.Covers): it records whatever
    // its signature says, so the plan the shading pass reads is priced again the frame a tier is published, and the shading
    // pass's plain fallback for an uncovered plan (SdfShadeSlots.RecordSelection) lasts no longer than a frame the writer
    // is skipped.
    private static bool WritesStalePlan(Entry entry, string part, SdfWorldResidency residency) => part switch {
        SdfWorldPackage.Parts.GlassTiles => (entry.GlassPlan is { } glass) && !glass.Covers(tier: residency.ShadeTier),
        SdfWorldPackage.Parts.ViewsBins => (entry.ShadePlan is { } views) && !views.Covers(tier: residency.ShadeTier),
        _ => false,
    };
    internal ulong? SignatureOf(string instance, string part, bool temporal, in FrameContext context, RenderGraphExternalReads? reads, SdfFieldBands? bands) {
        var entry = Refresh(instance: instance);

        if (entry.View is not { } view) { return null; }
        var tables = view.Residency.Staged(context: in context);
        if (entry.CadenceFrame != m_frame) {
            entry.CadenceFrame = m_frame;
            entry.Recording.Clear();
            UpdateSurfaceInputs(entry: entry, instance: instance, tables: tables, view: view, displayHertz: context.DisplayHertz);
            // The upload has run, so the scope's poses are the ones this frame's tables hold: the history continues
            // only while they are the poses its latest render read, which a draw moving outside the view leaves so.
            if (!entry.Temporal.Stands(epoch: EpochOf(entry: entry, view: view, width: entry.Temporal.Epoch.Width,
                height: entry.Temporal.Epoch.Height, debug: tables.PassValues.DebugMode, temporal: temporal,
                unread: entry.UnreadFrames), previousPoses: PosesOf(entry: entry, tables: tables).Poses, frame: m_frame)) {
                entry.SampleRevision++;
                SdfCadenceWork.ProcessWork.Count(kind: SdfCadenceWork.Resampled);
            }
        }
        if (ReadsOf(part: part) != ExternalReads.None) {
            var images = (entry.Reads ??= new ReadImages());
            if (images.Frame != m_frame) {
                images.Frame = m_frame;
                images.List = reads;
                Observe(images: images, latch: context.Latch, reads: reads);
            }
        }

        var signature = PassInputs(entry, view, tables, part, stands: null);
        if (bands is not null) { signature = bands.Signature(signature: signature); }
        entry.Recording.Add((part, signature));
        if (signature is null) { SdfCadenceWork.ProcessWork.Count(kind: SdfCadenceWork.Forced); }
        return signature;
    }

    // Re-evaluate exactly the passes that furnished the submitted image, including conditional passes.
    // Preparation has packed the tables here. Staging or acquiring a lease would itself schedule work.
    private bool PassesStand(Entry entry, SdfWorldView view, SdfWorldTables tables, in RenderGraphReadStands reads) {
        if ((entry.Submitted.Count == 0) || !ReferenceEquals(entry.RenderedScope, PosesOf(entry: entry, tables: tables))) { return false; }
        foreach (var (part, signature) in entry.Submitted) {
            if ((signature is null) || (signature != PassInputs(entry, view, tables, part, stands: reads))) { return false; }
        }
        return true;
    }

    private ulong? PassInputs(Entry entry, SdfWorldView view, SdfWorldTables tables, string part, RenderGraphReadStands? stands) {
        var frame = view.Residency.Frame!;
        var motion = MotionOf(entry: entry, part: part, tables: tables, view: view);

        if (!frame.EnableCadenceGate || entry.Picker.Pending || (entry.Convergence is { IsActive: true }) ||
            WritesStalePlan(entry: entry, part: part, residency: view.Residency) ||
            (ReadSignatureOf(entry, view, frame, tables, stands, part) is not { } images)) { return null; }

        var hash = ProbeHash.Create();

        hash.Add(value: tables.PassSignature(frame: frame, scopeLighting: LightingOf(entry: entry, part: part, tables: tables), motion: motion, part: part, view: view.View));
        hash.Add(value: entry.Bindings);
        hash.Add(value: entry.SampleRevision);
        hash.Add(value: images);
        return hash.Value;
    }

    // Classifies what changed of the inputs the view's pixels are rendered from since the last frame that asked, for its
    // temporal history: a moved change (draws the view shows, or the shadow layers it reads) settles over
    // SdfTemporalHistory.MovedRenders and recurs under its window. Trails and reused phases can take longer.
    // The view's shadow revision is
    // read after the views signature, whose inputs decide the frame's shadow upload (SdfWorldTables.InputsOf).
    private void UpdateSurfaceInputs(Entry entry, string instance, SdfWorldView view, SdfWorldTables tables, int displayHertz) {
        var frame = view.Residency.Frame!;
        var signature = tables.PassSignature(
            frame: frame,
            motion: MotionOf(entry: entry, part: SdfWorldPackage.Parts.Views, tables: tables, view: view),
            scopeLighting: LightingOf(entry: entry, part: SdfWorldPackage.Parts.Views, tables: tables),
            part: SdfWorldPackage.Parts.Views,
            view: view.View,
            motionless: out var motionless,
            lightless: out var lightless
        );
        var shadows = tables.ShadowContentRevisionOf(view: view.View);
        var rescaled = (entry.RenderedScale != entry.CurrentScale);

        if ((entry.SurfaceSignature != signature) || (entry.SurfaceShadows != shadows) || rescaled) {
            // A change the motion scope's revision alone carries moved draws the view shows and nothing else, which the
            // history reprojects pixel by pixel; a shadow a caster moved, in view or out of it, changes the pixels it
            // crosses as a moved draw does, which the resolve's phase restart takes back from the old shadow; and a light
            // that moved or changed its output (the lights table, with or beside those draws) changes the pixels it
            // reaches the same way, whether or not its own draw is in view or moves, so a pool that crosses a still
            // view's pixels restarts each one it changed rather than fading a copy of where it stood over a period.
            var moved = (!rescaled && (entry.SurfaceSignature is not null) &&
                ((entry.SurfaceMotionless == motionless) || (entry.SurfaceLightless == lightless)));

            entry.SurfaceSignature = signature;
            entry.SurfaceMotionless = motionless;
            entry.SurfaceLightless = lightless;
            entry.SurfaceShadows = shadows;
            var lingers = frame.Views[view.View].Trail.Renders(displayHertz: displayHertz);
            // A held tile meets a change of its light only on its turn (sdfViewsRateTurn): its turns take the interval's
            // periods to meet every jitter phase, and a pixel on a block's rim stores a phase only while the blocks' shift
            // puts it inside one, which takes as many shifts again. The view renders that long after its last change
            // before cadence lets it stand, so a standing picture holds no phase older than the change. A new epoch has
            // no window to hold and fills on every frame.
            if (view.Residency.ShadesInBins && (entry.Temporal.Frames >= SdfWorldPackage.TemporalPeriod) &&
                (entry.Temporal.Epoch.ViewsRate is { Interval: > 1 } held) && (held == frame.Settings.ViewsRate)) {
                lingers = Math.Max(val1: lingers, val2: (SdfWorldPackage.TemporalPeriod * (uint)held.Interval * (uint)held.Interval));
            }
            entry.Temporal.Changed(moved: moved, frame: m_frame, displayHertz: displayHertz, lingers: lingers);
        }
    }

    internal void MarkSampleRendered(string instance) => Refresh(instance: instance).SampleRenderedFrame = m_frame;
    internal SdfTemporalHistory SkyTemporalOf(string instance) => Refresh(instance: instance).Temporal;
    // Writes the common frame values of the view an instance renders into a recording's pass block of another layout
    // (SdfFrameBlock.WriteInto) at its render grid: the residency's staged tables and frame, the view clamped into the
    // frame, and the instance's temporal sample (SkyTemporalOf) unless the pass reads its own. Returns the view's index
    // in the frame, which the pass's own words read.
    internal int WriteFrameInto(in RenderGraphPackageRecording recording, string instance, in SdfWorldView view, SdfWorldTables tables,
        ReadOnlySpan<SdfFrameBlock.Copy> copies, bool temporalEnabled, SdfTemporalHistory? temporal = null) {
        var frame = view.Residency.Frame!;
        var index = view.View;
        var sample = (temporal ?? SkyTemporalOf(instance: instance));

        SdfFrameBlock.WriteInto(passBlock: recording.PassBlock, copies: copies, tables: tables.PassValues, frame: frame, view: index,
            width: recording.RenderWidth, height: recording.RenderHeight, temporal: sample, temporalEnabled: temporalEnabled,
            residency: view.Residency, cascades: tables.CascadesOf(frame: frame, view: index), drawThinningFrame: DrawThinningFrame,
            selection: tables.ViewLightsOf(frame: frame, view: index));
        return index;
    }

    private sealed partial class Entry {
        public ulong? SurfaceSignature { get; set; }
        // The views pass's signature without its motion scope's revision, as of SurfaceSignature.
        public ulong SurfaceMotionless { get; set; }
        // The views pass's signature without its motion scope's revision or the lights table, as of SurfaceSignature.
        public ulong SurfaceLightless { get; set; }
        // What the view read of the shadow layers as of SurfaceSignature (SdfWorldTables.ShadowContentRevisionOf).
        public long SurfaceShadows { get; set; }
        public long CadenceFrame { get; set; } = -1;
        // Submission exchanges the lists once. Abandoned recordings can never supply the next standing proof.
        public List<(string Part, ulong? Signature)> Recording = [];
        public List<(string Part, ulong? Signature)> Submitted = [];
        public SdfMotionScope? RenderedScope;
        public long SubmittedFrame = -1;
        public long SampleRevision { get; set; }
        // The plan a binned view's passes share (ShadePlanOf).
        public SdfShadeDispatch? ShadePlan { get; set; }
        public long SampleRenderedFrame { get; set; } = -1;
        public long UnreadFrames { get; set; }
    }
}
