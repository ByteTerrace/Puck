using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.Text;
using Puck.World.Authoring;

namespace Puck.World.Client;

// A static template whose emission derives source tiles (a relieved creation larger than one tile,
// WorldPlacementStamper.SourceTilesOf) is prepared before an emission on a presenting thread asks for them: the derivation
// walks the field over thousands of boxes, seconds of work for a moon's ground, which no frame waits for. A preparation
// emits the template into a builder of its own that nothing renders, as a background job of the bake's class on the
// emitter's pool (WorldPlacementStamper.PrepareTemplate), so the shared tile memo holds what the template's next
// emission reads; the emitter answers its composition that it is not prepared meanwhile
// (ISdfSceneEmitter.TryPrepareEmission), which emits nothing and goes on with the program it holds.
//
// Invariant: a template is prepared once a process for each way it is emitted (its hidden shapes, whether it is emitted
// with a font catalog, and its world seed), whichever owner, thread or emission derived it. Enforced by Prepared, which
// both doors that derive a template's tiles write: a preparation that finished (TemplateJob) and an emission that
// derived on its own thread (EmitStaticAssets, NotePrepared).
public sealed partial class WorldRigidAssets {
    // How each relieved creation document's templates were prepared, process-wide: an edit is a new document.
    private static readonly Puck.Abstractions.CodeDerivedTable<CreationDocument, PreparedTemplates> Prepared = new();

    private sealed class PreparedTemplates {
        public readonly Lock Gate = new();
        public readonly List<(bool[]? Hidden, bool Text, ulong Seed)> Ways = [];
    }

    // The preparations this catalogue started that have not finished, and the channel they land through; made with the
    // first.
    private readonly List<TemplateJob> m_preparing = [];
    private WorldClientJobs<TemplateJob>? m_preparations;

    /// <summary>Returns whether the next emission of the static templates derives nothing on the emitting thread: each
    /// template of a relieved creation (<see cref="WorldPlacementStamper.MayTile"/>) the latest reconcile admitted has
    /// been prepared as it will be emitted, by a preparation or an earlier emission anywhere in the process. Otherwise
    /// starts preparing each that has not, once, as a background job of the bake's class on <paramref name="jobs"/>, and
    /// answers <see langword="false"/>. Call on the emitting thread, after the reconcile.</summary>
    /// <param name="jobs">The pool the preparations run on, or <see langword="null"/> for the process's offline pool.</param>
    /// <param name="isolation">The isolation the emission will hide shapes by, or <see langword="null"/> for none.</param>
    /// <param name="text">The font catalog the emission will letter templates from, or <see langword="null"/> for none.</param>
    /// <returns>Whether the templates' next emission is prepared.</returns>
    public bool TryPrepareStatic(JobPool? jobs, WorldShapeIsolation? isolation, PackedFontAtlasCatalog? text) {
        m_preparations?.Drain(land: static result => result.Job.Land(fault: result.Fault));
        _ = m_preparing.RemoveAll(match: static job => job.Settled);

        var prepared = true;

        foreach (var asset in m_staticAssets) {
            var creation = asset.Creation;
            var document = creation.EngineDocument;

            if (!WorldPlacementStamper.MayTile(document: document)) { continue; }

            var hidden = isolation?.HiddenFor(creation.Id, document);

            // An isolation that hides every shape leaves the template nothing to emit.
            if ((hidden is not null) && (Array.IndexOf(array: hidden, value: false) < 0)) { continue; }
            if (IsPrepared(creation: creation, hidden: hidden, seed: m_staticSeed, text: text)) { continue; }
            prepared = false;
            if (IsPreparing(creation: creation, hidden: hidden, seed: m_staticSeed, text: text)) { continue; }

            var job = new TemplateJob(creation: creation, definition: m_staticDefinition!, hidden: ((hidden is null) ? null : (bool[])hidden.Clone()), seed: m_staticSeed, text: text);

            m_preparations ??= new WorldClientJobs<TemplateJob>(discard: static job => job.Drop(), jobClass: JobClass.Bake, kind: "world-template-tiles", pool: jobs);
            m_preparing.Add(item: job);
            m_preparations.Submit(job: job);
        }
        return prepared;
    }

    // Whether a template has been prepared as an emission with these inputs emits it.
    private static bool IsPrepared(WorldPrototype creation, bool[]? hidden, ulong seed, PackedFontAtlasCatalog? text) {
        if (!Prepared.TryGetValue(key: creation.EngineDocument, value: out var ways)) { return false; }
        lock (ways.Gate) {
            foreach (var way in ways.Ways) {
                if ((way.Seed == seed) && (way.Text == (text is not null)) && WorldPlacementStamper.HiddenEqual(a: way.Hidden, b: hidden)) { return true; }
            }
        }
        return false;
    }
    // Records that a template is prepared as an emission with these inputs emits it.
    private static void NotePrepared(WorldPrototype creation, bool[]? hidden, ulong seed, PackedFontAtlasCatalog? text) {
        if (!WorldPlacementStamper.MayTile(document: creation.EngineDocument) || IsPrepared(creation: creation, hidden: hidden, seed: seed, text: text)) { return; }

        var ways = Prepared.GetValue(key: creation.EngineDocument, derive: static _ => new PreparedTemplates());

        lock (ways.Gate) {
            ways.Ways.Add(item: (((hidden is null) ? null : (bool[])hidden.Clone()), (text is not null), seed));
        }
    }
    // Whether one of this catalogue's preparations still runs for a template with these inputs.
    private bool IsPreparing(WorldPrototype creation, bool[]? hidden, ulong seed, PackedFontAtlasCatalog? text) {
        foreach (var job in m_preparing) {
            if (ReferenceEquals(objA: job.Creation.EngineDocument, objB: creation.EngineDocument) && (job.Seed == seed) && (job.Text == (text is not null)) &&
                WorldPlacementStamper.HiddenEqual(a: job.Hidden, b: hidden)) {
                return true;
            }
        }
        return false;
    }

    // One template's preparation (WorldPlacementStamper.PrepareTemplate), a background job of the bake's class: one unit,
    // its derivation's tests forking on the pool. The pool's cancellation stops the derivation (OnCancelRequested), which
    // then keeps nothing, so a quit never waits for it. A preparation that faulted is recorded as prepared all the same,
    // so the emission it stood for runs and meets the fault where it reports.
    private sealed class TemplateJob(WorldPrototype creation, WorldDefinition definition, bool[]? hidden, ulong seed, PackedFontAtlasCatalog? text) : BackgroundJob {
        private readonly CancellationTokenSource m_cancellation = new();
        private int m_settled;

        public WorldPrototype Creation { get; } = creation;
        public bool[]? Hidden { get; } = hidden;
        public ulong Seed { get; } = seed;
        public bool Text { get; } = (text is not null);
        // Whether the job landed or was dropped: its owner forgets it then, and asks again for a template no preparation
        // recorded (one cancelled or dropped). A finished preparation records the template as it ends, so every owner
        // finds it prepared before this one's drain lands it.
        public bool Settled => (Volatile.Read(location: ref m_settled) != 0);

        protected override JobStep RunUnit(JobUnit unit) {
            WorldPlacementStamper.PrepareTemplate(cancellation: m_cancellation.Token, creation: Creation, definition: definition, hidden: Hidden, seed: Seed, text: text);
            NotePrepared(creation: Creation, hidden: Hidden, seed: Seed, text: text);
            return JobStep.Done;
        }
        // Told once, off the cancelling thread's gate, while a worker may hold the unit.
        protected override void OnCancelRequested() => m_cancellation.Cancel();
        // The owner's drain: a preparation that faulted for any reason but its cancellation is recorded as prepared.
        public void Land(System.Runtime.ExceptionServices.ExceptionDispatchInfo? fault) {
            Volatile.Write(location: ref m_settled, value: 1);
            if ((fault?.SourceException is { } exception) && (exception is not OperationCanceledException)) {
                NotePrepared(creation: Creation, hidden: Hidden, seed: Seed, text: text);
                WorldClientDiagnostics.Report(channel: "world.templates", text: $"preparing '{Creation.Id}' failed: {exception.Message}");
            }
        }
        // The channel's discard action: a preparation the pool dropped, run or not, settles with nothing recorded.
        public void Drop() => Volatile.Write(location: ref m_settled, value: 1);
    }
}
